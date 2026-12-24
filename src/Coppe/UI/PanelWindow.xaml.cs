using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>履歴と登録したもののパネル。</summary>
    internal partial class PanelWindow : Window
    {
        private enum Mode
        {
            Hidden,
            Hold,       // Alt を押している間。元のアプリが前面のまま
            Open,       // パネルが前面。検索やマウスで選ぶ
            Edit,
            Fill,       // 登録したものの穴埋め
        }

        /// <summary>これより短く押して離したら、貼り付けずにパネルを開いたままにする。</summary>
        private const int TapMilliseconds = 400;

        /// <summary>これより長い文字は、編集画面が重くなるので編集させない。</summary>
        internal const int MaxEditLength = 100000;

        /// <summary>穴がこれより多い文は、穴埋めのつもりで書かれたものではないとみなす。</summary>
        private const int MaxBlanks = 20;

        private readonly ClipStore _store;
        private readonly Settings _settings;
        private readonly ClipboardWatcher _watcher;
        private readonly Action<string, string> _notify;
        private readonly Action<Action, Native.RECT?> _openSettings;
        private readonly Action _saveSettings;
        private readonly Action<IntPtr> _readScreen;
        private readonly HoldKeyboard _keys;
        private readonly DispatcherTimer _frontWatch, _searchTimer, _uncloak, _holdTimer;
        private int _framesDrawn;
        private readonly IntPtr _hwnd;

        private Mode _mode = Mode.Hidden;
        private IntPtr _target;
        private bool _targetRefusesInput, _targetIsDesktop;
        private bool? _targetImeOn;
        private bool _composing, _searchWaiting;
        private bool _usedKey, _heldLong;
        private bool _justPasted;       // C で貼ったまま、まだ次を選んでいない
        private bool _plainNext;        // N を押した。Alt を離すと、書式なしで貼る
        private bool _staying;          // 開いたまま「貼って改行」している間。貼り付け先に移っても閉じない
        private Task _pasting = Task.CompletedTask;
        private Box _at;
        private Anchor _atKind;
        private bool _large, _dragged, _easy, _easyBig, _bigText;
        private double _zoom = 1;
        private DataTemplate _normalRow;
        private Style _normalItem;
        private ClipRow _hinted;
        private bool _homeLater;
        private int _frontTries;
        private int _openedTick, _lostFocusTick, _viewTick;
        private bool _wasFront;
        private readonly AskOverlay _ask = new AskOverlay();
        /// <summary>さっき消したもの。少しの間だけ、元に戻せる。</summary>
        private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(5);
        private ClipStore.Removed _undo;
        private Clip _selectedAfterDelete;      // 消した後に選ばれた行。ほかの行に移ったら、取り消しの知らせを消す
        private readonly DispatcherTimer _undoTimer = new DispatcherTimer { Interval = UndoTime };
        /// <summary>登録したものを編集している。保存（登録を書き換える）と、貼り付け（今回だけ）のどちらもできる。</summary>
        private bool _both;
        /// <summary>編集を始めたときの中身。変えたかどうかを見るため。</summary>
        private string _startTitle = "", _startFolder = "", _startBody = "";
        private ContextMenu _menu;
        private object _pressedRow, _clickedRow;
        private int _clickedTick;
        private bool _afterRead;
        /// <summary>画面から読み取ったばかりのもの。読み間違いを残しても使わないので、直したら入れ替える。前からあったものは入れない。</summary>
        private Clip _readClip;
        private Point? _mouseAtOpen;
        private bool _loading;
        private ClipFilter _filter;
        private string _folder;
        private List<ClipRow> _rows = new List<ClipRow>();

        private Clip _editing;
        private bool _editingSnippet;
        private string _fillText;

        public PanelWindow(ClipStore store, Settings settings, ClipboardWatcher watcher,
            Action<string, string> notify, Action<Action, Native.RECT?> openSettings, Action saveSettings, Action<IntPtr> readScreen)
        {
            InitializeComponent();
            _store = store;
            _settings = settings;
            _watcher = watcher;
            _notify = notify;
            _openSettings = openSettings;
            _saveSettings = saveSettings;
            _readScreen = readScreen;
            _watcher.Added += OnAdded;

            _keys = new HoldKeyboard(Dispatcher);
            _keys.KeyDown += OnHoldKey;
            _keys.Released += OnHoldReleased;
            _keys.Cancelled += HidePanel;

            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            HwndSource source = HwndSource.FromHwnd(_hwnd);
            source.AddHook(WndProc);
            // GPU を使わずに描く。GPU を通すと、隠してまた出したときに、最初に全体を描いた分が画面から失われ、
            // 後で変わった所だけが見えて、残りは後ろの窓が透けることがある（試験用のパソコンで、開いた回の約2.5%）。
            // 描き直しを頼む方法では、直るまで欠けて見え、Alt を離すとまた欠けた。小さな窓なので、GPU なしでも十分に速い
            source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            int round = 2;  // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
            PaintFrame();
            Theme.Changed += PaintFrame;
            ImageView.Edited += OnImageEdited;
            ImageView.Picked += OnMarkPicked;
            // 中の画像も、初めて出るときに同じ知らせを上げてくる。パネルそのものの拡大率が変わったときだけ
            DpiChanged += (s, e) => { if (e.OriginalSource == this) DropReorder(); };
            SetActivatable(false);

            _frontWatch = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            _frontWatch.Tick += (s, e) => CheckFront();
            _searchTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _searchTimer.Tick += (s, e) => SearchNow();
            // 描いた知らせが来なくても、見えないままにはしない
            _uncloak = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            _uncloak.Tick += (s, e) => Uncloak();
            _holdTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(TapMilliseconds) };
            _holdTimer.Tick += (s, e) =>
            {
                _holdTimer.Stop();
                _heldLong = true;
                if (_mode == Mode.Hold) UpdateHints();
            };
            Deactivated += (s, e) =>
            {
                if (_mode != Mode.Open || _staying) return;
                _lostFocusTick = Environment.TickCount;
                HidePanel();
            };
            // Alt+F4 で本当に閉じると二度と開けなくなるので、隠すだけにする
            Closing += (s, e) =>
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(CloseAndReturn));
            };
            // 日本語を変換している間も「検索」の文字が重ならないようにする
            TextCompositionManager.AddPreviewTextInputStartHandler(SearchBox, (s, e) =>
            {
                _composing = true;
                SearchHint.Visibility = Visibility.Collapsed;
            });
            TextCompositionManager.AddPreviewTextInputHandler(SearchBox, (s, e) =>
            {
                _composing = false;
                Dispatcher.BeginInvoke(new Action(UpdateSearchHint));
                SearchLater();
            });
            PreviewKeyDown += OnPreviewKeyDown;
            ShowExample(TitleBox, TitleExample);
            ShowExample(FolderBox, FolderExample);
            ShowExample(EasyNameBox, EasyNameExample);
            ShowExample(EasyBodyBox, EasyBodyExample);
            BodyBox.TextChanged += (s, e) => CheckChanged();
            TitleBox.TextChanged += (s, e) => CheckChanged();
            FolderBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => CheckChanged()));
            Root.Children.Add(_ask);
            _undoTimer.Tick += (s, e) => ForgetUndo();
            // 別の行に移ったら、次のことに進んだので、取り消しの知らせは消す
            Items.SelectionChanged += (s, e) => { if (_undo != null && Selected != _selectedAfterDelete) ForgetUndo(); };
            PreviewKeyUp += (s, e) => { if (IsAltKey(e)) e.Handled = true; };
        }

        /// <summary>最初の1回が遅くならないよう、画面の外で一度描いておく。</summary>
        public void Warm()
        {
            ApplyEasy();
            Reload(ClipFilter.All);
            UpdateHints();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, -32000, -32000, Placement.Width, Placement.Height, Native.SWP_NOACTIVATE);
            Show();
            UpdateLayout();
            // 見つからないときの表示も一度通しておく
            _loading = true;
            SearchBox.Text = "\u0001";
            Reload(ClipFilter.All);
            UpdateLayout();
            SearchBox.Text = "";
            Reload(ClipFilter.All);
            _loading = false;
            ForegroundWindow.GetAnchor(ForegroundWindow.GetTarget(), PanelPosition.Auto, out _);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_mode != Mode.Hidden) return;
                _keys.Start(_settings.Modifiers, _settings.Key, Environment.TickCount);
                WarmRest();
                HidePanel();
            }));
        }

        /// <summary>
        /// 編集の画面と右クリックのメニューも、画面の外で一度作っておく。
        /// 起動して初めて使うときに Windows の部品を読み込むので、ディスクが遅いと数秒固まることがあったため。
        /// </summary>
        private void WarmRest()
        {
            SetText(BodyBox, "準備");
            EditView.Visibility = Visibility.Visible;
            UpdateLayout();
            EditView.Visibility = Visibility.Collapsed;
            SetText(BodyBox, "");

            var menu = new ContextMenu { FontFamily = FontFamily };
            menu.Items.Add(new MenuItem { Header = "準備" });
            menu.Measure(new Size(300, 300));
            // メニューを載せる小さな窓。見えないものを出して、すぐ閉じる
            var popup = new Popup { AllowsTransparency = true, StaysOpen = true, Child = new Border { Width = 1, Height = 1 } };
            popup.IsOpen = true;
            popup.IsOpen = false;
        }

        // ---- 開く、閉じる ----

        /// <summary>呼び出しキーが押されたとき。</summary>
        public void OnHotkey()
        {
            if (FrontSaveDialog()) return;
            int tick = Environment.TickCount;
            if (_mode == Mode.Open) { CloseAndReturn(); return; }
            if (Writing) { ForegroundWindow.Activate(_hwnd); return; }
            if (_mode == Mode.Hold) return;

            _target = ForegroundWindow.GetTarget();
            _targetRefusesInput = ForegroundWindow.RefusesInput(_target);
            _targetIsDesktop = ForegroundWindow.IsDesktop(_target);
            _targetImeOn = ImeState.IsOn(_target);
            _mode = Mode.Hold;
            _usedKey = _heldLong = _justPasted = _plainNext = false;
            _holdTimer.Stop();
            _holdTimer.Start();
            _keys.Start(_settings.Modifiers, _settings.Key, tick);
            KeySender.SendNeutralKey();
            _watcher.Flush();
            ShowList(ForegroundWindow.GetAnchor(_target, _settings.Position, out Anchor kind), kind);
            // 管理者として動くアプリの上では、押している間のキーを受け取れない。前面に出して選べるようにする。
            // かんたんモードは、離しても貼り付かないよう、初めから開いたままにする。
            if (_targetRefusesInput || _easy) KeepOpen();
        }

        /// <summary>常駐アイコンのクリック。開いているときは閉じる。ダブルクリックでも開いたままにする。</summary>
        public void OnTrayClick()
        {
            int now = Environment.TickCount;
            bool justOpened = unchecked(now - _openedTick) < 700;
            bool justClosed = unchecked(now - _lostFocusTick) < 300;     // このクリックで閉じたばかり
            if (justClosed && !justOpened) return;
            OpenAtMouse();
        }

        /// <summary>常駐アイコンなどから開く。貼り付け先はないので、選ぶとコピーだけする。</summary>
        public void OpenAtMouse()
        {
            if (FrontSaveDialog()) return;
            if (Writing) { ForegroundWindow.Activate(_hwnd); return; }
            HidePanel();
            _usedKey = _heldLong = _justPasted = _plainNext = false;
            _target = IntPtr.Zero;
            _targetRefusesInput = _targetIsDesktop = false;
            _targetImeOn = null;
            _mode = Mode.Hold;
            _watcher.Flush();
            ShowList(ForegroundWindow.GetAnchor(IntPtr.Zero, _settings.Position, out Anchor kind), kind);
            KeepOpen();
        }

        /// <summary>画面の文字を読み取った後に、もう一度出す。読み取ったものが一番上で選ばれている。出せなければ false。</summary>
        public bool ShowRead(IntPtr target, Clip read)
        {
            if (_mode != Mode.Hidden) return false;
            Box at = _at;
            Anchor kind = _atKind;
            if (!IsAlive(target)) at = ForegroundWindow.GetAnchor(IntPtr.Zero, _settings.Position, out kind);
            Reopen(target, at, kind);
            _afterRead = true;
            _readClip = read;
            return true;
        }

        private static bool IsAlive(IntPtr target) => target != IntPtr.Zero && Native.IsWindow(target);

        /// <summary>一度閉じた一覧を、開いたままの状態でもう一度出す。貼り付け先も元のまま。</summary>
        private void Reopen(IntPtr target, Box at, Anchor kind)
        {
            bool back = IsAlive(target);
            _usedKey = _heldLong = _justPasted = _plainNext = false;
            _target = back ? target : IntPtr.Zero;
            _targetRefusesInput = back && ForegroundWindow.RefusesInput(target);
            _targetIsDesktop = back && ForegroundWindow.IsDesktop(target);
            _targetImeOn = back ? ImeState.IsOn(target) : null;
            _mode = Mode.Hold;
            _watcher.Flush();
            ShowList(at, kind);
            KeepOpen();
        }

        private void ShowList(Box at, Anchor kind)
        {
            SetActivatable(false);
            EditView.Visibility = FillView.Visibility = Visibility.Collapsed;
            CloseEasyViews();
            SetLarge(false);
            ApplyEasy();
            _dragged = false;
            _at = at;
            _atKind = kind;
            _loading = true;
            SearchBox.Text = "";
            TabAll.IsChecked = EasyCopied.IsChecked = true;
            _composing = _searchWaiting = false;
            _loading = false;
            _folder = null;
            _openedTick = _viewTick = Environment.TickCount;
            _mouseAtOpen = null;
            Items.Tag = null;
            _clickedRow = null;
            _afterRead = false;
            _readClip = null;
            Reload(ClipFilter.All);
            UpdateHints();
            ShowAt(at, kind);
        }

        /// <summary>Windows が描く枠の色。画面の色に合わせる。</summary>
        private void PaintFrame()
        {
            int border = Theme.Bgr("Frame");
            Native.DwmSetWindowAttribute(_hwnd, 34, ref border, sizeof(int));   // DWMWA_BORDER_COLOR
        }

        /// <summary>設定に合わせて、いつもの画面とかんたんモードの画面を切り替える。文字の大きさも合わせる。</summary>
        private void ApplyEasy()
        {
            _easyBig = _settings.Easy && _settings.EasyLarge;
            _bigText = !_settings.Easy && _settings.BigText;
            double zoom = _easyBig ? Placement.EasyLargeScale : _bigText ? Placement.BigTextScale : 1;
            if (zoom != _zoom)
            {
                _zoom = zoom;
                Root.LayoutTransform = zoom != 1 ? new ScaleTransform(zoom, zoom) : Transform.Identity;
            }
            if (_easy == _settings.Easy) return;
            _easy = _settings.Easy;
            FontFamily = (FontFamily)FindResource(_easy ? "EasyFont" : "UiFont");
            TextOptions.SetTextFormattingMode(this, _easy ? TextFormattingMode.Ideal : TextFormattingMode.Display);
            Visibility easy = _easy ? Visibility.Visible : Visibility.Collapsed, normal = _easy ? Visibility.Collapsed : Visibility.Visible;
            EasyTop.Visibility = EasyBottom.Visibility = easy;
            TabRow.Visibility = SearchRow.Visibility = HintRow.Visibility = normal;
            ListView.Focusable = _easy;
            ApplyRow();
            EmptyText.FontSize = _easy ? 20 : FontSize;
            EmptyText.LineHeight = _easy ? 34 : 24;
            FillView.LayoutTransform = _easy ? new ScaleTransform(1.25, 1.25) : Transform.Identity;
        }

        private void ApplyRow()
        {
            if (_normalRow == null)
            {
                _normalRow = Items.ItemTemplate;
                _normalItem = Items.ItemContainerStyle;
            }
            Style item = _easy ? (Style)FindResource("EasyItem") : _normalItem;
            if (Items.ItemContainerStyle != item) Items.ItemContainerStyle = item;
            Items.ItemTemplate = _easy ? (DataTemplate)FindResource("EasyRow") : _large ? (DataTemplate)FindResource("LargeRow") : _normalRow;
        }

        private PanelSize CurrentSize => _easyBig ? PanelSize.EasyLarge : _easy ? PanelSize.Easy : _large ? PanelSize.Large : PanelSize.Normal;

        /// <summary>一覧に戻ったときに、キーを受け取る所。</summary>
        private FrameworkElement ListFocus => _easy ? (FrameworkElement)ListView : SearchBox;

        private void ShowAt(Box at, Anchor kind)
        {
            Box area = ForegroundWindow.WorkArea(at, out double scale);
            Box box = Placement.Place(at, kind, area, scale, CurrentSize, _bigText);
            // 先に移動しておくと、拡大率の違う画面でも正しい大きさで描かれる
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, box.Left, box.Top, box.Width, box.Height, Native.SWP_NOACTIVATE);
            Cloak(true);
            Show();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, box.Left, box.Top, box.Width, box.Height, Native.SWP_NOACTIVATE);
            if (_homeLater) GoHome();
            _framesDrawn = 0;
            CompositionTarget.Rendering -= OnRendering;
            CompositionTarget.Rendering += OnRendering;
            _uncloak.Start();
        }

        /// <summary>
        /// 描き終えるまで見せない。すぐに見せると、前に閉じたときの画面や、描きかけの画面が一瞬見えることがある。
        /// 2回目の知らせが来たときには、1回目の分が描き終わっている。
        /// </summary>
        private void OnRendering(object sender, EventArgs e)
        {
            if (++_framesDrawn >= 2) Uncloak();
        }

        private void Uncloak()
        {
            CompositionTarget.Rendering -= OnRendering;
            _uncloak.Stop();
            Cloak(false);
        }

        private void Cloak(bool value)
        {
            int cloak = value ? 1 : 0;
            Native.DwmSetWindowAttribute(_hwnd, 13, ref cloak, sizeof(int));    // DWMWA_CLOAK
        }

        /// <summary>Alt を離しても閉じないようにし、検索できる状態にする。</summary>
        private void KeepOpen()
        {
            _keys.Stop();
            _mode = Mode.Open;
            ActivatePanel();
            UpdateHints();
            FocusField(ListFocus);
            if (!_easy) FollowIme();
        }

        /// <summary>日本語を書いている途中に開いたら検索や編集も日本語で、そうでなければ英数で始める。</summary>
        private void FollowIme()
        {
            if (_targetImeOn == null) return;
            InputMethod.Current.ImeState = _targetImeOn.Value ? InputMethodState.On : InputMethodState.Off;
            if (!_targetImeOn.Value) return;
            InputMethod.Current.ImeConversionMode = ImeConversionModeValues.Native | ImeConversionModeValues.FullShape | ImeConversionModeValues.Roman;
        }

        /// <summary>
        /// Windows が前面への切り替えを断ることがある。少しの間やり直し、
        /// それでもだめなら、操作できないパネルを残さないように閉じる。
        /// 前面になった後も見張る。Deactivated の知らせが来ないまま、別のウィンドウに移ることがあるため。
        /// </summary>
        private void CheckFront()
        {
            if (_mode != Mode.Open && !Writing) { _frontWatch.Stop(); return; }
            if (_staying) return;
            if (Native.GetForegroundWindow() == _hwnd) { _wasFront = true; return; }
            if (!_wasFront && ++_frontTries <= 5) { ForegroundWindow.Activate(_hwnd); return; }
            _frontWatch.Stop();
            if (_mode != Mode.Open) return;
            _lostFocusTick = Environment.TickCount;
            HidePanel();
        }

        private void ActivatePanel()
        {
            SetActivatable(true);
            ForegroundWindow.Activate(_hwnd);
            Activate();
            _frontTries = 0;
            _wasFront = false;
            _frontWatch.Start();
        }

        private void FocusField(FrameworkElement field)
        {
            UpdateLayout();
            field.Focus();
            Keyboard.Focus(field);
        }

        private void HidePanel()
        {
            _keys.Stop();
            _holdTimer.Stop();
            _mode = Mode.Hidden;
            if (_menu != null) _menu.IsOpen = false;
            _ask.Hide();
            ForgetUndo();
            DropReorder();      // 行をつかんだまま閉じても、次に開いたときに残さない
            Hide();
            ThumbCache.Clear();
            if (_editing != null && _editingSnippet) _store.DiscardSnippet(_editing);
            _editing = null;
            SetText(BodyBox, "");
            BodyImage.Source = null;
            CloseImage();
            _wide = false;      // 次に開くときは、いつもの大きさで出し直す
            ClearFill();
            CloseEasyViews();
            Items.ItemsSource = null;   // 画像などを手放す
            _rows = new List<ClipRow>();
        }

        private void SetActivatable(bool value)
        {
            int style = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW;
            style = value ? style & ~Native.WS_EX_NOACTIVATE : style | Native.WS_EX_NOACTIVATE;
            Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, style);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Alt を離したときに、ウィンドウのメニューへ移ってしまうのを防ぐ
            if (msg == Native.WM_SYSCOMMAND && ((int)wParam.ToInt64() & 0xFFF0) == Native.SC_KEYMENU) handled = true;
            return IntPtr.Zero;
        }

        // ---- 一覧 ----

        private void Reload(ClipFilter filter, Clip keep = null)
        {
            DropReorder();
            _filter = filter;
            bool snippets = filter == ClipFilter.Snippets;
            if (snippets) BuildFolderChips();
            FolderRow.Visibility = snippets && !_easy ? Visibility.Visible : Visibility.Collapsed;

            _searchWaiting = false;
            string query = SearchBox.Text;
            // 「みかn」のような打ちかけのローマ字は、まだ探す言葉に入れない
            if (_composing) query = query.TrimEnd(HalfTyped);
            string[] terms = ClipText.Terms(query);
            _rows = new List<ClipRow>();
            int pins = 0;
            foreach (Clip clip in _store.Find(filter, query, snippets ? _folder : null))
            {
                if (clip.Pinned) pins++;
                _rows.Add(new ClipRow(clip, _store, terms));
            }
            if (pins > 0 && pins < _rows.Count && !_easy) _rows[pins].Boundary = "ピン留め " + pins + "件";
            Items.ItemsSource = _rows;
            UpdateReorder();
            _homeLater = false;

            if (_rows.Count == 0)
            {
                EmptyText.Text = _easy ? (snippets ? "まだ何もありません。\n住所やあいさつなど、よく使うものを登録できます。" : "まだ何もありません。\nコピーすると、ここに並びます。")
                    : query.Trim().Length > 0 ? "見つかりませんでした"
                    : snippets ? "住所やあいさつなど、\nよく使うものを登録しておけます。"
                    : filter == ClipFilter.All ? "まだ何もありません。\nコピーすると、ここに並びます。\n\n" + _settings.HoldText + " で、いつでも開けます。"
                    : "まだありません";
                EmptyBox.Visibility = Visibility.Visible;
                EmptyAdd.Visibility = snippets && !_easy && query.Trim().Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                // ほかのタブで見つからないときは、「すべて」にあるかを数えて、そちらへ移れるようにする
                int elsewhere = !_easy && filter != ClipFilter.All && query.Trim().Length > 0 ? _store.Find(ClipFilter.All, query, null).Count() : 0;
                EmptyAll.Content = "「すべて」で見る（" + elsewhere + "件）";
                EmptyAll.Visibility = elsewhere > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (elsewhere > 0) EmptyText.Text = "このタブには見つかりませんでした";
                UpdateHints();
                return;
            }
            EmptyBox.Visibility = Visibility.Collapsed;

            int index = keep == null ? -1 : _rows.FindIndex(r => r.Clip == keep);
            // 最初は、ピン留めの次にある一番新しいコピーを選ぶ
            if (index < 0) index = query.Length == 0 && pins < _rows.Count ? pins : 0;
            Items.UpdateLayout();
            if (keep == null && _easy) ScrollToRow(Math.Max(0, index - 2), 0);      // ピン留めは2件だけ見せ、残りは上に隠す
            else if (keep == null && index > 0)
            {
                // 部品の高さは、パネルが出てからでないと分からない
                _homeLater = !IsVisible;
                if (IsVisible) GoHome();
            }
            else if (keep == null) Scroller?.ScrollToTop();
            Select(index);
        }

        private ScrollViewer Scroller => VisualTreeHelper.GetChildrenCount(Items) > 0 && Items.Template.FindName("Bd", Items) is Border b ? b.Child as ScrollViewer : null;

        /// <summary>一番新しいコピーを一番上に出す。ピン留めは、その上に隠れる。</summary>
        private void GoHome()
        {
            _homeLater = false;
            int first = _rows.FindIndex(r => r.HasBoundary);
            if (first < 0) return;
            ClipRow last = _rows[_rows.Count - 1];
            last.SetGapBelow(0);
            double rest = ScrollToRow(first, 0);
            if (rest < 0.5) return;
            // 件数が少なくて、そこまでスクロールできない。足りない分だけ下を空ける
            ScrollViewer scroller = Scroller;
            last.SetGapBelow(Math.Ceiling(rest + Math.Max(0, scroller.ViewportHeight - scroller.ExtentHeight)));
            ScrollToRow(first, 0);
        }

        /// <summary>行を、一覧の上から top の高さに出す。届かなかった分の高さを返す。</summary>
        private double ScrollToRow(int index, double top)
        {
            Items.UpdateLayout();
            ScrollViewer scroller = Scroller;
            if (scroller == null || index >= _rows.Count) return 0;
            double rest = 0;
            // 画面の外の行の高さは見積もりなので、近づくたびに測り直す
            for (int i = 0; i < 6; i++)
            {
                if (!(Items.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item))
                {
                    Items.ScrollIntoView(_rows[index]);
                    Items.UpdateLayout();
                    continue;
                }
                rest = item.TranslatePoint(new Point(), scroller).Y - top;
                if (Math.Abs(rest) < 0.5) return 0;
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + rest);
                Items.UpdateLayout();
            }
            return rest;
        }

        /// <summary>ホイールの1目盛りで、だいたい1件分動かす。Windows の「一度にスクロールする行数」にも合わせる。</summary>
        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer scroller = Scroller;
            if (scroller == null) return;
            e.Handled = true;
            SettleRows();
            int lines = SystemParameters.WheelScrollLines;
            double notch = lines < 0 ? scroller.ViewportHeight : lines * (_easy ? 28 : _large ? 30 : 17);
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset - notch * e.Delta / 120);
        }

        // ---- 大きく表示 ----

        /// <summary>一覧のまま広げて、それぞれの続きや画像を見せる。もう一度呼ぶと戻す。</summary>
        private void ToggleLarge()
        {
            if ((_mode != Mode.Hold && _mode != Mode.Open) || _easy) return;
            if (!_large && Selected == null) return;
            DropReorder();
            // 今見えている所のまま大きくする。選んでいる行が見えていればその行、見えていなければ一番上に見えている行を、同じ高さに保つ
            ScrollViewer scroll = ListScroll();
            ClipRow anchor = null;
            double top = 0;
            if (scroll != null)
            {
                double? at = TopOf(Items.SelectedItem, scroll);
                if (at is double y && y > -1 && y < scroll.ViewportHeight - 10) { anchor = (ClipRow)Items.SelectedItem; top = y; }
                else
                {
                    foreach (ClipRow row in _rows)
                    {
                        if (!(TopOf(row, scroll) is double t)) continue;
                        if (Items.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement c && t + c.ActualHeight > 1) { anchor = row; top = Math.Max(0, t); break; }
                    }
                }
            }
            SetLarge(!_large);
            PlaceAgain();
            if (anchor == null) { Select(Items.SelectedIndex); return; }
            Items.UpdateLayout();
            Items.ScrollIntoView(anchor);
            Items.UpdateLayout();
            if (TopOf(anchor, scroll) is double now)
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + now - top);
                Items.UpdateLayout();
                // 選んでいる行が大きくなって下にはみ出したら、上が隠れない所まで上げる
                if (anchor == Items.SelectedItem && TopOf(anchor, scroll) is double y2 && Items.ItemContainerGenerator.ContainerFromItem(anchor) is FrameworkElement box)
                {
                    double over = y2 + box.ActualHeight - scroll.ViewportHeight;
                    if (over > 0) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Math.Min(over, Math.Max(0, y2)));
                }
            }
            UpdateHints();
        }

        /// <summary>一覧の、上下に動く所。</summary>
        private ScrollViewer ListScroll()
        {
            DependencyObject d = Items;
            while (d != null && !(d is ScrollViewer)) d = VisualTreeHelper.GetChildrenCount(d) > 0 ? VisualTreeHelper.GetChild(d, 0) : null;
            return d as ScrollViewer;
        }

        /// <summary>行の上端が、一覧の見えている所の上から何 px か。画面に作られていない行は null。</summary>
        private double? TopOf(object item, ScrollViewer scroll)
        {
            if (item == null || !(Items.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement c) || !c.IsVisible) return null;
            try { return c.TransformToAncestor(scroll).Transform(new Point(0, 0)).Y; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>大きさが変わったときに、今の場所に合わせて出し直す。</summary>
        private void PlaceAgain()
        {
            Native.GetWindowRect(_hwnd, out Native.RECT now);
            var current = new Box(now.Left, now.Top, now.Right, now.Bottom);
            Box area = ForegroundWindow.WorkArea(_dragged ? current : _at, out double scale);
            Box box = Placement.Place(_at, _atKind, area, scale, CurrentSize, _bigText);
            if (_dragged)   // 手で動かした後は、その場所のまま広げる
            {
                int x = Math.Max(area.Left, Math.Min(now.Left, area.Right - box.Width)), y = Math.Max(area.Top, Math.Min(now.Top, area.Bottom - box.Height));
                box = new Box(x, y, x + box.Width, y + box.Height);
            }
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, box.Left, box.Top, box.Width, box.Height, Native.SWP_NOACTIVATE);
        }

        private void SetLarge(bool large)
        {
            if (_large == large) return;
            _large = large;
            ApplyRow();
        }

        private static readonly char[] HalfTyped = Enumerable.Range(0, 26)
            .SelectMany(i => new[] { (char)('a' + i), (char)('ａ' + i), (char)('A' + i), (char)('Ａ' + i) }).ToArray();

        private void Select(int index)
        {
            if (_rows.Count == 0) return;
            index = Math.Max(0, Math.Min(_rows.Count - 1, index));
            _justPasted = _plainNext = false;
            Items.SelectedIndex = index;
            Items.ScrollIntoView(_rows[index]);
            // 大きく表示しているときは、選んだ行が高くなる。高くなった後で、もう一度見える所に出す
            if (_large) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (Items.SelectedItem != null) Items.ScrollIntoView(Items.SelectedItem); }));
            UpdateHints();
        }

        /// <summary>開いている間に新しいコピーが入った。</summary>
        private void OnAdded(IReadOnlyList<Clip> clips)
        {
            // 自分でコピーし直したものは、前に登録したものの仕上がりと同じ文でも、{コピー中} に使う
            foreach (Clip clip in clips) _filled.Remove(clip);
            if (_mode == Mode.Hold && !_usedKey) Reload(_filter);
            else if (_mode == Mode.Hold || _mode == Mode.Open) Reload(_filter, Selected);
        }

        private void Move(int step)
        {
            Select(Items.SelectedIndex + step);
        }

        private Clip Selected => (Items.SelectedItem as ClipRow)?.Clip;

        private void BuildFolderChips()
        {
            List<string> folders = _store.Folders.ToList();
            if (_folder != null && !folders.Contains(_folder)) _folder = null;
            FolderChips.Children.Clear();
            if (folders.Count == 0)
            {
                var none = new TextBlock { Text = "よく使う文", FontSize = 12, Margin = new Thickness(2, 6, 0, 8) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
                FolderChips.Children.Add(none);
                return;
            }
            AddFolderChip("全部", null);
            foreach (string folder in folders) AddFolderChip(folder, folder);
        }

        private void AddFolderChip(string label, string folder)
        {
            var chip = new RadioButton
            {
                Content = label, Style = (Style)FindResource("Chip"), GroupName = "Folder",
                IsChecked = folder == _folder, Margin = new Thickness(0, 0, 6, 6),
            };
            chip.Click += (s, e) =>
            {
                _folder = folder;
                Reload(ClipFilter.Snippets);
            };
            FolderChips.Children.Add(chip);
        }

        private void UpdateHints()
        {
            UpdateReorder();
            // 短く押して開くだけの人には、キーの案内は要らない。長く押したか、キーを使ったときだけ出す。
            // 「離すと貼り付け」も、離すと本当に貼り付くようになってから出る。
            if (_easy)
            {
                EasyAdd.Visibility = _filter == ClipFilter.Snippets ? Visibility.Visible : Visibility.Collapsed;
                EasyTitle.Text = CopyOnly ? "コピーしたいものを押してください" : "貼りたいものを押してください";
                return;
            }
            bool hold = _mode == Mode.Hold && (_heldLong || _usedKey);
            // 短く押したのか、押し続けるのかが決まるまでは、どちらの案内も出さない。すぐ入れ替わって、ちらつくので
            bool waiting = _mode == Mode.Hold && !hold;
            Clip clip = Selected;
            char key = (char)_settings.Key;     // 開くキーと重なる操作は使えない
            string Cap(char c) => hold && key != c ? c.ToString() : "";
            Visibility When(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

            // 上は、探すことと見ること
            SearchIcon.Visibility = When(!hold);
            SearchCap.Visibility = When(hold);
            LargeButton.Label = _large ? "元に戻す" : "大きく";
            ScreenButton.Cap = Cap('S');

            // 下は、選んだものを使うこと
            HoldKeys.Visibility = When(hold);
            Actions.Visibility = When(!hold && !waiting);
            NextButton.Cap = _settings.Key.ToString();
            BackButton.Visibility = When(key != 'B');
            MoveText.Text = key != 'B' ? "次・前へ" : "次へ";
            MoreButton.Visibility = When(clip != null && !CopyOnly && key != 'C');
            MoreButton.Label = clip != null && IsText(clip) ? "貼って改行" : "貼って続ける";
            PinKey.Visibility = When(clip != null && !clip.IsSnippet);
            PinKey.Cap = Cap('P');
            PinKey.Label = clip != null && clip.Pinned ? "外す" : "ピン";
            bool url = clip != null && clip.Kind == ClipKind.Url;
            EditButton.Visibility = When(clip != null && CanEditItem(clip));
            EditKey.Visibility = When(clip != null && CanEditItem(clip) && !url);      // 1行に並びきらないので、URLは「開く」を出す
            OpenButton.Visibility = OpenKey.Visibility = When(url);
            OpenKey.Cap = Cap('R');
            EditKey.Cap = Cap('E');
            CloseKey.Cap = key != 'X' ? "X" : "Esc";
            // 登録したものは「編集」で直す。同じことをするボタンを2つ並べない
            RegisterButton.Visibility = When(clip != null && !clip.IsSnippet && CanRegister(clip));
            RegisterButton.Content = "登録";
            MenuButton.Visibility = When(clip != null);

            ShowHint();
        }

        /// <summary>
        /// 貼り付けるボタンや、離すとどうなるかを、行の中に1つだけ出す。
        /// マウスを乗せた行があればそこに、なければ選んでいる行に。キーを押している間は、マウスでは動かさない。
        /// </summary>
        private void ShowHint()
        {
            if (_easy) return;
            bool hold = _mode == Mode.Hold && (_heldLong || _usedKey);
            bool waiting = _mode == Mode.Hold && !hold;
            ClipRow row = (_mode == Mode.Open && Items.Tag != null ? RowUnderMouse() : null) ?? Items.SelectedItem as ClipRow;
            if (_hinted != row) _hinted?.SetHint("", false);
            _hinted = row;
            if (row == null) return;
            bool copy = CopyOnlyFor(row.Clip);
            // 書式を持つ行だけ、N で書式なしに切り替えられる。案内の長さは変えない（文の見える幅が変わらないように）
            bool canSwitch = hold && !_justPasted && row.Clip == Selected && HasStyle(row.Clip);
            bool plain = canSwitch && _plainNext;
            row.SetHint(waiting ? "" : hold && _justPasted ? "離すと閉じる"
                : plain ? "離すと書式なし"
                : hold ? (copy ? "離すとコピー" : "離すと貼り付け")
                : copy ? "コピー" : "貼り付け", !hold, canSwitch ? (plain ? "書式付き" : "書式なし") : "", plain);
        }

        private ClipRow RowUnderMouse()
        {
            var row = ItemOf(Mouse.DirectlyOver)?.DataContext as ClipRow;
            return row != null && _rows.Contains(row) ? row : null;
        }

        private void OnItemHover(object sender, MouseEventArgs e) => ShowHint();

        /// <summary>止まっているマウスの下で、行の方が動いたとき。重なりが決まり直してから見る。</summary>
        private void OnScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (Items.Tag != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowHint));
        }

        /// <summary>キーで操作し始めたら、置いてあるだけのマウスは見ない。動かせば、また効く。</summary>
        private void ForgetMouse()
        {
            if (Items.Tag == null) return;
            Items.Tag = null;
            _mouseAtOpen = null;
            ShowHint();
        }

        private static bool IsText(Clip clip) => clip.Kind == ClipKind.Text || clip.Kind == ClipKind.Url;
        private static bool CanRegister(Clip clip) => clip.IsSnippet ? clip.Text.Length <= MaxEditLength : clip.Kind == ClipKind.Image || CanEdit(clip);
        private static bool CanEdit(Clip clip) => IsText(clip) && clip.Text.Length <= MaxEditLength;
        /// <summary>「編集」を出すか。登録したものは画像でも、名前とカテゴリを直せる。履歴の画像（画像ファイルも）は、回したり大きさを変えたりできる。</summary>
        private static bool CanEditItem(Clip clip) => clip.IsSnippet ? CanRegister(clip) : CanEdit(clip) || clip.HasThumb;

        /// <summary>キーを送れる相手がいないので、クリップボードに入れるだけにする。</summary>
        private bool CopyOnly => CopyOnlyFor(Selected);
        private bool CopyOnlyFor(Clip clip) => _target == IntPtr.Zero || _targetRefusesInput
            || (_targetIsDesktop && clip?.Kind != ClipKind.Files);

        // ---- Alt を押している間の操作 ----

        private void OnHoldKey(int vk, bool repeat)
        {
            if (_mode != Mode.Hold) return;
            bool back = vk == _settings.Key && !repeat && KeySender.IsDown(Native.VK_SHIFT) && (_settings.Modifiers & Settings.ModShift) == 0;
            if (back) KeySender.SendNeutralKey();   // Alt+Shift は入力言語の切り替えにもなるので、それを防ぐ
            bool up = vk == (int)Key2.Up || back || (vk == (int)Key2.B && vk != _settings.Key && !repeat);
            bool down = vk == (int)Key2.Down || (vk == _settings.Key && !repeat);

            if (up || down)
            {
                _usedKey = true;
                Move(up ? -1 : 1);
                return;
            }
            if (vk == (int)Key2.PageDown || vk == (int)Key2.PageUp)
            {
                _usedKey = true;
                Move(vk == (int)Key2.PageUp ? -6 : 6);
                return;
            }
            if (repeat || vk == _settings.Key) return;
            _usedKey = true;

            switch ((Key2)vk)
            {
                case Key2.Escape: case Key2.X: HidePanel(); break;
                case Key2.C: PasteAndStay(); break;
                case Key2.S: ReadScreen(); break;
                case Key2.Enter:
                    // 呼び出すキーに Shift が入っているなら、その Shift は「貼って改行」ではない
                    if (KeySender.IsDown(Native.VK_SHIFT) && (_settings.Modifiers & Settings.ModShift) == 0)
                    {
                        KeySender.SendNeutralKey();     // Alt+Shift で入力言語が切り替わらないように
                        PasteNewLine();
                    }
                    else PasteSelected(_plainNext);
                    break;
                case Key2.N: SwitchPlain(); break;
                case Key2.F: KeepOpen(); break;
                case Key2.Space: ToggleLarge(); UpdateHints(); break;
                case Key2.T: case Key2.Right: CycleTab(1); break;
                case Key2.Left: CycleTab(-1); break;
                case Key2.P: TogglePin(Selected); break;
                case Key2.E: Edit(Selected); break;
                case Key2.R: OpenUrl(Selected); break;
                case Key2.Delete: DeleteQuick(Selected); break;
                case Key2.Z: Undo(); break;
            }
            if (_mode == Mode.Hold) UpdateHints();
        }

        // 仮想キーコード
        private enum Key2
        {
            Enter = 0x0D, Escape = 0x1B, Space = 0x20, PageUp = 0x21, PageDown = 0x22, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E,
            B = 'B', C = 'C', E = 'E', F = 'F', N = 'N', P = 'P', R = 'R', S = 'S', T = 'T', X = 'X', Z = 'Z',
        }

        private void OnHoldReleased(int held)
        {
            if (_mode != Mode.Hold) return;
            // coppe が少し固まっている間にパネルを押してから離すと、押したことより先に離したことが届く。押した方を先に済ませる
            if (Native.PeekMessage(out _, _hwnd, Native.WM_LBUTTONDOWN, Native.WM_LBUTTONUP, 0))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => OnHoldReleased(held)));
                return;
            }
            if (_justPasted) HidePanel();       // C で貼ったものを、もう一度貼らない
            else if (held < TapMilliseconds && !_usedKey) KeepOpen();
            else if (Selected != null) PasteSelected(_plainNext);
            else HidePanel();
        }

        private void CycleTab(int step)
        {
            RadioButton[] tabs = _easy ? new[] { EasyCopied, EasySnippets } : new[] { TabAll, TabText, TabImage, TabUrl, TabFiles, TabSnippets };
            int index = Array.FindIndex(tabs, t => t.IsChecked == true);
            tabs[(index + step + tabs.Length) % tabs.Length].IsChecked = true;
        }

        // ---- パネルが前面のときの操作 ----

        private static bool IsAltKey(KeyEventArgs e)
        {
            return e.Key == Key.System && (e.SystemKey == Key.LeftAlt || e.SystemKey == Key.RightAlt);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 行を動かしている間は、Esc でやめるだけ。ほかのキーで、一覧が変わったり消えたりしないように
            if (_reordering)
            {
                if (e.Key == Key.Escape) StopReorder(false);
                e.Handled = true;
                return;
            }
            SettleRows();
            if (IsAltKey(e)) { e.Handled = true; return; }
            if (_ask.IsOpen)
            {
                // Tab や Enter は、確かめの枠のボタンに使う
                if (e.Key == Key.Escape) { _ask.Keep(); e.Handled = true; }
                return;
            }
            if (_mode == Mode.Open && e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl && e.Key != Key.LeftShift && e.Key != Key.RightShift) ForgetMouse();
            if (e.Key == Key.ImeProcessed) return;      // 日本語の変換中
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (OnEasyKey(e, ctrl)) return;
            if (_mode == Mode.Edit)
            {
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (ImageEditing && ImageView.Dragging) { if (e.Key == Key.Escape) ImageView.CancelDrag(); }     // 動かしている間は、やめるだけ
                else if (e.Key == Key.Escape) CancelEdit();
                else if (_naming && (e.Key == Key.Enter || (e.Key == Key.S && ctrl))) FinishNaming();
                else if (_naming) return;
                else if (ImageEditing && ctrl && (e.Key == Key.Left || e.Key == Key.Right)) Turn(e.Key == Key.Left ? -90 : 90);
                else if (ImageEditing && e.Key == Key.Delete && !(Keyboard.FocusedElement is TextBox) && ImageView.DeleteSelected()) { }
                // 幅などの欄に打っている間は、その欄の Ctrl+Z に任せる
                else if (ImageEditing && ctrl && (e.Key == Key.Z || e.Key == Key.Y) && !(Keyboard.FocusedElement is TextBox)) StepImage(e.Key == Key.Y);
                else if (e.Key == Key.Enter && ctrl) FinishEdit();
                else if (e.Key == Key.S && ctrl && shift) EditNewPressed();
                else if (e.Key == Key.S && ctrl) { if (_both) SaveRegistered(); else if (_editingSnippet) FinishEdit(); else SaveEdit(); }
                else return;
                e.Handled = true;
                return;
            }

            if (_mode == Mode.Fill)
            {
                if (e.Key == Key.Escape) CancelFill();
                else if (e.Key == Key.Enter && ctrl) FinishFill();
                else if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox) NextBlank();
                else return;
                e.Handled = true;
                return;
            }

            if (_mode != Mode.Open) return;
            SearchNow();
            switch (e.Key)
            {
                case Key.Down: if (ctrl && CanReorder) MoveSelectedSnippet(1); else Move(1); break;
                case Key.Up: if (ctrl && CanReorder) MoveSelectedSnippet(-1); else Move(-1); break;
                case Key.PageDown: Move(6); break;
                case Key.PageUp: Move(-6); break;
                case Key.Enter:
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) PasteNewLine();
                    else PasteSelected();
                    break;
                case Key.Tab: CycleTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1); break;
                case Key.Escape:
                    if (_gripRow != null) StopReorder(false);       // 押しただけで、まだ動かしていない
                    else if (SearchBox.Text.Length > 0) SearchBox.Text = "";
                    else CloseAndReturn();
                    break;
                default: if (_easy) return; OnPanelKey(e, ctrl); return;
            }
            e.Handled = true;
        }

        /// <summary>かんたんモードでは使わないキー。知らずに押して、消したりしないように。</summary>
        private void OnPanelKey(KeyEventArgs e, bool ctrl)
        {
            switch (e.Key)
            {
                // 空の検索欄に空白を入れても意味がないので、代わりに大きく表示する
                case Key.Space when !ctrl && SearchBox.Text.Length == 0: ToggleLarge(); UpdateHints(); break;
                case Key.P when ctrl: TogglePin(Selected); break;
                // よそのアプリでも「書式なしで貼り付け」のキー
                case Key.V when ctrl && (Keyboard.Modifiers & ModifierKeys.Shift) != 0: PasteSelected(true); break;
                // 読み取ってすぐの Ctrl+V は、検索欄ではなく、元のアプリに貼るつもり
                case Key.V when ctrl && _afterRead && SearchBox.Text.Length == 0: PasteSelected(); break;
                case Key.E when ctrl: Edit(Selected); break;
                case Key.R when ctrl: OpenUrl(Selected); break;
                case Key.S when ctrl: ReadScreen(); break;
                case Key.Delete when ctrl: DeleteQuick(Selected); break;
                // 消した直後だけ。検索欄の打ち直しより、消したものを戻す方を先にする
                case Key.Z when ctrl && _undo != null: Undo(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void CloseAndReturn()
        {
            IntPtr target = _target;
            HidePanel();
            if (target != IntPtr.Zero && Native.IsWindow(target)) ForegroundWindow.Activate(target);
        }

        private void OnTab(object sender, RoutedEventArgs e)
        {
            if (_loading || _store == null) return;
            ForgetUndo();
            _folder = null;
            Reload((ClipFilter)Enum.Parse(typeof(ClipFilter), (string)((RadioButton)sender).Tag));
        }

        private void UpdateSearchHint()
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            // 日本語の変換中も含めて、打っている間は検索欄を広く使う
            SideButtons.Visibility = SearchHint.Visibility;
            SearchClear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>検索欄の ×。打った文字を消して、続けて打てるよう検索欄に戻る。</summary>
        private void OnSearchClear(object sender, RoutedEventArgs e)
        {
            if (_mode == Mode.Hold) KeepOpen();
            SearchBox.Text = "";
            FocusField(SearchBox);
        }

        /// <summary>このタブで見つからなかったとき、同じ言葉のまま「すべて」で探す。</summary>
        private void OnSearchAll(object sender, RoutedEventArgs e)
        {
            if (_mode == Mode.Hold) KeepOpen();
            TabAll.IsChecked = true;
            FocusField(SearchBox);
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSearchHint();
            if (_loading || _store == null) return;
            ForgetUndo();
            // 日本語入力のときの空白は、キーではなく文字として届く
            if (_mode == Mode.Open && (SearchBox.Text == " " || SearchBox.Text == "　"))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_mode != Mode.Open || SearchBox.Text.Trim().Length > 0 || SearchBox.Text.Length == 0) return;
                    SearchBox.Text = "";
                    ToggleLarge();
                    UpdateHints();
                }));
                return;
            }
            SearchLater();
        }

        /// <summary>
        /// たまっているキーを先に処理してから、一覧を作り直す。
        /// 日本語の変換中は、さらに手が止まるのを待つ。一覧を作っている間に次のキーが来ると、
        /// 変換が勝手に確定されてしまうことがあるため。
        /// </summary>
        private void SearchLater()
        {
            _searchWaiting = true;
            _searchTimer.Stop();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(_composing ? 250 : 0);
            _searchTimer.Start();
        }

        /// <summary>待っている検索があれば、今すぐ行う。打った直後の Enter や矢印が、古い一覧に効かないように。</summary>
        private void SearchNow()
        {
            _searchTimer.Stop();
            if (_searchWaiting && _mode == Mode.Open) Reload(_filter);
            _searchWaiting = false;
        }

        private void OnItemsMouseMove(object sender, MouseEventArgs e)
        {
            // 並べ替えている間は、一覧に動きを渡さない（選び直したりしないように）
            if (ReorderMove(e)) { e.Handled = true; return; }
            if (Items.Tag != null) return;
            Point now = e.GetPosition(this);
            if (_mouseAtOpen == null) _mouseAtOpen = now;
            else if ((now - _mouseAtOpen.Value).Length > 3)
            {
                Items.Tag = "moved";
                ShowHint();
            }
        }

        /// <summary>押すと選ぶだけ。貼り付けるのは、行の中のボタンか、ダブルクリック。かんたんモードでは、押すと貼り付ける。</summary>
        private void OnItemPress(object sender, MouseButtonEventArgs e)
        {
            if (IsInButton(e.OriginalSource)) return;
            e.Handled = true;
            int now = Environment.TickCount;
            // ボタンをダブルクリックしたとき、2回目が切り替わった後の一覧に当たるのを防ぐ
            bool fresh = unchecked(now - _viewTick) >= 300;
            object row = ((ListBoxItem)sender).DataContext;
            if (_easy) { _pressedRow = fresh ? row : null; return; }

            // 1回目で行の高さが変わり、2回目が隣の行に当たることがあるので、1回目の行を使う
            bool twice = e.ClickCount == 2 && _clickedRow != null && unchecked(now - _clickedTick) <= Native.GetDoubleClickTime();
            _pressedRow = twice ? _clickedRow : null;
            // 登録したものは、行のどこでもつかんで並べ替えられる。続けて押した2回目でも、動かせば貼り付けずに並べ替える
            if (twice || fresh) Grip((ClipRow)row, e, new Size(RowGrip, RowGrip));
            if (twice || !fresh) return;
            _clickedRow = row;
            _clickedTick = now;
            // Alt を押しながらでも、マウスを使ったら開いたままにする。離したときに貼り付くと驚くため
            if (_mode == Mode.Hold) KeepOpen();
            Select(_rows.IndexOf((ClipRow)row));
        }

        /// <summary>かんたんモードの、行の中の「直す」。</summary>
        private static ListBoxItem ItemOf(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ListBoxItem item) return item;
            return null;
        }

        private static bool IsInButton(object source)
        {
            for (var d = source as DependencyObject; d != null && !(d is ListBoxItem); d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is Button) return true;
            return false;
        }

        private void OnItemClick(object sender, MouseButtonEventArgs e)
        {
            if (IsInButton(e.OriginalSource)) return;
            e.Handled = true;
            object row = _pressedRow;
            _pressedRow = null;
            if (row == null || !_rows.Contains(row) || (_easy && row != ((ListBoxItem)sender).DataContext)) return;
            Items.SelectedItem = row;
            PasteSelected();
        }

        /// <summary>何もない所をつかんで動かす。</summary>
        private void OnDragBar(object sender, MouseButtonEventArgs e)
        {
            if ((_mode != Mode.Open && !Writing) || e.ButtonState != MouseButtonState.Pressed) return;
            _dragged = true;
            DragMove();
        }

        private Point? _tabPress;

        /// <summary>タブを押した。動かさずに離せばタブを選び、押したまま動かせばパネルを動かす。</summary>
        private void OnTabPress(object sender, MouseButtonEventArgs e)
        {
            _tabPress = _mode == Mode.Open || Writing ? e.GetPosition(this) : (Point?)null;
        }

        private void OnTabMove(object sender, MouseEventArgs e)
        {
            if (_tabPress == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _tabPress = null; return; }
            Vector moved = e.GetPosition(this) - _tabPress.Value;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _tabPress = null;
            // タブがつかんだままだと、離したときに選ばれてしまう。放してから動かす
            Mouse.Capture(null);
            _dragged = true;
            // 動かし始めるまでにマウスが進んだ分、先に追いつかせる。つかんだ所がマウスの下からずれないように
            Left += moved.X;
            Top += moved.Y;
            DragMove();
        }

        private void OnSettingsButton(object sender, RoutedEventArgs e)
        {
            IntPtr target = _target;
            Box at = _at;
            Anchor kind = _atKind;
            bool easySettings = EasySettingsView.IsVisible;
            Native.GetWindowRect(_hwnd, out Native.RECT here);
            HidePanel();
            _openSettings(() =>
            {
                if (_mode != Mode.Hidden) return;       // 設定を開いている間に、キーで開いていた
                Reopen(target, at, kind);
                if (easySettings && _easy) OnEasySettings(null, null);
            }, here);
        }

        private void OnScreenButton(object sender, RoutedEventArgs e) => ReadScreen();

        /// <summary>パネルを閉じて、画面の文字を囲んでもらう。</summary>
        private void ReadScreen()
        {
            IntPtr target = _target;
            HidePanel();
            _readScreen(target);
        }

        private void OnSearchPress(object sender, MouseButtonEventArgs e)
        {
            if (_mode != Mode.Hold) return;
            KeepOpen();
            e.Handled = true;
        }
        private void OnEasyClose(object sender, RoutedEventArgs e) => CloseAndReturn();
        private void OnCloseButton(object sender, RoutedEventArgs e)
        {
            if (_mode == Mode.Hold) HidePanel();
            else CloseAndReturn();
        }

        private void OnLargeButton(object sender, RoutedEventArgs e)
        {
            _usedKey = true;
            ToggleLarge();
            UpdateHints();
        }

        private void OnNextButton(object sender, RoutedEventArgs e) => MoveByButton(1);
        private void OnBackButton(object sender, RoutedEventArgs e) => MoveByButton(-1);

        private void MoveByButton(int step)
        {
            _usedKey = true;
            Move(step);
        }

        private void OnMoreButton(object sender, RoutedEventArgs e)
        {
            _usedKey = true;
            PasteAndStay();
        }

        private void OnPinButton(object sender, RoutedEventArgs e) => PinByMouse(Selected);
        private void OnPinHere(object sender, RoutedEventArgs e) => PinByMouse(((ClipRow)((FrameworkElement)sender).DataContext).Clip);

        /// <summary>境目の線を押したら、すぐ上のピン留めを見せる。</summary>
        private void OnPinLine(object sender, RoutedEventArgs e)
        {
            int first = _rows.FindIndex(r => r.HasBoundary);
            if (first >= 0 && Scroller != null) ScrollToRow(first, Math.Max(0, Scroller.ViewportHeight - 80));
        }

        /// <summary>マウスでのピン留め。貼り付けず、見ている所も動かさない。</summary>
        private void PinByMouse(Clip clip)
        {
            if (clip == null || clip.IsSnippet) return;
            // Alt を押しながらのときも、離して貼り付かないように、開いたままにする
            if (_mode == Mode.Hold) KeepOpen();
            ScrollViewer scroller = Scroller;
            double Top(ClipRow r) => Items.ItemContainerGenerator.ContainerFromItem(r) is ListBoxItem item ? item.TranslatePoint(new Point(), scroller).Y : double.NaN;
            int first = _rows.FindIndex(r => r.HasBoundary);
            bool home = first < 0 ? scroller.VerticalOffset < 1 : Math.Abs(Top(_rows[first])) < 1;
            // 動かさない目印。見えている中で一番上の、消えない行
            ClipRow mark = _rows.FirstOrDefault(r => r.Clip != clip && Top(r) > -1);
            double at = mark == null ? 0 : Top(mark);

            int index = _rows.FindIndex(r => r.Clip == clip);
            Clip keep = Selected != clip ? Selected : index + 1 < _rows.Count ? _rows[index + 1].Clip : index > 0 ? _rows[index - 1].Clip : clip;
            _store.SetPinned(clip, !clip.Pinned);
            Reload(_filter, keep);
            int now = mark == null ? -1 : _rows.FindIndex(r => r.Clip == mark.Clip);
            if (home && _rows.Any(r => r.HasBoundary)) GoHome();
            else if (home) scroller.ScrollToTop();
            else if (now >= 0) ScrollToRow(now, at);
        }
        private void OnEditButton(object sender, RoutedEventArgs e) => Edit(Selected);
        private void OnOpenButton(object sender, RoutedEventArgs e) => OpenUrl(Selected);

        private void OnRegisterButton(object sender, RoutedEventArgs e) => Register(Selected);
        private void OnPasteHere(object sender, RoutedEventArgs e)
        {
            // マウスを乗せただけの行は、まだ選ばれていない
            Items.SelectedItem = ((FrameworkElement)sender).DataContext;
            PasteSelected();
        }

        private void Register(Clip clip)
        {
            ForgetUndo();
            if (clip.IsSnippet) Edit(clip);
            else EditSnippet(_store.ToSnippet(clip), "登録する");
        }

        private void OnItemMenu(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_easy) return;
            Items.SelectedItem = ((ListBoxItem)sender).DataContext;
            if (_mode == Mode.Hold) KeepOpen();
            UpdateHints();
            ShowMenu(null);
        }

        private void OnMenuButton(object sender, RoutedEventArgs e)
        {
            if (_mode == Mode.Hold) KeepOpen();
            ShowMenu(MenuButton);
        }

        private void ShowMenu(UIElement near)
        {
            Clip clip = Selected;
            if (clip == null) return;

            var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 14 };
            menu.Placement = near == null ? PlacementMode.MousePoint : PlacementMode.Top;
            menu.PlacementTarget = near;
            // 影の場所の分を戻す（Styles.xaml の ContextMenu の余白と合わせる）
            menu.HorizontalOffset = -12;
            menu.VerticalOffset = near == null ? -8 : 14;
            void Add(string label, Action action)
            {
                var item = new MenuItem { Header = label };
                item.Click += (s, a) => action();
                menu.Items.Add(item);
            }

            Add(CopyOnly ? "コピー" : "貼り付け", () => PasteSelected());
            if (!CopyOnly && !HasBlanks(clip)) Add(IsText(clip) ? "貼って改行" : "貼って続ける", PasteAndStay);
            if (HasStyle(clip)) Add(CopyOnly ? "書式なしでコピー" : "書式なしで貼り付け", () => Paste(clip, true));
            if (HasBlanks(clip)) Add(CopyOnly ? "入力せずにコピー" : "入力せずに貼り付け", () => Paste(clip));
            if (CanEditItem(clip)) Add("編集", () => Edit(clip));
            if (clip.Kind == ClipKind.Url) Add("ブラウザで開く", () => OpenUrl(clip));
            if (clip.Kind == ClipKind.Image && !string.IsNullOrWhiteSpace(clip.Text))
                Add("画像の中の文字を" + (CopyOnly ? "コピー" : "貼り付け"), () => Paste(_store.AddText(ClipText.IsUrl(clip.Text) ? ClipKind.Url : ClipKind.Text, clip.Text, DateTime.UtcNow)));
            if (clip.Kind == ClipKind.Image) Add("画像として保存…", () => SaveImage(clip));
            menu.Items.Add(new Separator());
            if (!clip.IsSnippet) Add(clip.Pinned ? "ピンを外す" : "ピン留め", () => PinByMouse(clip));
            if (!clip.IsSnippet && CanRegister(clip)) Add("登録する", () => Register(clip));
            // 登録したものの並べ替え。端では、動かせない向きを出さない
            if (clip.IsSnippet && CanReorder)
            {
                int at = _rows.FindIndex(r => r.Clip == clip);
                if (at > 0) Add("上へ（Ctrl+↑）", () => MoveSelectedSnippet(-1));
                if (at >= 0 && at < _rows.Count - 1) Add("下へ（Ctrl+↓）", () => MoveSelectedSnippet(1));
            }
            Add(_large ? "元の大きさに戻す" : "大きく表示", () => { ToggleLarge(); UpdateHints(); });
            menu.Items.Add(new Separator());
            Add("削除", () => DeleteAsked(clip));
            ((MenuItem)menu.Items[menu.Items.Count - 1]).Tag = "danger";
            _menu = menu;
            menu.Closed += (s, a) => { if (_menu == menu) _menu = null; };
            menu.IsOpen = true;
        }

        // ---- できること ----

        /// <param name="plain">書式（文字の色や太さ、表など）を付けずに、文字だけを貼る。</param>
        private void PasteSelected(bool plain = false)
        {
            Clip clip = Selected;
            if (clip == null) return;
            if (HasBlanks(clip)) StartFill(clip.Text, clip.Title);
            else Paste(clip, plain);
        }

        /// <summary>今クリップボードにあって、書式も付いているもの。書式なしで貼る意味があるのは、これだけ（古い履歴は、もともと文字だけで貼る）。</summary>
        private bool HasStyle(Clip clip)
        {
            return IsText(clip) && _watcher.IsCurrent(clip) && ClipboardWatcher.HasStyle();
        }

        private static bool HasBlanks(Clip clip)
        {
            return clip.IsSnippet && IsText(clip) && HasBlanks(clip.Text);
        }

        private static bool HasBlanks(string text)
        {
            return text.Length <= MaxEditLength && Blanks.Has(text) && Blanks.Names(text).Count <= MaxBlanks;
        }

        /// <summary>登録したものから作って履歴に入れたもの（差し込みや穴埋めの仕上がり）。{コピー中} には使わない。</summary>
        private readonly HashSet<Clip> _filled = new HashSet<Clip>();

        /// <summary>
        /// 今コピーしているもの。登録したものの {コピー中} に入れる。画像は文字にならないので空。
        /// 登録したものを貼ると、仕上がりがクリップボードに入る。それは自分でコピーしたものではないので飛ばす。
        /// </summary>
        private string CopiedNow()
        {
            Clip last = _store.Clips.FirstOrDefault(c => !_filled.Contains(c));
            if (last == null) return "";
            if (last.Kind == ClipKind.Files) return string.Join("\r\n", last.FilePaths);
            return IsText(last) ? last.Text : "";
        }

        /// <summary>
        /// 登録したものに差し込み（{今日:月日} など）があれば、今の中身に置き換えたものを履歴に入れて返す。登録したものは元のまま。
        /// cursorBack は、貼った後に {カーソル} の所まで戻すのに ← を押す回数。
        /// </summary>
        private Clip Expand(Clip clip, out int cursorBack)
        {
            cursorBack = 0;
            if (clip == null || !clip.IsSnippet || !IsText(clip) || !Inserts.Has(clip.Text)) return clip;
            string text = Inserts.Fill(clip.Text, DateTime.Now, CopiedNow(), out cursorBack);
            if (string.IsNullOrWhiteSpace(text)) { cursorBack = 0; return clip; }
            Clip made = _store.AddText(ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text, text, DateTime.UtcNow);
            _filled.Add(made);
            return made;
        }

        /// <param name="cursorBack">貼った後に、文字カーソルを ← で戻す回数（穴埋めの後の {カーソル}）。</param>
        private async void Paste(Clip clip, bool plain = false, int cursorBack = 0)
        {
            clip = Expand(clip, out int back);
            if (back > 0) cursorBack = back;
            IntPtr target = _target;
            bool refuses = _targetRefusesInput;
            if (_targetIsDesktop && clip.Kind != ClipKind.Files) target = IntPtr.Zero;
            bool alreadyThere;
            HidePanel();
            try
            {
                await _pasting;     // C で貼っている途中なら、終わってから
                _watcher.Flush();
                // 画像ファイルは、エクスプローラーがコピーしたままだとファイルしか入っていない。画像としても入れるため、置き直す
                alreadyThere = !plain && _watcher.IsCurrent(clip) && !clip.IsImageFile;
                // 他のアプリが使っていれば、固まらずに少し待つ
                for (int i = 0; i < 60 && !ClipboardWatcher.IsFree(); i++) await Task.Delay(25);

                // 今クリップボードにあるものなら置き直さない。書式も元のまま貼り付けられる。
                // 書式なしのときは、文字だけを置き直す
                if (!alreadyThere && !await ClipboardWriter.SetAsync(_hwnd, clip, _store))
                {
                    _notify("貼り付けできませんでした", "元のファイルが見つかりません。移動か削除された可能性があります。");
                    return;
                }
                if (refuses)
                {
                    ForegroundWindow.Activate(target);
                    _notify("コピーしました", "管理者として動いているアプリには自動で貼り付けできません。Ctrl+V を押してください。");
                }
                else if (!await KeySender.PasteIntoAsync(target))
                    _notify("コピーしました", "貼り付けたい場所で Ctrl+V を押してください。");
                else await KeySender.MoveCaretBackAsync(target, cursorBack);
                if (clip.Kind == ClipKind.Image) ImageTools.ReleaseMemoryLater();
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("貼り付けできませんでした", "もう一度お試しください。");
            }
        }

        /// <summary>
        /// 選んでいるものを貼り付けて改行し、パネルは開いたままにする。続けて何件も貼るため。
        /// Alt を押したままなら C か Shift+Enter、開いたままなら Shift+Enter、マウスなら右クリックのメニューから。
        /// 改行は Enter キーではなく文字として貼る。Enter で送信されるアプリで、途中で送ってしまわないように。
        /// </summary>
        /// <summary>N。Alt を離したときに、書式なしで貼るかどうかを切り替える。書式を持つものだけ。</summary>
        private void SwitchPlain()
        {
            if (Selected == null || !HasStyle(Selected)) return;
            _plainNext = !_plainNext;
            ShowHint();
        }

        private void OnPlainSwitch(object sender, RoutedEventArgs e)
        {
            _usedKey = true;
            SwitchPlain();
        }

        private void PasteAndStay()
        {
            Clip clip = Selected;
            if (clip == null || CopyOnly) return;
            if (HasBlanks(clip)) { PasteSelected(); return; }       // 入力欄を出すので、続けては貼れない
            ForgetUndo();
            _pasting = PasteOneMore(_pasting, clip, _target);
            _justPasted = _mode == Mode.Hold;
        }

        /// <summary>Shift+Enter。貼る先がなくてコピーだけのときは、ふつうにコピーする。</summary>
        private void PasteNewLine()
        {
            if (CopyOnly) PasteSelected();
            else PasteAndStay();
        }

        private async Task PasteOneMore(Task before, Clip clip, IntPtr target)
        {
            HoldKeyboard.IPause hold = null;
            Clip picked = clip;
            await before;
            // 開いたままのときは、貼り付け先に移って貼り、パネルに戻ってくる
            bool open = _mode == Mode.Open;
            IInputElement focused = open ? Keyboard.FocusedElement : null;
            _staying = open;
            try
            {
                _watcher.Flush();
                for (int i = 0; i < 60 && !ClipboardWatcher.IsFree(); i++) await Task.Delay(25);
                clip = Expand(clip, out _);     // 続けて貼るときは、カーソルは戻さない（後ろに改行が付くため）
                Clip line = clip;
                bool enter = IsText(clip) && ForegroundWindow.WantsEnterKey(target);
                if (IsText(clip) && !enter && !clip.Text.EndsWith("\n")) line = new Clip { Kind = clip.Kind, Text = clip.Text + "\r\n" };
                if (!await ClipboardWriter.SetAsync(_hwnd, line, _store))
                {
                    _notify("貼り付けできませんでした", "元のファイルが見つかりません。移動か削除された可能性があります。");
                    return;
                }
                // Shift+Enter のとき。押し戻した Shift が、指を離した後も押されたままの扱いで残らないように、離すのを待つ
                if (_mode == Mode.Hold && (_settings.Modifiers & Settings.ModShift) == 0)
                    for (int i = 0; i < 40 && KeySender.IsDown(Native.VK_SHIFT); i++) await Task.Delay(25);
                // 待っている間に指を離していれば、普通に貼り付ける
                hold = _mode == Mode.Hold ? _keys.Pause() : null;
                bool sent = hold != null ? await KeySender.PasteWhileHeldAsync(target, hold, enter) : await KeySender.PasteIntoAsync(target, enter);
                if (!sent) _notify("貼り付けできませんでした", "貼り付けたい場所で、もう一度お試しください。");
                else FlashRow(picked);
                await Task.Delay(150);      // 貼り付け先が読み終える前に、次のものに置き換えない
                FollowCaret(target);
                if (clip.Kind == ClipKind.Image) ImageTools.ReleaseMemoryLater();
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("貼り付けできませんでした", "もう一度お試しください。");
            }
            finally
            {
                hold?.Dispose();
                if (open) BackToPanel(focused);
            }
        }

        /// <summary>
        /// 開いたまま続けて貼ったとき、貼った行を一瞬だけ濃くする。貼ったことが、貼り付け先を見なくても分かるように。
        /// 一覧が作り直されて、その行がもう見えていなければ、何もしない。
        /// </summary>
        private void FlashRow(Clip clip)
        {
            if (_mode != Mode.Hold && _mode != Mode.Open) return;
            ClipRow row = _rows.FirstOrDefault(r => r.Clip == clip);
            if (row == null || !(Items.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)) return;
            if (!(item.Template?.FindName("Flash", item) is Border flash)) return;
            var blink = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(380) };
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(380))));
            blink.Completed += (s, e) => flash.BeginAnimation(OpacityProperty, null);
            flash.BeginAnimation(OpacityProperty, blink);
        }

        private void BackToPanel(IInputElement focused)
        {
            _staying = false;
            if (_mode != Mode.Open) return;
            ActivatePanel();
            FocusField(focused as FrameworkElement ?? ListFocus);
        }

        /// <summary>貼った分だけ文字カーソルが下がり、パネルの下に隠れる。隠れたら、よける。</summary>
        private void FollowCaret(IntPtr target)
        {
            bool shown = _mode == Mode.Hold || _mode == Mode.Open;
            if (!shown || _atKind != Anchor.Caret) return;
            Box at = ForegroundWindow.GetAnchor(target, PanelPosition.Auto, out Anchor kind);
            if (kind != Anchor.Caret || (_mode != Mode.Hold && _mode != Mode.Open)) return;
            Native.GetWindowRect(_hwnd, out Native.RECT now);
            if (at.Bottom <= now.Top || at.Top >= now.Bottom || at.Right < now.Left || at.Left > now.Right) return;
            _at = at;
            Box area = ForegroundWindow.WorkArea(at, out double scale);
            Box box = Placement.Place(at, kind, area, scale, CurrentSize, _bigText);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, box.Left, box.Top, box.Width, box.Height, Native.SWP_NOACTIVATE);
        }

        private void TogglePin(Clip clip)
        {
            if (clip == null || clip.IsSnippet) return;
            ForgetUndo();
            _store.SetPinned(clip, !clip.Pinned);
            Reload(_filter, clip);
        }

        /// <summary>キーでの削除。ピン留めと登録したものは、押し間違いで消えないよう右クリックからだけ消せる。</summary>
        private void DeleteQuick(Clip clip)
        {
            if (clip != null && !clip.Pinned && !clip.IsSnippet) Delete(clip);
        }

        /// <summary>メニューからの削除。残すつもりで入れたもの（ピン留めと登録したもの）は、念のため確かめる。</summary>
        private void DeleteAsked(Clip clip)
        {
            if (clip.Pinned || clip.IsSnippet)
            {
                ActivatePanel();
                var row = new ClipRow(clip, _store);
                _ask.Show((clip.IsSnippet ? "登録したこの1件" : "ピン留めしたこの1件") + "を削除しますか？", "削除すると、元には戻せません。",
                    row.Primary, "戻る", "削除", true, () => { Delete(clip); FocusField(SearchBox); }, () => FocusField(SearchBox));
                return;
            }
            Delete(clip);
        }

        private void Delete(Clip clip)
        {
            int index = Items.SelectedIndex;
            ForgetUndo();
            ClipStore.Removed removed = _store.DeleteForUndo(clip);
            Reload(_filter, index + 1 < _rows.Count ? _rows[index + 1].Clip : index > 0 ? _rows[index - 1].Clip : null);
            // 選び直してから覚える。選び直しを「ほかの行に移った」と見なさないように
            _undo = removed;
            if (_undo == null) return;
            // 消したことと、戻し方を、一覧の下に少しの間だけ出す
            _selectedAfterDelete = Selected;
            UndoKey.Text = _mode == Mode.Hold ? "Z" : "Ctrl+Z";
            UndoBar.Visibility = Visibility.Visible;
            var left = new DoubleAnimation(1, 0, UndoTime);
            UndoLeft.BeginAnimation(GradientStop.OffsetProperty, left);
            UndoGone.BeginAnimation(GradientStop.OffsetProperty, left);
            _undoTimer.Stop();
            _undoTimer.Start();
        }

        private void OnUndo(object sender, RoutedEventArgs e) => Undo();

        /// <summary>さっき消したものを、元の場所に戻して選ぶ。</summary>
        private void Undo()
        {
            ClipStore.Removed undo = _undo;
            ForgetUndo();
            if (undo == null) return;
            Clip back;
            try { back = _store.Restore(undo); }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Log.Write(e);
                back = null;
            }
            if (back == null) { _notify("元に戻せませんでした", "消した画像のファイルを、書き戻せませんでした。"); return; }
            Reload(_filter, back);
        }

        private void ForgetUndo()
        {
            _undoTimer.Stop();
            _undo = null;
            _selectedAfterDelete = null;
            UndoBar.Visibility = Visibility.Collapsed;
        }

        private void OpenUrl(Clip clip)
        {
            if (clip == null || clip.Kind != ClipKind.Url || !ClipText.IsUrl(clip.Text)) return;
            HidePanel();
            try
            {
                // ブラウザが後ろに隠れたまま開くのを防ぐ
                KeySender.SendEmptyMouseInput();
                Native.AllowSetForegroundWindow(-1);
                Process.Start(new ProcessStartInfo(clip.Text.Trim()) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("開けませんでした", "ブラウザを起動できませんでした。");
            }
        }

        // ---- 編集 ----

        private void Edit(Clip clip)
        {
            if (clip == null || !CanEditItem(clip)) return;
            ForgetUndo();
            string ok = CopyOnly ? "コピー" : "貼り付け";
            if (!clip.IsSnippet && clip.HasThumb)
            {
                EditImage(clip, ok);
                return;
            }
            if (clip.IsSnippet)
            {
                // 上書き保存すると登録が変わり、新しく登録なら別の1件、貼り付けなら今回だけ。画像も回したり縮めたりできる
                bool image = clip.Kind == ClipKind.Image;
                if (image && !LoadImage(clip)) return;
                _snippetNote = EditNote.Text = ok + "だけなら、登録は変わりません。";
                StartEdit(clip, true, "登録したものを編集", ok, true);
                return;
            }
            bool read = clip == _readClip;
            StartEdit(clip, false, read ? "読み取った文字を直す" : "編集", ok);
            EditNote.Text = read ? "一覧の文字も、直した内容に変わります。" : "元のコピーも、一覧に残ります。";
        }

        private void OnAddSnippet(object sender, RoutedEventArgs e)
        {
            EditSnippet(new Clip { Folder = _folder ?? "", IsSnippet = true }, "登録する");
        }

        private void EditSnippet(Clip clip, string title)
        {
            StartEdit(clip, true, title, "保存");
        }

        private void StartEdit(Clip clip, bool snippet, string title, string ok, bool both = false)
        {
            _keys.Stop();
            _mode = Mode.Edit;
            _viewTick = Environment.TickCount;
            _editing = clip;
            _editingSnippet = snippet;
            _both = both;
            _naming = false;
            bool image = clip.HasThumb;
            if (!image || (snippet && !both)) CloseImage();      // 新しく登録する画像は、名前とカテゴリだけ
            ImageFields.Visibility = ImageView.Visibility = ImageKeys.Visibility = ImageOriginal.Visibility = ImageEditing ? Visibility.Visible : Visibility.Collapsed;
            EditExtras.Visibility = ImageEditing ? Visibility.Collapsed : Visibility.Visible;

            BlankButton.Visibility = InsertButton.Visibility = snippet && !image ? Visibility.Visible : Visibility.Collapsed;
            EditTitle.Text = title;
            EditOk.Content = ok;
            EditNote.Visibility = !snippet || both ? Visibility.Visible : Visibility.Collapsed;
            // 新しく登録するときは「保存」だけ。それ以外は、保存と貼り付けを並べる
            EditSave.Visibility = !snippet || both ? Visibility.Visible : Visibility.Collapsed;
            EditSave.Content = both ? "上書き保存" : "保存";
            EditSave.ToolTip = both ? "登録した内容を書き換えます（Ctrl+S）" : "貼り付けずに、一覧の一番上に入れます";
            // 登録したものは「新しく登録」で別の1件に。履歴の画像は、直してそのまま「登録」できる
            EditNew.Visibility = both || (!snippet && image) ? Visibility.Visible : Visibility.Collapsed;
            EditNew.Content = both ? "新しく登録" : "登録";
            EditNew.ToolTip = both ? "元の登録は残して、別の1件として登録します（Ctrl+Shift+S）" : "直した画像を登録します（Ctrl+Shift+S）";
            _okLabel = ok;
            // 登録したものは、入力欄・差し込むのボタンと並ぶので、1つだけ出す（ほかはボタンに乗せると出る）
            EditKeys.Text = both ? "Ctrl+S で上書き保存" : "Ctrl+S で保存" + (!snippet ? "　 Ctrl+Enter で" + ok : "");
            EditOk.ToolTip = "Ctrl+Enter";
            SnippetFields.Visibility = snippet ? Visibility.Visible : Visibility.Collapsed;
            SetText(TitleBox, clip.Title);
            FolderBox.ItemsSource = _store.Folders.ToList();
            FolderBox.Text = clip.Folder;
            BodyBox.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            bool thumb = image && !ImageEditing;
            BodyImage.Visibility = thumb ? Visibility.Visible : Visibility.Collapsed;
            BodyImage.Source = thumb ? new ClipRow(clip, _store).Thumb : null;
            SetText(BodyBox, image ? "" : clip.Text);
            _startTitle = TitleBox.Text;
            _startFolder = FolderBox.Text;
            _startBody = BodyBox.Text;
            if (ImageEditing) OpenImage();
            CheckChanged();
            EditView.Visibility = Visibility.Visible;
            FitImagePanel();

            ActivatePanel();
            FocusField(!image ? BodyBox : snippet ? (FrameworkElement)TitleBox : ScaleSlider);
            FollowIme();
            BodyBox.CaretIndex = BodyBox.Text.Length;
        }

        /// <summary>欄が空の間だけ、例を薄く出す。書き始めるときは消す。</summary>
        private static void ShowExample(Control field, TextBlock example)
        {
            void Update() => example.Visibility = (field is ComboBox combo ? combo.Text : ((TextBox)field).Text).Length == 0 && !field.IsKeyboardFocusWithin
                ? Visibility.Visible : Visibility.Collapsed;
            field.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => Update()));
            field.IsKeyboardFocusWithinChanged += (s, e) => Update();
            field.IsVisibleChanged += (s, e) => Update();
        }

        /// <summary>前に編集した内容が Ctrl+Z で出てこないよう、取り消しの記録も消して入れ替える。</summary>
        private static void SetText(TextBox box, string text)
        {
            box.IsUndoEnabled = false;
            box.Text = text;
            box.IsUndoEnabled = true;
        }

        private void OnEditOk(object sender, RoutedEventArgs e) { if (_naming) FinishNaming(); else FinishEdit(); }
        private void OnEditCancel(object sender, RoutedEventArgs e) => CancelEdit();

        private void FinishEdit()
        {
            string text = BodyBox.Text;
            bool image = _editing.Kind == ClipKind.Image;
            if (!image && string.IsNullOrWhiteSpace(text)) { FocusField(BodyBox); return; }

            if (_both && HasBlanks(text))
            {
                string name = _editing.Title;
                _editing = null;
                EditView.Visibility = Visibility.Collapsed;
                StartFill(text, name);
                return;
            }
            if (ImageEditing)
            {
                FinishImageEdit(true);
                return;
            }
            if (_editingSnippet && _both && Inserts.Has(text))
            {
                // 登録したものを直して今回だけ貼るときも、差し込みを置き換える（直した文は、登録したものではなくなるため）
                if (TooLong(text)) return;
                string filled = Inserts.Fill(text, DateTime.Now, CopiedNow(), out int cursorBack);
                if (string.IsNullOrWhiteSpace(filled)) { FocusField(BodyBox); return; }
                Clip made = _store.AddText(ClipText.IsUrl(filled) ? ClipKind.Url : ClipKind.Text, filled, DateTime.UtcNow);
                _filled.Add(made);
                _editing = null;
                Paste(made, cursorBack: cursorBack);
                return;
            }
            if (!_editingSnippet || _both)
            {
                Clip edited = KeepEdited(text);
                _editing = null;
                Paste(edited);
                return;
            }

            SaveSnippet();
        }

        /// <summary>登録したものの「保存」。登録した内容を書き換えて、一覧に戻る。</summary>
        private void SaveRegistered()
        {
            if (EditSave.IsEnabled && EditSave.Visibility == Visibility.Visible) SaveSnippet();
        }

        /// <param name="named">名前を確かめた後。同じ名前があっても、そのまま保存する。</param>
        private async void SaveSnippet(bool named = false)
        {
            string text = BodyBox.Text;
            bool image = _editing.Kind == ClipKind.Image;
            if (!image && string.IsNullOrWhiteSpace(text)) { FocusField(BodyBox); return; }
            if (!image && TooLong(text)) return;
            if (!named && NameTaken(_editing)) { StartNaming(false); return; }
            if (image && ImageChanged)
            {
                Clip editing = _editing;
                EditedImage bits = await BuildEdited();
                if (bits == null || _editing != editing) return;
                _store.ReplaceImage(editing, bits.Hash, bits.Width, bits.Height, bits.Png, bits.Thumb);
            }
            if (!image)
            {
                _editing.Text = text;
                _editing.Kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
            }
            _editing.Title = TitleBox.Text.Trim();
            _editing.Folder = FolderBox.Text.Trim();
            Clip saved = _editing;
            _store.SaveSnippet(saved);
            ShowSavedSnippet(saved);
        }

        /// <summary>登録したものの一覧に戻って、保存したものを選ぶ。</summary>
        private void ShowSavedSnippet(Clip saved)
        {
            BackToList();
            if (_folder != null && saved.Folder != _folder) _folder = null;
            _loading = true;
            SearchBox.Text = "";
            TabSnippets.IsChecked = true;
            _loading = false;
            Reload(ClipFilter.Snippets, saved);
        }

        /// <summary>直したものを新しい1件として入れ、元の履歴は残す。読み取ったばかりの文字だけは、入れ替える。</summary>
        private Clip KeepEdited(string text)
        {
            if (text == _editing.Text) return _editing;
            ClipKind kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
            if (_editing != _readClip) return _store.AddText(kind, text, DateTime.UtcNow);
            bool had = _store.HasText(kind, text);
            Clip edited = _store.ReplaceText(_editing, kind, text, DateTime.UtcNow);
            _readClip = had ? null : edited;
            return edited;
        }

        /// <summary>貼り付けずに、一覧の一番上に入れて戻る。閉じた後の Ctrl+V でも貼れるよう、コピーもしておく。</summary>
        private void SaveEdit()
        {
            if (!EditSave.IsEnabled || EditSave.Visibility != Visibility.Visible) return;
            if (ImageEditing)
            {
                FinishImageEdit(false);
                return;
            }
            Clip edited = KeepEdited(BodyBox.Text);
            BackToList();
            _loading = true;
            SearchBox.Text = "";
            TabAll.IsChecked = true;
            _loading = false;
            Reload(ClipFilter.All, edited);
            _afterRead = true;
            _pasting = PutOnClipboard(_pasting, edited);
        }

        private async Task PutOnClipboard(Task before, Clip clip)
        {
            await before;
            try
            {
                _watcher.Flush();
                for (int i = 0; i < 60 && !ClipboardWatcher.IsFree(); i++) await Task.Delay(25);
                await ClipboardWriter.SetAsync(_hwnd, clip, _store);
            }
            catch (Exception e) { Log.Write(e); }      // 一覧には入っているので、選べば貼れる
        }

        /// <summary>何も直していない間は、保存するものがない。</summary>
        private void CheckChanged()
        {
            if (_editing == null) return;
            bool filled = _editing.HasThumb || !string.IsNullOrWhiteSpace(BodyBox.Text);
            EditSave.IsEnabled = filled && (_both ? Edited : ImageEditing ? ImageChanged : BodyBox.Text != _editing.Text);
            EditOk.IsEnabled = filled;
            EditNew.IsEnabled = filled;
        }

        /// <summary>開いたときから、何か変えたか。</summary>
        private bool Edited => _editing != null && (BodyBox.Text != _startBody || ImageChanged
            || (_editingSnippet && (TitleBox.Text != _startTitle || FolderBox.Text != _startFolder)));

        private void OnEditSave(object sender, RoutedEventArgs e)
        {
            if (_both) SaveRegistered();
            else SaveEdit();
        }

        // ---- 新しく登録 ----

        private bool _naming, _namingAdds;
        private Visibility _namingNewShown, _namingSaveShown;
        private string _okLabel = "", _snippetNote = "", _namingFrom = "", _namingNote = "", _namingKeys = "";

        private void OnEditNew(object sender, RoutedEventArgs e) => EditNewPressed();

        private void EditNewPressed()
        {
            if (EditNew.Visibility != Visibility.Visible || !EditNew.IsEnabled || _naming) return;
            if (_both) RegisterNew(false);
            else RegisterEditedImage();
        }

        /// <summary>
        /// 同じカテゴリに、同じ名前の登録がもうあるか。並ぶと見分けにくいので、そのときは名前を確かめる。
        /// except は、上書きするときの自分自身（自分とは重ならない）。名前がなければ、中身で見分けられるので確かめない。
        /// </summary>
        private bool NameTaken(Clip except) => NameTaken(TitleBox.Text, FolderBox.Text, except);

        /// <summary>
        /// 登録するには長すぎるか。長すぎるものは「編集」を出さないので、登録すると直すことも消すこともできなくなる（かんたんモード）。
        /// 長すぎれば知らせて true。
        /// </summary>
        private bool TooLong(string text)
        {
            if (text.Length <= MaxEditLength) return false;
            _notify("登録できませんでした", "長すぎます。" + (MaxEditLength / 10000) + "万文字までにしてください。");
            return true;
        }

        private bool NameTaken(string title, string folder, Clip except)
        {
            title = (title ?? "").Trim();
            folder = (folder ?? "").Trim();
            return title.Length > 0 && _store.Snippets.Any(s => s != except && s.Title.Trim() == title && s.Folder.Trim() == folder);
        }

        /// <summary>
        /// 重ならない名前の案。元の名前のまま新しく登録するなら「地図のコピー」、自分で付けた名前なら「地図 2」。
        /// それも重なれば「地図のコピー 2」「地図 3」のように、空いている番号を付ける。
        /// </summary>
        private string FreeName(bool copy) => FreeName(TitleBox.Text, FolderBox.Text, copy, _editing);

        private string FreeName(string title, string folder, bool copy, Clip except)
        {
            title = (title ?? "").Trim();
            folder = (folder ?? "").Trim();
            var used = new HashSet<string>(_store.Snippets.Where(s => s != except && s.Folder.Trim() == folder).Select(s => s.Title.Trim()));
            if (copy)
            {
                string name = title + "のコピー";
                if (!used.Contains(name)) return name;
                title = name;
            }
            for (int i = 2; ; i++)
                if (!used.Contains(title + " " + i)) return title + " " + i;
        }

        /// <summary>
        /// 名前を確かめる。名前の欄を重ならない案にして、そのまま Enter で登録（保存）できるようにする。
        /// adding は「新しく登録」から。そうでなければ、上書き保存か、初めての登録。
        /// </summary>
        private void StartNaming(bool adding)
        {
            _naming = true;
            _namingAdds = adding;
            _namingFrom = TitleBox.Text;
            _namingNote = EditNote.Text;
            _namingKeys = EditKeys.Text;
            _namingNewShown = EditNew.Visibility;
            _namingSaveShown = EditSave.Visibility;
            bool same = TitleBox.Text.Trim() == _startTitle.Trim() && FolderBox.Text.Trim() == _startFolder.Trim();
            TitleBox.Text = FreeName(adding && same);
            EditNew.Visibility = EditSave.Visibility = Visibility.Collapsed;
            string verb = adding || !_store.Snippets.Contains(_editing) ? "登録" : "保存";
            EditOk.Content = verb + (verb == "登録" ? "する" : "");
            EditOk.IsEnabled = true;
            EditNote.Text = "同じカテゴリに同じ名前があるので、名前を確かめてから" + verb + "します。";
            EditKeys.Text = "Enter で" + verb + "　 Esc で戻る";
            FocusField(TitleBox);
            TitleBox.SelectAll();
        }

        /// <summary>確かめた名前で、登録（保存）する。</summary>
        private void FinishNaming()
        {
            if (_namingAdds) RegisterNew(true);
            else
            {
                _naming = false;
                SaveSnippet(true);
            }
        }

        /// <summary>名前の確かめをやめて、直していた画面に戻る。直した中身はそのまま。</summary>
        private void StopNaming()
        {
            _naming = false;
            TitleBox.Text = _namingFrom;
            EditNew.Visibility = _namingNewShown;
            EditSave.Visibility = _namingSaveShown;
            EditOk.Content = _okLabel;
            EditNote.Text = _namingNote;
            EditKeys.Text = _namingKeys;
            CheckChanged();
            FocusField(_editing != null && _editing.HasThumb ? (FrameworkElement)TitleBox : BodyBox);
        }

        /// <summary>直したものを、元の登録とは別の1件として登録する。元の登録は変えない。</summary>
        private async void RegisterNew(bool named)
        {
            if (_editing == null) return;
            if (!named && NameTaken(null)) { StartNaming(true); return; }
            Clip source = _editing;
            bool image = source.Kind == ClipKind.Image;
            string text = BodyBox.Text;
            if (!image && string.IsNullOrWhiteSpace(text)) { FocusField(BodyBox); return; }
            if (!image && TooLong(text)) return;
            Clip made;
            if (!image) made = new Clip { Kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text, Text = text };
            else if (ImageChanged)
            {
                EditedImage bits = await BuildEdited();
                if (bits == null || _editing != source) return;
                made = _store.NewImageSnippet(bits.Hash, bits.Width, bits.Height, bits.Png, bits.Thumb);
            }
            else made = _store.ToSnippet(source);
            made.Title = TitleBox.Text.Trim();
            made.Folder = FolderBox.Text.Trim();
            _store.SaveSnippet(made);
            _naming = false;
            ShowSavedSnippet(made);
        }

        /// <summary>履歴の画像を直して、そのまま登録する。直した画像は一覧にも入れて、登録する画面へ進む。</summary>
        private async void RegisterEditedImage()
        {
            Clip source = _editing, target = source;
            if (ImageChanged || source.Kind != ClipKind.Image)
            {
                EditedImage bits = await BuildEdited();
                if (bits == null || _editing != source) return;
                target = _store.AddImage(bits.Hash, bits.Width, bits.Height, bits.Png, bits.Thumb, DateTime.UtcNow);
            }
            _editing = null;
            CloseImage();
            EditSnippet(_store.ToSnippet(target), "登録する");
        }

        /// <summary>変えたのに戻ろうとしたら、確かめる。うっかり押して、打った文が消えないように。</summary>
        private void CancelEdit()
        {
            if (_naming) { StopNaming(); return; }
            if (!Edited) { BackToList(); return; }
            bool fresh = _editingSnippet && !_store.Snippets.Contains(_editing);
            _ask.Show("変更を保存せずに戻りますか？", fresh ? "入力した内容は、保存されません。" : "直した内容は、保存されません。",
                null, "編集を続ける", "保存せずに戻る", true, BackToList);
        }

        // ---- 画像を直す ----

        private BitmapSource _imageFull, _imagePreview;
        private ImageEdit _image;
        private bool _sizing;

        /// <summary>画像（画像ファイルも、登録したものの画像も）を直している。新しく登録する画像は、名前とカテゴリだけ。</summary>
        private bool ImageEditing => _editing != null && _editing.HasThumb && _image != null;

        /// <summary>回す、大きさを変える、描く、切り抜く、のどれかをしたか。</summary>
        private bool ImageChanged => ImageEditing && _image.Changed;

        private void CloseImage()
        {
            _imageFull = _imagePreview = null;
            _image = null;
            ImageView.Open(null, null);
        }

        private void EditImage(Clip clip, string ok)
        {
            if (!LoadImage(clip)) return;
            EditNote.Text = "元の画像も、一覧に残ります。";
            StartEdit(clip, false, "画像を直す", ok);
        }

        /// <summary>直すために、元の大きさで読む。画像ファイルは元のファイルから。読めなければ知らせて false。</summary>
        private bool LoadImage(Clip clip)
        {
            BitmapSource full;
            try
            {
                if (clip.IsImageFile)
                {
                    string path = clip.FilePaths[0];
                    if (!System.IO.File.Exists(path))
                    {
                        _notify("開けませんでした", "元のファイルが見つかりません。移動か削除された可能性があります。");
                        return false;
                    }
                    full = ImageTools.FromFile(path, 0, out _, out _);
                }
                else full = ImageTools.FromPng(_store.ReadImage(clip));
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("開けませんでした", "画像を読み込めませんでした。");
                return false;
            }
            _imageFull = full;
            // 画面で見せる分。広げたパネルを、細かい画面（200%）で見ても粗くならない大きさ
            _imagePreview = ImageTools.Shrink(full, 1400, 1400);
            _image = new ImageEdit(full.PixelWidth, full.PixelHeight);
            return true;
        }

        /// <summary>直す画面を、はじめの状態にする。いつも四角と赤から始める（前に使った道具だと、引き方の違いに戸惑う）。</summary>
        private void OpenImage()
        {
            ImageView.Open(_image, _imagePreview);
            ToolBoxButton.IsChecked = true;
            InkRed.IsChecked = true;
            ImageOriginal.Text = "元の大きさ " + _image.Width + " × " + _image.Height;
            ShowImageEdit(null);
        }

        private void OnTurnLeft(object sender, RoutedEventArgs e) => Turn(-90);
        private void OnTurnRight(object sender, RoutedEventArgs e) => Turn(90);

        /// <summary>回す。大きさの割合はそのまま、幅と高さが入れ替わる。描いたものと切り抜きも、一緒に回る。</summary>
        private void Turn(int degrees)
        {
            if (!ImageEditing) return;
            ImageView.CancelDrag();
            _image.Commit();        // 幅を打っている途中だったら、そこまでを1回と数える
            _image.Rotate(degrees);
            _image.Commit();
            ImageView.Refresh();
            ShowImageEdit(null);
        }

        private void OnToolPicked(object sender, RoutedEventArgs e)
        {
            MarkTool tool = sender == ToolCropButton ? MarkTool.Crop : sender == ToolArrowButton ? MarkTool.Arrow : MarkTool.Box;
            // 切り抜きに色はないので、色の代わりに「切り抜きを外す」を出す
            Inks.Visibility = tool == MarkTool.Crop ? Visibility.Collapsed : Visibility.Visible;
            WholeButton.Visibility = tool == MarkTool.Crop ? Visibility.Visible : Visibility.Collapsed;
            if (ImageEditing) ImageView.Tool = tool;
        }

        private void OnInkPicked(object sender, RoutedEventArgs e)
        {
            if (ImageEditing) ImageView.MarkColor = sender == InkWhite ? MarkColor.White : sender == InkBlack ? MarkColor.Black : MarkColor.Red;
        }

        private void OnWhole(object sender, RoutedEventArgs e) => ImageView.ClearCrop();

        /// <summary>選んだものの色に、色のボタンを合わせる。次に描く色も、それになる。</summary>
        private void OnMarkPicked()
        {
            if (!(ImageView.Selected is Mark mark)) return;
            (mark.Color == MarkColor.White ? InkWhite : mark.Color == MarkColor.Black ? InkBlack : InkRed).IsChecked = true;
        }

        private bool _scaleGrabbed;

        /// <summary>つまみを動かしている間は、離すまでをまとめて1回と数える。</summary>
        private void OnScaleGrabbed(object sender, DragStartedEventArgs e) => _scaleGrabbed = true;

        private void OnScaleDropped(object sender, DragCompletedEventArgs e)
        {
            _scaleGrabbed = false;
            _image?.Commit();
            ShowImageEdit(null);
        }

        /// <summary>幅や高さの欄を離れたら、打った数字を1回と数える。</summary>
        private void OnSizeLeft(object sender, KeyboardFocusChangedEventArgs e)
        {
            _image?.Commit();
            ShowImageEdit(null);
        }

        private void OnImageUndo(object sender, RoutedEventArgs e) => StepImage(false);
        private void OnImageRedo(object sender, RoutedEventArgs e) => StepImage(true);

        /// <summary>1つ取り消すか、やり直す。</summary>
        private void StepImage(bool redo)
        {
            if (!ImageEditing || _naming || !ImageView.IsEnabled) return;       // 仕上げを作っている間は、変えない
            ImageView.CancelDrag();
            if (redo ? _image.Redo() : _image.Undo())
            {
                ImageView.Reload();
                ShowImageEdit(null);
            }
            ImageView.Focus();      // ボタンが押せなくなっても、続けて Ctrl+Z や Ctrl+Y が効くように
        }

        private void OnScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_sizing || !ImageEditing) return;
            _image.SetShrink(ScaleSlider.Value / 100);
            if (!_scaleGrabbed) _image.Commit();
            ShowImageEdit(ScaleSlider);
        }

        /// <summary>幅か高さを打ったら、縦横の比率を保って、もう一方を決める。元より大きくはしない。</summary>
        private void OnSizeTyped(object sender, TextChangedEventArgs e)
        {
            if (_sizing || !ImageEditing) return;
            var box = (TextBox)sender;
            string digits = new string(box.Text.Trim().Select(c => c >= '０' && c <= '９' ? (char)(c - '０' + '0') : c).ToArray());     // 全角の数字でも
            if (!int.TryParse(digits, out int typed) || typed < 1) return;
            _image.SetShrink(typed / (double)(box == WidthBox ? _image.FullWidth : _image.FullHeight));
            ShowImageEdit(box);
        }

        /// <summary>欄に数字を入れる。欄の中の Ctrl+Z が、打つ前の古い数字まで戻らないように、欄の控えは消しておく。</summary>
        private static void ShowSize(TextBox box, int size)
        {
            string text = size.ToString();
            if (box.Text == text) return;
            box.IsUndoEnabled = false;
            box.Text = text;
            box.IsUndoEnabled = true;
        }

        private DispatcherTimer _imageLater;

        /// <summary>
        /// 画像の上で何かが変わった。つかんで動かしている間は、数字の欄などは少し遅れてまとめて直す。
        /// 動くたびに直すと、切り抜きで1回 12ms ほどかかり、つかんだ所がマウスに遅れやすくなる。
        /// </summary>
        private void OnImageEdited()
        {
            if (!ImageView.Dragging) { _imageLater?.Stop(); _image?.Commit(); ShowImageEdit(null); return; }
            if (_imageLater == null)
            {
                _imageLater = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(80) };
                _imageLater.Tick += (s, e) => { _imageLater.Stop(); ShowImageEdit(null); };
            }
            if (!_imageLater.IsEnabled) _imageLater.Start();
        }

        /// <summary>直した大きさなどを見せる。skip は、今さわっている欄（打っている途中の数字を書き換えないように）。</summary>
        private void ShowImageEdit(FrameworkElement skip)
        {
            if (!ImageEditing) return;
            _sizing = true;
            try
            {
                if (skip != ScaleSlider) ScaleSlider.Value = Math.Max(5, Math.Round(_image.Shrink * 20) * 5);
                ScaleText.Text = Math.Round(_image.Shrink * 100) + "%";
                if (skip != WidthBox) ShowSize(WidthBox, _image.OutWidth);
                if (skip != HeightBox) ShowSize(HeightBox, _image.OutHeight);
                ImageUndo.IsEnabled = _image.CanUndo;
                ImageRedo.IsEnabled = _image.CanRedo;
                WholeButton.IsEnabled = _image.Crop != null;
                AutomationProperties.SetName(ImageView, "直した画像 " + _image.OutWidth + " × " + _image.OutHeight);
                int boxes = _image.Marks.Count(m => m.Kind == MarkTool.Box);
                AutomationProperties.SetHelpText(ImageView, "四角 " + boxes + "、矢印 " + (_image.Marks.Count - boxes) + (_image.Crop != null ? "、切り抜きあり" : ""));
                // 登録したものを上書きすると、縮めた分、切った所、描いた下は、元に戻せない
                if (_editingSnippet && _both && !_naming)
                    EditNote.Text = _snippetNote + (_image.Marks.Count > 0 || _image.Crop != null ? "　上書きすると、元の画像には戻せません。" : _image.Resized ? "　上書きすると、元の大きさには戻せません。" : "");
            }
            finally { _sizing = false; }
            CheckChanged();
        }

        // ---- 画像を直す間だけ、パネルを広げる ----

        private bool _wide;
        private Box _beforeWide, _wideBox;
        private double _beforeScale;

        /// <summary>
        /// 画像を直している間だけ広げ、終わったら戻す。中身を入れ替えた後、画面に出る前に呼ぶ。
        /// 場所と大きさは SetWindowPos で一度に変える（Left や Width を1つずつ変えると、途中の形が見える）。
        /// </summary>
        private void FitImagePanel()
        {
            if (_wide == ImageEditing || _hwnd == IntPtr.Zero) return;
            Native.GetWindowRect(_hwnd, out Native.RECT r);
            var now = new Box(r.Left, r.Top, r.Right, r.Bottom);
            Box area = ForegroundWindow.WorkArea(new Box((now.Left + now.Right) / 2, (now.Top + now.Bottom) / 2, (now.Left + now.Right) / 2 + 1, (now.Top + now.Bottom) / 2 + 1), out double scale);
            _wide = !_wide;
            Box box;
            if (_wide)
            {
                _beforeWide = now;
                _beforeScale = scale;
                box = Placement.Widen(now, area, scale, _bigText);
            }
            // 直している間に手で動かしていたら、その場所で縮める。動かしていなければ、広げる前の場所へ
            else if (now.Left != _wideBox.Left || now.Top != _wideBox.Top)
                box = Placement.Around(now, (int)Math.Round(_beforeWide.Width * scale / _beforeScale), (int)Math.Round(_beforeWide.Height * scale / _beforeScale), area);
            else box = _beforeWide;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, box.Left, box.Top, box.Width, box.Height, Native.SWP_NOACTIVATE);
            UpdateLayout();
            if (!_wide) return;
            Native.GetWindowRect(_hwnd, out r);
            _wideBox = new Box(r.Left, r.Top, r.Right, r.Bottom);
        }

        private sealed class EditedImage
        {
            public string Hash;
            public int Width, Height;
            public byte[] Png, Thumb;
        }

        /// <summary>直した画像を作る。作っている間は、ボタンをもう一度押せないようにする。作れなければ知らせて null。</summary>
        private async Task<EditedImage> BuildEdited()
        {
            ImageView.CancelDrag();
            EditOk.IsEnabled = EditSave.IsEnabled = EditNew.IsEnabled = false;
            ImageFields.IsEnabled = ImageView.IsEnabled = false;       // 作っている間に描いても、できあがりには入らない
            try
            {
                // 回して縮めるのは、読み込んだ画面の側で。できあがった画像を、別の所で PNG にする
                BitmapSource result = MarkPainter.Build(_imageFull, _image);
                return await Task.Run(() => new EditedImage
                {
                    Hash = ImageTools.PixelHash(result),
                    Width = result.PixelWidth,
                    Height = result.PixelHeight,
                    Png = _store.EncryptImage(ImageTools.ToPng(result)),
                    Thumb = _store.EncryptImage(ImageTools.ToPng(ImageTools.Shrink(result, 240, 160))),
                });
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("直せませんでした", "画像を作れませんでした。");
                CheckChanged();
                return null;
            }
            finally
            {
                ImageFields.IsEnabled = ImageView.IsEnabled = true;
                ImageTools.ReleaseMemoryLater();
            }
        }

        /// <summary>直した画像を新しく履歴に入れて、貼るか、一覧に戻る。元の画像はそのまま残す。</summary>
        private async void FinishImageEdit(bool paste)
        {
            Clip editing = _editing;
            if (!ImageChanged)
            {
                if (!paste) return;
                _editing = null;
                CloseImage();
                Paste(editing);
                return;
            }
            EditedImage bits = await BuildEdited();
            if (bits == null) return;
            Clip made = _store.AddImage(bits.Hash, bits.Width, bits.Height, bits.Png, bits.Thumb, DateTime.UtcNow);
            if (_editing != editing) return;        // 作っている間に、ほかの操作に移った（直したものは一覧に入っている）
            CloseImage();
            if (paste)
            {
                _editing = null;
                Paste(made);
                return;
            }
            BackToList();
            _loading = true;
            SearchBox.Text = "";
            TabAll.IsChecked = true;
            _loading = false;
            Reload(ClipFilter.All, made);
            _afterRead = true;
            _pasting = PutOnClipboard(_pasting, made);
        }

        /// <summary>編集をやめて、元の一覧（検索の途中ならその続き）に戻る。</summary>
        private void BackToList()
        {
            CloseImage();
            if (_editing != null && _editingSnippet) _store.DiscardSnippet(_editing);
            _editing = null;
            ClearFill();
            CloseEasyViews();
            EditView.Visibility = FillView.Visibility = Visibility.Collapsed;
            _mode = Mode.Open;
            _viewTick = Environment.TickCount;
            // 直している間に、設定から履歴を消したなど、一覧が変わっているかもしれない。作り直す
            Clip keep = Selected;
            Reload(_filter, keep != null && (_store.Clips.Contains(keep) || _store.Snippets.Contains(keep)) ? keep : null);
            UpdateHints();
            FitImagePanel();
            FocusField(ListFocus);
        }

        /// <summary>選んだ文字を穴にする。選んでいなければ、新しい穴を入れて名前を打てるようにする。</summary>
        private void OnInsertBlank(object sender, RoutedEventArgs e)
        {
            string name = BodyBox.SelectedText.Trim();
            if (name.Length == 0 || name.Length > 40 || name.IndexOfAny(new[] { '{', '}', '｛', '｝', '\r', '\n' }) >= 0)
            {
                BodyBox.CaretIndex = BodyBox.SelectionStart + BodyBox.SelectionLength;
                name = "宛名";
            }
            int start = BodyBox.SelectionStart;
            BodyBox.SelectedText = "{{" + name + "}}";
            FocusField(BodyBox);
            BodyBox.Select(start + 2, name.Length);
        }

        /// <summary>
        /// 差し込み。今日の日付（書き方を選ぶ）、今の時刻、コピー中のもの、貼った後のカーソルを、打っている所に入れる。
        /// </summary>
        private void OnInsertToken(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 14, PlacementTarget = InsertButton, Placement = PlacementMode.Top };
            menu.HorizontalOffset = -12;
            menu.VerticalOffset = 14;
            DateTime now = DateTime.Now;
            void Add(string label, string token, string name)
            {
                var item = new MenuItem { Header = label };
                AutomationProperties.SetName(item, name);
                item.Click += (s, a) => PutToken(token);
                menu.Items.Add(item);
            }
            var day = new MenuItem { Header = "今日の日付（書き方を選ぶ）", IsEnabled = false, Focusable = false };
            day.SetResourceReference(ForegroundProperty, "Sub");
            menu.Items.Add(day);
            foreach (string format in Inserts.DayFormats)
                Add("　" + Inserts.Day(now, format), Inserts.Token(Inserts.Today, format), "今日の日付 " + format);
            menu.Items.Add(new Separator());
            Add("今の時刻（" + now.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture) + "）", Inserts.Token(Inserts.Time), "今の時刻");
            Add("コピー中のもの", Inserts.Token(Inserts.Copied), "コピー中のもの");
            Add("貼った後のカーソルの位置", Inserts.Token(Inserts.Cursor), "貼った後のカーソルの位置");
            _menu = menu;
            menu.Closed += (s, a) => { if (_menu == menu) _menu = null; };
            menu.IsOpen = true;
        }

        private void PutToken(string token)
        {
            int at = BodyBox.SelectionStart;
            BodyBox.SelectedText = token;
            FocusField(BodyBox);
            BodyBox.Select(at + token.Length, 0);
        }

        // ---- 穴埋め ----

        /// <summary>編集や穴埋めの途中。ほかのウィンドウを見に行っても閉じない。</summary>
        private bool Writing => _mode == Mode.Edit || _mode == Mode.Fill;

        private readonly List<TextBox> _fillBoxes = new List<TextBox>();
        private readonly List<Run> _fillCopies = new List<Run>();

        private void StartFill(string text, string title)
        {
            _keys.Stop();
            _mode = Mode.Fill;
            _viewTick = Environment.TickCount;
            ClearFill();
            _fillText = text;
            FillTitle.Text = title.Length > 0 ? title : "入力して" + (CopyOnly ? "コピー" : "貼り付け");
            FillOk.Content = CopyOnly ? "コピー" : "貼り付け";
            WriteFill();
            FillView.Visibility = Visibility.Visible;
            UpdateFill();

            ActivatePanel();
            FocusField(_fillBoxes.FirstOrDefault(b => b.Text.Length == 0) ?? _fillBoxes.First());
            FollowIme();
        }

        /// <summary>文をそのまま並べ、穴の所だけ入力欄にする。同じ名前の穴の2つ目からは、入れたものを写す。</summary>
        private void WriteFill()
        {
            FillBody.Inlines.Clear();
            // 差し込みの中身は、この画面を開いた時のもの。貼るときは、貼る時の中身に置き換える
            DateTime now = DateTime.Now;
            string copied = CopiedNow();
            bool inserts = false;
            foreach (Blanks.Part part in Blanks.Split(_fillText))
            {
                if (part.Name == null)
                {
                    foreach (Inserts.Piece piece in Inserts.Preview(part.Text, now, copied))
                    {
                        if (!piece.Insert) { FillBody.Inlines.Add(new Run(piece.Text)); continue; }
                        inserts = true;
                        FillBody.Inlines.Add(InsertRun(piece));
                    }
                    continue;
                }
                // 欄の左は、余白ではなく空白で空ける。折り返して行の始まりに来たときは消えるので、上下の行と左端がそろう
                string before = (FillBody.Inlines.LastInline as Run)?.Text;
                if (before == null ? FillBody.Inlines.Count > 0 : !before.EndsWith("\n")) FillBody.Inlines.Add(new Run(" "));
                if (_fillBoxes.Any(b => (string)b.Tag == part.Name))
                {
                    var copy = new Run { Tag = part.Name };
                    _fillCopies.Add(copy);
                    FillBody.Inlines.Add(copy);
                }
                else FillBody.Inlines.Add(new InlineUIContainer(MakeBlank(part.Name)) { BaselineAlignment = BaselineAlignment.Center });
                FillBody.Inlines.Add(new Run(" ") { FontSize = 8 });
            }
            FillNote.Visibility = inserts ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>差し込みの所。点線の下線と薄い地で、自分で打った文と見分けられるようにする。</summary>
        private Run InsertRun(Inserts.Piece piece)
        {
            var run = new Run(piece.Text);
            run.SetResourceReference(TextElement.BackgroundProperty, "Surface");
            if (piece.Missing) run.SetResourceReference(TextElement.ForegroundProperty, "Sub");
            var pen = new Pen((Brush)FindResource("Sub"), 1) { DashStyle = DashStyles.Dot };
            run.TextDecorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel) };
            return run;
        }

        private Grid MakeBlank(string name)
        {
            var hint = new TextBlock { Text = name, Style = (Style)FindResource("Example"), FontSize = 16 };
            var box = new TextBox
            {
                Tag = name, Text = Blanks.Default(name, DateTime.Now), Style = (Style)FindResource("Field"), FontSize = 16,
                Padding = new Thickness(8, 3, 8, 3), MaxWidth = 330,
            };
            AutomationProperties.SetName(box, name);
            void Show()
            {
                bool empty = box.Text.Length == 0;
                hint.Visibility = empty ? Visibility.Visible : Visibility.Hidden;     // 幅は名前の分だけ取っておく
                box.SetResourceReference(BackgroundProperty, empty ? "Surface" : "Pick");
            }
            Show();
            box.TextChanged += (s, e) => { Show(); UpdateFill(); };
            box.LostKeyboardFocus += (s, e) => Show();
            box.GotKeyboardFocus += (s, e) => { box.SelectAll(); UpdateFill(); };
            // 日本語を変換している間も、穴の名前が重ならないようにする
            TextCompositionManager.AddPreviewTextInputStartHandler(box, (s, e) => hint.Visibility = Visibility.Hidden);
            _fillBoxes.Add(box);
            var both = new Grid { Margin = new Thickness(0, 6, 0, 0), MinWidth = 64 };     // 上だけ空けて、まわりの文字と高さをそろえる
            both.Children.Add(box);
            both.Children.Add(hint);
            return both;
        }

        /// <summary>写しの所を、入れたものに合わせる。</summary>
        private void UpdateFill()
        {
            if (_fillText == null) return;
            foreach (Run copy in _fillCopies)
            {
                string text = _fillBoxes.First(b => b.Tag.Equals(copy.Tag)).Text;
                copy.Text = text.Length > 0 ? text : (string)copy.Tag;
                copy.SetResourceReference(TextElement.BackgroundProperty, text.Length > 0 ? "Pick" : "Surface");
                copy.SetResourceReference(TextElement.ForegroundProperty, text.Length > 0 ? "Ink" : "Sub");
            }
            FillHint.Text = LaterBlank() != null ? "Enterで次へ" : CopyOnly ? "Enterでコピー" : "Enterで貼り付け";
        }

        private TextBox LaterBlank() => _fillBoxes.SkipWhile(b => !b.IsKeyboardFocused).Skip(1).FirstOrDefault(b => b.Text.Length == 0);

        /// <summary>まだ空の次の欄へ進む。なければ貼り付ける。空のままにしたい欄は、もう一度 Enter で飛ばせる。</summary>
        private void NextBlank()
        {
            TextBox next = LaterBlank();
            if (next != null) FocusField(next);
            else FinishFill();
        }

        private void FinishFill()
        {
            string text = Blanks.Fill(_fillText, name => _fillBoxes.First(b => (string)b.Tag == name).Text);
            text = Inserts.Fill(text, DateTime.Now, CopiedNow(), out int cursorBack);
            if (string.IsNullOrWhiteSpace(text)) return;
            // 登録したものはそのまま残し、仕上がったものを履歴に入れる
            Clip made = _store.AddText(ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text, text, DateTime.UtcNow);
            _filled.Add(made);
            Paste(made, cursorBack: cursorBack);
        }

        private void OnFillOk(object sender, RoutedEventArgs e) => FinishFill();
        private void OnFillCancel(object sender, RoutedEventArgs e) => CancelFill();

        private void CancelFill() => BackToList();

        private void ClearFill()
        {
            _fillText = null;
            _fillBoxes.Clear();
            _fillCopies.Clear();
            FillBody.Inlines.Clear();
        }
    }
}
