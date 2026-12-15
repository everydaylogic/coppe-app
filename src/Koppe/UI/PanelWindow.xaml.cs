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
using System.Windows.Threading;
using Koppe.Core;
using Koppe.Windows;

namespace Koppe.UI
{
    /// <summary>履歴と定型文のパネル。</summary>
    internal partial class PanelWindow : Window
    {
        private enum Mode
        {
            Hidden,
            Hold,       // Alt を押している間。元のアプリが前面のまま
            Open,       // パネルが前面。検索やマウスで選ぶ
            Edit,
        }

        /// <summary>これより短く押して離したら、貼り付けずにパネルを開いたままにする。</summary>
        private const int TapMilliseconds = 400;

        /// <summary>これより長い文字は、編集画面が重くなるので編集させない。</summary>
        private const int MaxEditLength = 100000;

        private const int PanelWidth = 440, PanelHeight = 470, PanelMinHeight = 320;

        private readonly ClipStore _store;
        private readonly Settings _settings;
        private readonly ClipboardWatcher _watcher;
        private readonly Action<string, string> _notify;
        private readonly Action _openSettings;
        private readonly HoldKeyboard _keys;
        private readonly DispatcherTimer _frontWatch, _searchTimer, _uncloak;
        private int _framesDrawn;
        private readonly IntPtr _hwnd;

        private Mode _mode = Mode.Hidden;
        private IntPtr _target;
        private bool _targetRefusesInput, _targetIsDesktop;
        private bool? _targetImeOn;
        private bool _composing, _searchWaiting;
        private bool _usedKey;
        private int _frontTries;
        private int _openedTick, _lostFocusTick, _viewTick;
        private bool _dialogOpen, _wasFront;
        private ContextMenu _menu;
        private object _pressedRow;
        private Point? _mouseAtOpen;
        private bool _loading;
        private ClipFilter _filter;
        private string _folder;
        private List<ClipRow> _rows = new List<ClipRow>();

        private Clip _editing;
        private bool _editingSnippet;
        private bool _editFromList;

        public PanelWindow(ClipStore store, Settings settings, ClipboardWatcher watcher,
            Action<string, string> notify, Action openSettings)
        {
            InitializeComponent();
            _store = store;
            _settings = settings;
            _watcher = watcher;
            _notify = notify;
            _openSettings = openSettings;
            _watcher.Added += OnAdded;

            _keys = new HoldKeyboard(Dispatcher);
            _keys.KeyDown += OnHoldKey;
            _keys.Released += OnHoldReleased;
            _keys.Cancelled += HidePanel;

            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
            int round = 2;  // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
            int border = 0xC7BAAE;  // 枠の色 #AEBAC7（並びは BGR）
            Native.DwmSetWindowAttribute(_hwnd, 34, ref border, sizeof(int));
            SetActivatable(false);

            _frontWatch = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            _frontWatch.Tick += (s, e) => CheckFront();
            _searchTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _searchTimer.Tick += (s, e) => SearchNow();
            // 描いた知らせが来なくても、見えないままにはしない
            _uncloak = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            _uncloak.Tick += (s, e) => Uncloak();
            Deactivated += (s, e) =>
            {
                if (_mode != Mode.Open || _dialogOpen) return;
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
            PreviewKeyUp += (s, e) => { if (IsAltKey(e)) e.Handled = true; };
        }

        /// <summary>最初の1回が遅くならないよう、画面の外で一度描いておく。</summary>
        public void Warm()
        {
            Reload(ClipFilter.All);
            UpdateHints();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, -32000, -32000, PanelWidth, PanelHeight, Native.SWP_NOACTIVATE);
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
            ForegroundWindow.GetCaret(ForegroundWindow.GetTarget(), out _);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_mode != Mode.Hidden) return;
                _keys.Start(_settings.Modifiers, _settings.Key, Environment.TickCount);
                HidePanel();
            }));
        }

        // ---- 開く、閉じる ----

        /// <summary>呼び出しキーが押されたとき。</summary>
        public void OnHotkey()
        {
            int tick = Environment.TickCount;
            if (_dialogOpen) return;
            if (_mode == Mode.Open) { CloseAndReturn(); return; }
            if (_mode == Mode.Edit) { ForegroundWindow.Activate(_hwnd); return; }
            if (_mode == Mode.Hold) return;

            _target = ForegroundWindow.GetTarget();
            _targetRefusesInput = ForegroundWindow.RefusesInput(_target);
            _targetIsDesktop = ForegroundWindow.IsDesktop(_target);
            _targetImeOn = ImeState.IsOn(_target);
            _mode = Mode.Hold;
            _usedKey = false;
            _keys.Start(_settings.Modifiers, _settings.Key, tick);
            KeySender.SendNeutralKey();
            _watcher.Flush();
            ShowList(ForegroundWindow.GetCaret(_target, out Anchor kind), kind);
            // 管理者として動くアプリの上では、押している間のキーを受け取れない。前面に出して選べるようにする。
            if (_targetRefusesInput) KeepOpen();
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
            if (_mode == Mode.Edit) { ForegroundWindow.Activate(_hwnd); return; }
            HidePanel();
            _target = IntPtr.Zero;
            _targetRefusesInput = _targetIsDesktop = false;
            _targetImeOn = null;
            _mode = Mode.Hold;
            _watcher.Flush();
            ShowList(ForegroundWindow.GetCaret(IntPtr.Zero, out Anchor kind), kind);
            KeepOpen();
        }

        private void ShowList(Native.RECT anchor, Anchor kind)
        {
            SetActivatable(false);
            EditView.Visibility = Visibility.Collapsed;
            _loading = true;
            SearchBox.Text = "";
            TabAll.IsChecked = true;
            _composing = _searchWaiting = false;
            _loading = false;
            _folder = null;
            _openedTick = _viewTick = Environment.TickCount;
            _mouseAtOpen = null;
            Items.Tag = null;
            Reload(ClipFilter.All);
            UpdateHints();
            Place(anchor, kind);
        }

        private void Place(Native.RECT anchor, Anchor kind)
        {
            IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = anchor.Left, Y = anchor.Bottom }, 2);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            Native.GetMonitorInfo(monitor, ref info);
            double scale = Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
            int width = (int)Math.Round(PanelWidth * scale), height = (int)Math.Round(PanelHeight * scale), gap = (int)(6 * scale);
            int below = info.rcWork.Bottom - (anchor.Bottom + gap), above = anchor.Top - gap - info.rcWork.Top;

            int x = Math.Max(info.rcWork.Left, Math.Min(anchor.Left, info.rcWork.Right - width));
            int y;
            if (kind == Anchor.Center)
            {
                height = Math.Min(height, info.rcWork.Bottom - info.rcWork.Top);
                x = Math.Max(info.rcWork.Left, Math.Min(anchor.Left - width / 2, info.rcWork.Right - width));
                y = Math.Max(info.rcWork.Top, Math.Min(anchor.Top - height / 2, info.rcWork.Bottom - height));
            }
            else if (below >= height) y = anchor.Bottom + gap;
            else if (above >= height) y = anchor.Top - gap - height;
            else if (kind == Anchor.Caret && Math.Max(below, above) >= PanelMinHeight * scale)
            {
                // どちらにも入りきらなければ、書いている文字を隠さないよう、広いほうに合わせて縮める
                height = Math.Max(below, above);
                y = below >= above ? anchor.Bottom + gap : info.rcWork.Top;
            }
            else
            {
                height = Math.Min(height, info.rcWork.Bottom - info.rcWork.Top);
                y = info.rcWork.Bottom - height;
            }

            // 先に移動しておくと、拡大率の違う画面でも正しい大きさで描かれる
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
            Cloak(true);
            Show();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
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
            FocusField(SearchBox);
            FollowIme();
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
            if ((_mode != Mode.Open && _mode != Mode.Edit) || _dialogOpen) { _frontWatch.Stop(); return; }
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

        private void FocusField(Control field)
        {
            UpdateLayout();
            field.Focus();
            Keyboard.Focus(field);
        }

        private void HidePanel()
        {
            _keys.Stop();
            _mode = Mode.Hidden;
            if (_menu != null) _menu.IsOpen = false;
            Hide();
            if (_editing != null && _editingSnippet) _store.DiscardSnippet(_editing);
            _editing = null;
            SetText(BodyBox, "");
            BodyImage.Source = null;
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
            _filter = filter;
            bool snippets = filter == ClipFilter.Snippets;
            if (snippets) BuildFolderChips();
            FolderRow.Visibility = snippets ? Visibility.Visible : Visibility.Collapsed;

            _searchWaiting = false;
            string query = SearchBox.Text;
            // 「みかn」のような打ちかけのローマ字は、まだ探す言葉に入れない
            if (_composing) query = query.TrimEnd(HalfTyped);
            string[] terms = ClipText.Terms(query);
            _rows = new List<ClipRow>();
            int number = 0, pins = 0;
            foreach (Clip clip in _store.Find(filter, query, snippets ? _folder : null))
            {
                if (clip.Pinned) pins++;
                _rows.Add(new ClipRow(clip, _store, clip.Pinned ? 0 : ++number, terms));
            }
            Items.ItemsSource = _rows;

            if (_rows.Count == 0)
            {
                EmptyText.Text = query.Trim().Length > 0 ? "見つかりませんでした"
                    : snippets ? "よく使う文や画像を登録しておけます。\n右上の「追加」から登録できます。"
                    : filter == ClipFilter.All ? "まだ何もありません。\nコピーすると、ここに並びます。\n\n" + _settings.HoldText + " で、いつでも開けます。"
                    : "まだありません";
                EmptyText.Visibility = Visibility.Visible;
                UpdateHints();
                return;
            }
            EmptyText.Visibility = Visibility.Collapsed;

            int index = keep == null ? -1 : _rows.FindIndex(r => r.Clip == keep);
            // 最初は、ピン留めの次にある一番新しいコピーを選ぶ
            if (index < 0) index = query.Length == 0 && pins < _rows.Count ? pins : 0;
            Items.UpdateLayout();
            if (keep == null) ScrollTo(Math.Max(0, index - 2));     // ピン留めは2件だけ見せ、残りは上に隠す
            Select(index);
        }

        private static readonly char[] HalfTyped = Enumerable.Range(0, 26)
            .SelectMany(i => new[] { (char)('a' + i), (char)('ａ' + i), (char)('A' + i), (char)('Ａ' + i) }).ToArray();

        private void ScrollTo(int row)
        {
            if (VisualTreeHelper.GetChildrenCount(Items) > 0 && Items.Template.FindName("Bd", Items) is Border b && b.Child is ScrollViewer sv)
                sv.ScrollToVerticalOffset(row);
        }

        private void Select(int index)
        {
            if (_rows.Count == 0) return;
            index = Math.Max(0, Math.Min(_rows.Count - 1, index));
            Items.SelectedIndex = index;
            Items.ScrollIntoView(_rows[index]);
            UpdateHints();
        }

        /// <summary>開いている間に新しいコピーが入った。</summary>
        private void OnAdded()
        {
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
                FolderChips.Children.Add(new TextBlock
                {
                    Text = "よく使う文", FontSize = 12, Margin = new Thickness(2, 6, 0, 8),
                    Foreground = (Brush)FindResource("Sub"),
                });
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
            bool hold = _mode == Mode.Hold;
            Clip clip = Selected;
            NextHint.Visibility = hold ? Visibility.Visible : Visibility.Collapsed;
            SetHint(NextHint, _settings.Key.ToString(), "次へ");
            // 検索欄は押している間も出しておく。離したときに現れると、一覧が下にずれて見える
            SetHint(SearchHint, hold ? "F" : null, "検索");
            SetHint(PinButton, hold ? "P" : null, clip != null && clip.Pinned ? "ピンを外す" : "ピン");
            SetHint(EditButton, hold ? "E" : null, "編集");
            SetHint(OpenButton, hold ? "R" : null, "開く");
            PinButton.Visibility = clip != null && !clip.IsSnippet ? Visibility.Visible : Visibility.Collapsed;
            EditButton.Visibility = clip != null && CanEdit(clip) ? Visibility.Visible : Visibility.Collapsed;
            SetHint(MenuButton, null, "その他");
            MenuButton.Visibility = !hold && clip != null ? Visibility.Visible : Visibility.Collapsed;
            OpenButton.Visibility = clip != null && clip.Kind == ClipKind.Url ? Visibility.Visible : Visibility.Collapsed;
            PasteHint.Text = clip == null ? ""
                : hold ? (CopyOnly ? "離すとコピー" : "離すと貼り付け")
                : CopyOnly ? "Enterでコピー" : "Enterで貼り付け";
        }

        private static void SetHint(FrameworkElement element, string key, string label)
        {
            TextBlock text = element as TextBlock ?? new TextBlock();
            text.Inlines.Clear();
            if (key != null) text.Inlines.Add(new Run(key + " ") { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new Run(label));
            if (!(element is Button button)) return;
            button.Content = text;
            AutomationProperties.SetName(button, label);
        }

        private static bool IsText(Clip clip) => clip.Kind == ClipKind.Text || clip.Kind == ClipKind.Url;
        private static bool CanEdit(Clip clip) => IsText(clip) && clip.Text.Length <= MaxEditLength;

        /// <summary>キーを送れる相手がいないので、クリップボードに入れるだけにする。</summary>
        private bool CopyOnly => _target == IntPtr.Zero || _targetRefusesInput
            || (_targetIsDesktop && Selected?.Kind != ClipKind.Files);

        // ---- Alt を押している間の操作 ----

        private void OnHoldKey(int vk, bool repeat)
        {
            if (_mode != Mode.Hold) return;
            bool back = vk == _settings.Key && !repeat && KeySender.IsDown(Native.VK_SHIFT) && (_settings.Modifiers & Settings.ModShift) == 0;
            if (back) KeySender.SendNeutralKey();   // Alt+Shift は入力言語の切り替えにもなるので、それを防ぐ
            bool up = vk == (int)Key2.Up || back;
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
            if (vk >= 0x61 && vk <= 0x69) vk = vk - 0x61 + '1';     // テンキーの 1〜9

            switch ((Key2)vk)
            {
                case Key2.Escape: HidePanel(); break;
                case Key2.Enter: PasteSelected(); break;
                case Key2.F: KeepOpen(); break;
                case Key2.T: case Key2.Right: CycleTab(1); break;
                case Key2.Left: CycleTab(-1); break;
                case Key2.P: TogglePin(Selected); break;
                case Key2.E: EditAndPaste(Selected); break;
                case Key2.R: OpenUrl(Selected); break;
                case Key2.Delete: DeleteQuick(Selected); break;
                default:
                    if (vk >= '1' && vk <= '9')
                    {
                        int index = _rows.FindIndex(r => r.Number == ((char)vk).ToString());
                        if (index >= 0) Select(index);
                    }
                    break;
            }
        }

        // 仮想キーコード
        private enum Key2
        {
            Enter = 0x0D, Escape = 0x1B, PageUp = 0x21, PageDown = 0x22, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E,
            E = 'E', F = 'F', P = 'P', R = 'R', T = 'T',
        }

        private void OnHoldReleased(int held)
        {
            if (_mode != Mode.Hold) return;
            if (held < TapMilliseconds && !_usedKey) KeepOpen();
            else if (Selected != null) PasteSelected();
            else HidePanel();
        }

        private void CycleTab(int step)
        {
            RadioButton[] tabs = { TabAll, TabImage, TabUrl, TabFiles, TabSnippets };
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
            if (IsAltKey(e)) { e.Handled = true; return; }
            if (e.Key == Key.ImeProcessed) return;      // 日本語の変換中
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (_mode == Mode.Edit)
            {
                if (e.Key == Key.Escape) CancelEdit();
                else if (e.Key == Key.Enter && ctrl) FinishEdit();
                else return;
                e.Handled = true;
                return;
            }

            if (_mode != Mode.Open) return;
            SearchNow();
            switch (e.Key)
            {
                case Key.Down: Move(1); break;
                case Key.Up: Move(-1); break;
                case Key.PageDown: Move(6); break;
                case Key.PageUp: Move(-6); break;
                case Key.Enter: PasteSelected(); break;
                case Key.Tab: CycleTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1); break;
                case Key.Escape:
                    if (SearchBox.Text.Length > 0) SearchBox.Text = "";
                    else CloseAndReturn();
                    break;
                case Key.P when ctrl: TogglePin(Selected); break;
                case Key.E when ctrl: EditAndPaste(Selected); break;
                case Key.R when ctrl: OpenUrl(Selected); break;
                case Key.Delete when ctrl: DeleteQuick(Selected); break;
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
            _folder = null;
            Reload((ClipFilter)Enum.Parse(typeof(ClipFilter), (string)((RadioButton)sender).Tag));
        }

        private void UpdateSearchHint()
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSearchHint();
            if (!_loading && _store != null) SearchLater();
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
            if (Items.Tag != null) return;
            Point now = e.GetPosition(this);
            if (_mouseAtOpen == null) _mouseAtOpen = now;
            else if ((now - _mouseAtOpen.Value).Length > 3) Items.Tag = "moved";
        }

        private void OnItemPress(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            // ボタンをダブルクリックしたとき、2回目が切り替わった後の一覧に当たって貼り付くのを防ぐ
            _pressedRow = unchecked(Environment.TickCount - _viewTick) < 300 ? null : ((ListBoxItem)sender).DataContext;
        }

        private void OnItemClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            object row = ((ListBoxItem)sender).DataContext;
            bool pressed = row == _pressedRow;
            _pressedRow = null;
            if (!pressed) return;
            Items.SelectedItem = row;
            PasteSelected();
        }

        /// <summary>何もない所をつかんで動かす。</summary>
        private void OnDragBar(object sender, MouseButtonEventArgs e)
        {
            if ((_mode == Mode.Open || _mode == Mode.Edit) && e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void OnSettingsButton(object sender, RoutedEventArgs e)
        {
            HidePanel();
            _openSettings();
        }

        private void OnSearchPress(object sender, MouseButtonEventArgs e)
        {
            if (_mode != Mode.Hold) return;
            KeepOpen();
            e.Handled = true;
        }
        private void OnPinButton(object sender, RoutedEventArgs e) => TogglePin(Selected);
        private void OnEditButton(object sender, RoutedEventArgs e) => EditAndPaste(Selected);
        private void OnOpenButton(object sender, RoutedEventArgs e) => OpenUrl(Selected);

        private void OnItemMenu(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Items.SelectedItem = ((ListBoxItem)sender).DataContext;
            if (_mode == Mode.Hold) KeepOpen();
            UpdateHints();
            ShowMenu(null);
        }

        private void OnMenuButton(object sender, RoutedEventArgs e) => ShowMenu(MenuButton);

        private void ShowMenu(UIElement near)
        {
            Clip clip = Selected;
            if (clip == null) return;

            var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 14 };
            menu.Placement = near == null ? PlacementMode.MousePoint : PlacementMode.Top;
            menu.PlacementTarget = near;
            void Add(string label, Action action)
            {
                var item = new MenuItem { Header = label };
                item.Click += (s, a) => action();
                menu.Items.Add(item);
            }

            Add(CopyOnly ? "コピー" : "貼り付け", PasteSelected);
            if (CanEdit(clip)) Add(CopyOnly ? "編集してコピー" : "編集して貼り付け", () => EditAndPaste(clip));
            if (clip.Kind == ClipKind.Url) Add("ブラウザで開く", () => OpenUrl(clip));
            menu.Items.Add(new Separator());
            if (clip.IsSnippet)
            {
                if (clip.Text.Length <= MaxEditLength) Add("登録内容を変える", () => EditSnippet(clip, "定型文の登録内容"));
            }
            else
            {
                Add(clip.Pinned ? "ピンを外す" : "ピン留め", () => TogglePin(clip));
                if (clip.Kind == ClipKind.Image || CanEdit(clip)) Add("定型文に追加", () => EditSnippet(_store.ToSnippet(clip), "定型文に追加"));
            }
            Add("削除", () => DeleteAsked(clip));
            _menu = menu;
            menu.Closed += (s, a) => { if (_menu == menu) _menu = null; };
            menu.IsOpen = true;
        }

        // ---- できること ----

        private void PasteSelected()
        {
            Clip clip = Selected;
            if (clip != null) Paste(clip);
        }

        private async void Paste(Clip clip)
        {
            IntPtr target = _target;
            bool refuses = _targetRefusesInput;
            if (_targetIsDesktop && clip.Kind != ClipKind.Files) target = IntPtr.Zero;
            bool alreadyThere = _watcher.IsCurrent(clip);
            HidePanel();
            try
            {
                // 他のアプリが使っていれば、固まらずに少し待つ
                for (int i = 0; i < 60 && !ClipboardWatcher.IsFree(); i++) await Task.Delay(25);

                // 今クリップボードにあるものなら置き直さない。書式も元のまま貼り付けられる。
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
                if (clip.Kind == ClipKind.Image) ImageTools.ReleaseMemoryLater();
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("貼り付けできませんでした", "もう一度お試しください。");
            }
        }

        private void TogglePin(Clip clip)
        {
            if (clip == null || clip.IsSnippet) return;
            _store.SetPinned(clip, !clip.Pinned);
            Reload(_filter, clip);
        }

        /// <summary>キーでの削除。ピン留めと定型文は、押し間違いで消えないよう右クリックからだけ消せる。</summary>
        private void DeleteQuick(Clip clip)
        {
            if (clip != null && !clip.Pinned && !clip.IsSnippet) Delete(clip);
        }

        /// <summary>メニューからの削除。残すつもりで入れたもの（ピン留めと定型文）は、念のため確かめる。</summary>
        private void DeleteAsked(Clip clip)
        {
            if (clip.Pinned || clip.IsSnippet)
            {
                _dialogOpen = true;
                MessageBoxResult answer;
                try
                {
                    answer = MessageBox.Show(this, (clip.IsSnippet ? "この定型文" : "ピン留めしたこの1件") + "を削除しますか？\n元には戻せません。",
                        "削除", MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel);
                }
                finally { _dialogOpen = false; }
                ActivatePanel();
                FocusField(SearchBox);
                if (answer != MessageBoxResult.OK) return;
            }
            Delete(clip);
        }

        private void Delete(Clip clip)
        {
            int index = Items.SelectedIndex;
            _store.Delete(clip);
            Reload(_filter, index + 1 < _rows.Count ? _rows[index + 1].Clip : index > 0 ? _rows[index - 1].Clip : null);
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

        private void EditAndPaste(Clip clip)
        {
            if (clip == null || !CanEdit(clip)) return;
            StartEdit(clip, false, CopyOnly ? "編集してコピー" : "編集して貼り付け", CopyOnly ? "コピー" : "貼り付け");
        }

        private void OnAddSnippet(object sender, RoutedEventArgs e)
        {
            EditSnippet(new Clip { Folder = _folder ?? "", IsSnippet = true }, "定型文に追加");
        }

        private void EditSnippet(Clip clip, string title)
        {
            StartEdit(clip, true, title, "保存");
        }

        private void StartEdit(Clip clip, bool snippet, string title, string ok)
        {
            _keys.Stop();
            _editFromList = snippet || _mode == Mode.Open;
            _mode = Mode.Edit;
            _viewTick = Environment.TickCount;
            _editing = clip;
            _editingSnippet = snippet;
            bool image = clip.Kind == ClipKind.Image;

            EditTitle.Text = title;
            EditOk.Content = ok;
            SnippetFields.Visibility = snippet ? Visibility.Visible : Visibility.Collapsed;
            SetText(TitleBox, clip.Title);
            FolderBox.ItemsSource = _store.Folders.ToList();
            FolderBox.Text = clip.Folder;
            BodyBox.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            BodyImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            BodyImage.Source = image ? new ClipRow(clip, _store, 0).Thumb : null;
            SetText(BodyBox, clip.Text);
            EditView.Visibility = Visibility.Visible;

            ActivatePanel();
            FocusField(image ? TitleBox : BodyBox);
            FollowIme();
            BodyBox.CaretIndex = BodyBox.Text.Length;
        }

        /// <summary>前に編集した内容が Ctrl+Z で出てこないよう、取り消しの記録も消して入れ替える。</summary>
        private static void SetText(TextBox box, string text)
        {
            box.IsUndoEnabled = false;
            box.Text = text;
            box.IsUndoEnabled = true;
        }

        private void OnEditOk(object sender, RoutedEventArgs e) => FinishEdit();
        private void OnEditCancel(object sender, RoutedEventArgs e) => CancelEdit();

        private void FinishEdit()
        {
            string text = BodyBox.Text;
            bool image = _editing.Kind == ClipKind.Image;
            if (!image && string.IsNullOrWhiteSpace(text)) { FocusField(BodyBox); return; }

            if (!_editingSnippet)
            {
                // 元の履歴は残し、直したものを新しい1件として入れる
                Clip edited = text == _editing.Text ? _editing
                    : _store.AddText(ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text, text, DateTime.UtcNow);
                _editing = null;
                Paste(edited);
                return;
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
            BackToList();
            if (_folder != null && saved.Folder != _folder) _folder = null;
            _loading = true;
            SearchBox.Text = "";
            TabSnippets.IsChecked = true;
            _loading = false;
            Reload(ClipFilter.Snippets, saved);
        }

        private void CancelEdit()
        {
            if (_editFromList) BackToList();
            else CloseAndReturn();
        }

        /// <summary>編集をやめて、元の一覧（検索の途中ならその続き）に戻る。</summary>
        private void BackToList()
        {
            if (_editingSnippet) _store.DiscardSnippet(_editing);
            _editing = null;
            EditView.Visibility = Visibility.Collapsed;
            _mode = Mode.Open;
            _viewTick = Environment.TickCount;
            UpdateHints();
            FocusField(SearchBox);
        }
    }
}
