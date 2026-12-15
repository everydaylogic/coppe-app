using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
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
        private const int TapMilliseconds = 250;

        private readonly ClipStore _store;
        private readonly Settings _settings;
        private readonly ClipboardWatcher _watcher;
        private readonly Action<string, string> _notify;
        private readonly HoldKeyboard _keys;
        private readonly DispatcherTimer _frontWatch;
        private readonly IntPtr _hwnd;

        private Mode _mode = Mode.Hidden;
        private IntPtr _target;
        private bool _usedKey;
        private int _frontTries;
        private bool _loading;
        private ClipFilter _filter;
        private string _folder;
        private List<ClipRow> _rows = new List<ClipRow>();

        private Clip _editing;
        private bool _editingSnippet;

        public PanelWindow(ClipStore store, Settings settings, ClipboardWatcher watcher, Action<string, string> notify)
        {
            InitializeComponent();
            _store = store;
            _settings = settings;
            _watcher = watcher;
            _notify = notify;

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
            Deactivated += (s, e) => { if (_mode == Mode.Open) HidePanel(); };
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewKeyUp += (s, e) => { if (IsAltKey(e)) e.Handled = true; };
        }

        /// <summary>最初の1回が遅くならないよう、画面の外で一度描いておく。</summary>
        public void Warm()
        {
            Reload(ClipFilter.All);
            UpdateHints();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, -32000, -32000, 440, 470, Native.SWP_NOACTIVATE);
            Show();
            ForegroundWindow.GetCaret(ForegroundWindow.GetTarget());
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
            if (_mode == Mode.Open) { HidePanel(); return; }
            if (_mode == Mode.Edit) { ForegroundWindow.Activate(_hwnd); return; }
            if (_mode == Mode.Hold) return;

            _target = ForegroundWindow.GetTarget();
            _mode = Mode.Hold;
            _usedKey = false;
            _keys.Start(_settings.Modifiers, _settings.Key, tick);
            KeySender.SendNeutralKey();
            ShowList(ForegroundWindow.GetCaret(_target));
        }

        /// <summary>常駐アイコンなどから開く。貼り付け先はないので、選ぶとコピーだけする。</summary>
        public void OpenAtMouse()
        {
            if (_mode == Mode.Edit) { ForegroundWindow.Activate(_hwnd); return; }
            HidePanel();
            _target = IntPtr.Zero;
            _mode = Mode.Hold;
            ShowList(ForegroundWindow.GetCaret(IntPtr.Zero));
            KeepOpen();
        }

        private void ShowList(Native.RECT anchor)
        {
            SetActivatable(false);
            EditView.Visibility = Visibility.Collapsed;
            SearchRow.Visibility = Visibility.Collapsed;
            _loading = true;
            SearchBox.Text = "";
            TabAll.IsChecked = true;
            _loading = false;
            _folder = null;
            Reload(ClipFilter.All);
            UpdateHints();
            Place(anchor);
        }

        private void Place(Native.RECT anchor)
        {
            IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = anchor.Left, Y = anchor.Bottom }, 2);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            Native.GetMonitorInfo(monitor, ref info);
            double scale = Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
            int width = (int)Math.Round(440 * scale), height = (int)Math.Round(470 * scale), gap = (int)(6 * scale);

            int x = Math.Max(info.rcWork.Left, Math.Min(anchor.Left, info.rcWork.Right - width));
            int y = anchor.Bottom + gap;
            if (y + height > info.rcWork.Bottom) y = anchor.Top - gap - height;     // 下に入らなければ上に出す
            if (y < info.rcWork.Top) y = Math.Max(info.rcWork.Top, info.rcWork.Bottom - height);

            // 先に移動しておくと、拡大率の違う画面でも正しい大きさで描かれる
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
            Show();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
        }

        /// <summary>Alt を離しても閉じないようにし、検索できる状態にする。</summary>
        private void KeepOpen()
        {
            _keys.Stop();
            _mode = Mode.Open;
            ActivatePanel();
            SearchRow.Visibility = Visibility.Visible;
            UpdateHints();
            FocusField(SearchBox);
        }

        /// <summary>
        /// Windows が前面への切り替えを断ることがある。少しの間やり直し、
        /// それでもだめなら、操作できないパネルを残さないように閉じる。
        /// </summary>
        private void CheckFront()
        {
            if (_mode != Mode.Open && _mode != Mode.Edit) { _frontWatch.Stop(); return; }
            if (Native.GetForegroundWindow() == _hwnd) { _frontWatch.Stop(); return; }
            if (++_frontTries <= 5) { ForegroundWindow.Activate(_hwnd); return; }
            _frontWatch.Stop();
            if (_mode == Mode.Open) HidePanel();
        }

        private void ActivatePanel()
        {
            SetActivatable(true);
            ForegroundWindow.Activate(_hwnd);
            Activate();
            _frontTries = 0;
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
            Hide();
            _editing = null;
            BodyBox.Text = "";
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

            string query = SearchBox.Text;
            _rows = new List<ClipRow>();
            int number = 0, pins = 0;
            foreach (Clip clip in _store.Find(filter, query, snippets ? _folder : null))
            {
                if (clip.Pinned) pins++;
                _rows.Add(new ClipRow(clip, _store, clip.Pinned ? 0 : ++number));
            }
            Items.ItemsSource = _rows;

            if (_rows.Count == 0)
            {
                EmptyText.Text = query.Trim().Length > 0 ? "見つかりませんでした"
                    : snippets ? "よく使う文や画像を登録しておけます。\n右上の「追加」から登録できます。"
                    : filter == ClipFilter.All ? "まだ何もありません。\nコピーすると、ここに並びます。"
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
            SetHint(SearchButton, hold ? "F" : null, "検索");
            SetHint(PinButton, hold ? "P" : null, clip != null && clip.Pinned ? "ピンを外す" : "ピン");
            SetHint(EditButton, hold ? "E" : null, "編集");
            SetHint(OpenButton, hold ? "R" : null, "開く");
            SearchButton.Visibility = hold ? Visibility.Visible : Visibility.Collapsed;
            PinButton.Visibility = clip != null && !clip.IsSnippet ? Visibility.Visible : Visibility.Collapsed;
            EditButton.Visibility = clip != null && IsText(clip) ? Visibility.Visible : Visibility.Collapsed;
            OpenButton.Visibility = clip != null && clip.Kind == ClipKind.Url ? Visibility.Visible : Visibility.Collapsed;
            PasteHint.Text = clip == null ? ""
                : hold ? "離すと貼り付け"
                : _target == IntPtr.Zero ? "Enterでコピー" : "Enterで貼り付け";
        }

        private static void SetHint(FrameworkElement element, string key, string label)
        {
            TextBlock text = element as TextBlock ?? new TextBlock();
            text.Inlines.Clear();
            if (key != null) text.Inlines.Add(new Run(key + " ") { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new Run(label));
            if (element is Button button) button.Content = text;
        }

        private static bool IsText(Clip clip) => clip.Kind == ClipKind.Text || clip.Kind == ClipKind.Url;

        // ---- Alt を押している間の操作 ----

        private void OnHoldKey(int vk, bool repeat)
        {
            if (_mode != Mode.Hold) return;
            bool up = vk == (int)Key2.Up || (vk == _settings.Key && !repeat && KeySender.IsDown(Native.VK_SHIFT)
                && (_settings.Modifiers & Settings.ModShift) == 0);
            bool down = vk == (int)Key2.Down || (vk == _settings.Key && !repeat);

            if (up || down)
            {
                _usedKey = true;
                Move(up ? -1 : 1);
                return;
            }
            if (repeat || vk == _settings.Key) return;
            _usedKey = true;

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
            Enter = 0x0D, Escape = 0x1B, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E,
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

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!_loading && _store != null) Reload(_filter);
        }

        private void OnItemClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Items.SelectedItem = ((ListBoxItem)sender).DataContext;
            PasteSelected();
        }

        private void OnSearchButton(object sender, RoutedEventArgs e) => KeepOpen();
        private void OnPinButton(object sender, RoutedEventArgs e) => TogglePin(Selected);
        private void OnEditButton(object sender, RoutedEventArgs e) => EditAndPaste(Selected);
        private void OnOpenButton(object sender, RoutedEventArgs e) => OpenUrl(Selected);

        private void OnItemMenu(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Items.SelectedItem = ((ListBoxItem)sender).DataContext;
            if (_mode == Mode.Hold) KeepOpen();
            UpdateHints();
            Clip clip = Selected;
            if (clip == null) return;

            var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 14, Placement = PlacementMode.MousePoint };
            void Add(string label, Action action)
            {
                var item = new MenuItem { Header = label };
                item.Click += (s, a) => action();
                menu.Items.Add(item);
            }

            Add(_target == IntPtr.Zero ? "コピー" : "貼り付け", PasteSelected);
            if (IsText(clip)) Add("編集して貼り付け", () => EditAndPaste(clip));
            if (clip.Kind == ClipKind.Url) Add("ブラウザで開く", () => OpenUrl(clip));
            menu.Items.Add(new Separator());
            if (clip.IsSnippet) Add("定型文を直す", () => EditSnippet(clip, "定型文を直す"));
            else
            {
                Add(clip.Pinned ? "ピンを外す" : "ピン留め", () => TogglePin(clip));
                if (clip.Kind != ClipKind.Files) Add("定型文に追加", () => EditSnippet(_store.ToSnippet(clip), "定型文に追加"));
            }
            Add("削除", () => Delete(clip));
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
            bool alreadyThere = _watcher.IsCurrent(clip);
            HidePanel();
            try
            {
                // 今クリップボードにあるものなら置き直さない。書式も元のまま貼り付けられる。
                if (!alreadyThere && !ClipboardWriter.Set(clip, _store))
                {
                    _notify("貼り付けできませんでした", "元のファイルが見つかりません。移動か削除された可能性があります。");
                    return;
                }
                if (!await KeySender.PasteIntoAsync(target))
                    _notify("コピーしました", "貼り付けたい場所で Ctrl+V を押してください。");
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
            if (clip == null || !IsText(clip)) return;
            StartEdit(clip, false, "編集して貼り付け", _target == IntPtr.Zero ? "コピー" : "貼り付け");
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
            _mode = Mode.Edit;
            _editing = clip;
            _editingSnippet = snippet;
            bool image = clip.Kind == ClipKind.Image;

            EditTitle.Text = title;
            EditOk.Content = ok;
            SnippetFields.Visibility = snippet ? Visibility.Visible : Visibility.Collapsed;
            TitleBox.Text = clip.Title;
            FolderBox.ItemsSource = _store.Folders.ToList();
            FolderBox.Text = clip.Folder;
            BodyBox.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            BodyImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            BodyImage.Source = image ? new ClipRow(clip, _store, 0).Thumb : null;
            BodyBox.Text = clip.Text;
            EditView.Visibility = Visibility.Visible;

            ActivatePanel();
            FocusField(image ? TitleBox : BodyBox);
            BodyBox.CaretIndex = BodyBox.Text.Length;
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
            _store.SaveSnippet(_editing);
            BackToSnippets(_editing);
        }

        private void CancelEdit()
        {
            if (_editingSnippet) BackToSnippets(null);
            else CloseAndReturn();
        }

        private void BackToSnippets(Clip keep)
        {
            _editing = null;
            EditView.Visibility = Visibility.Collapsed;
            _mode = Mode.Open;
            if (_folder != null && keep != null && keep.Folder != _folder) _folder = null;
            _loading = true;
            SearchBox.Text = "";
            TabSnippets.IsChecked = true;
            _loading = false;
            Reload(ClipFilter.Snippets, keep);
            SearchRow.Visibility = Visibility.Visible;
            FocusField(SearchBox);
        }
    }
}
