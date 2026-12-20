using System.Windows.Interop;
using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    internal partial class SettingsWindow : Window
    {
        private const string RunningHint = "今開いているアプリから追加";

        private static readonly KeyValuePair<int, string>[] Modifiers =
        {
            new KeyValuePair<int, string>(Settings.ModAlt, "Alt"),
            new KeyValuePair<int, string>(Settings.ModCtrl | Settings.ModAlt, "Ctrl + Alt"),
            new KeyValuePair<int, string>(Settings.ModCtrl | Settings.ModShift, "Ctrl + Shift"),
            new KeyValuePair<int, string>(Settings.ModAlt | Settings.ModShift, "Alt + Shift"),
        };

        private static readonly KeyValuePair<int, string>[] Days =
        {
            new KeyValuePair<int, string>(1, "1日"),
            new KeyValuePair<int, string>(7, "7日"),
            new KeyValuePair<int, string>(30, "30日"),
            new KeyValuePair<int, string>(90, "90日"),
            new KeyValuePair<int, string>(365, "1年"),
            new KeyValuePair<int, string>(0, "ずっと"),
        };

        private static readonly KeyValuePair<int, string>[] Positions =
        {
            new KeyValuePair<int, string>((int)PanelPosition.Auto, "自動（文字カーソルの近く）"),
            new KeyValuePair<int, string>((int)PanelPosition.Mouse, "マウスの近く"),
            new KeyValuePair<int, string>((int)PanelPosition.Center, "画面の中央"),
        };

        private static readonly KeyValuePair<int, string>[] Themes =
        {
            new KeyValuePair<int, string>((int)ThemeChoice.System, "Windows に合わせる"),
            new KeyValuePair<int, string>((int)ThemeChoice.Light, "明るい"),
            new KeyValuePair<int, string>((int)ThemeChoice.Dark, "暗い"),
        };

        private static readonly KeyValuePair<int, string>[] Looks =
        {
            new KeyValuePair<int, string>(1, "1 行だけ・色付き"),
            new KeyValuePair<int, string>(2, "2 行だけ・色なし"),
            new KeyValuePair<int, string>(3, "3 タブも行も色付き"),
            new KeyValuePair<int, string>(4, "4 タブ色なし・行色付き"),
            new KeyValuePair<int, string>(5, "5 タブも行も色なし"),
        };

        private static readonly KeyValuePair<int, string>[] Sizes =
        {
            new KeyValuePair<int, string>(0, "標準"),
            new KeyValuePair<int, string>(1, "大きい"),
        };

        private readonly Settings _settings;
        private readonly Func<int, char, bool> _changeHotkey;
        private readonly Action _saved;
        private readonly ClipStore _store;
        private Action _back;
        private readonly AskOverlay _ask = new AskOverlay();

        /// <param name="changeHotkey">キーを切り替える。使えなければ元に戻して false を返す。</param>
        public SettingsWindow(Settings settings, Func<int, char, bool> changeHotkey, Action saved, ClipStore store)
        {
            InitializeComponent();
            Theme.Follow(this);
            Root.Children.Add(_ask);
            MaxHeight = SystemParameters.WorkArea.Height;      // 低い画面でも「保存」を押せるように
            _settings = settings;
            _changeHotkey = changeHotkey;
            _saved = saved;
            _store = store;
            SetBack(null);

            Fill(ModifierBox, Modifiers, settings.Modifiers, "");
            KeyBox.ItemsSource = Enumerable.Range('A', 26).Select(c => (char)c).ToList();
            KeyBox.SelectedItem = settings.Key;
            Fill(PositionBox, Positions, (int)settings.Position, "");
            Fill(ThemeBox, Themes, (int)settings.Theme, "");
            Fill(SizeBox, Sizes, settings.BigText ? 1 : 0, "");
            Fill(LookBox, Looks, settings.IconLook, "");
            EasyBox.IsChecked = settings.Easy;
            ShowSize();
            Fill(DaysBox, Days, settings.RetentionDays, "日");
            AppsBox.Text = string.Join(Environment.NewLine, settings.ExcludedApps);
            RunningBox.ItemsSource = new[] { RunningHint };
            RunningBox.SelectedIndex = 0;
            StartupBox.IsChecked = AutoStart.IsEnabled;
            ShowFine();
            VersionText.Text = "v" + GetType().Assembly.GetName().Version.ToString(3);
        }

        /// <summary>前の画面に戻る方法。常駐アイコンから開いたときは、戻る先がないので null。</summary>
        public void SetBack(Action back)
        {
            _back = back;
            LeaveButton.Content = back == null ? "閉じる" : "戻る";
        }

        /// <summary>見せる前に、左上をこの場所に合わせる。はみ出す分は、見せた後に画面の中へ戻す。</summary>
        public void PlaceAt(Native.RECT near)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowPos(hwnd, IntPtr.Zero, near.Left, near.Top, 0, 0, NoSizeNoZNoActivate);
            Loaded += (s, e) => KeepOnScreen(hwnd);
        }

        private const uint NoSizeNoZNoActivate = 0x0001 | 0x0004 | 0x0010;

        private static void KeepOnScreen(IntPtr hwnd)
        {
            Native.GetWindowRect(hwnd, out Native.RECT r);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, 2), ref info)) return;
            Native.RECT work = info.rcWork;
            int x = Math.Max(work.Left, Math.Min(r.Left, work.Right - (r.Right - r.Left)));
            int y = Math.Max(work.Top, Math.Min(r.Top, work.Bottom - (r.Bottom - r.Top)));
            if (x != r.Left || y != r.Top) Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, NoSizeNoZNoActivate);
        }

        /// <summary>前の画面を先に出す。こちらを先に閉じると、別のアプリが前に出てしまう。</summary>
        private void Leave()
        {
            _back?.Invoke();
            Close();
        }

        private static void Fill(ComboBox box, KeyValuePair<int, string>[] choices, int current, string unit)
        {
            List<KeyValuePair<int, string>> list = choices.ToList();
            if (list.All(c => c.Key != current)) list.Insert(0, new KeyValuePair<int, string>(current, current + unit));
            box.DisplayMemberPath = "Value";
            box.SelectedValuePath = "Key";
            box.ItemsSource = list;
            box.SelectedValue = current;
        }

        private void OnThemePicked(object sender, SelectionChangedEventArgs e)
        {
            ThemeNote.Visibility = ThemeBox.SelectedValue is int theme && theme == (int)ThemeChoice.System ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnEasyChanged(object sender, RoutedEventArgs e) => ShowSize();

        /// <summary>かんたんモードには、かんたんモードの画面に別の大きさの設定がある。</summary>
        private void ShowSize()
        {
            bool easy = EasyBox.IsChecked == true;
            SizeBox.IsEnabled = !easy;
            SizeNote.Text = easy ? "かんたんモードでは、かんたんモードの「設定」で変えます" : "パネルの文字の大きさです";
        }

        private void OnRunningOpened(object sender, EventArgs e)
        {
            int self = Process.GetCurrentProcess().Id;
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    try { if (p.Id != self && p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0) names.Add(p.ProcessName); }
                    catch (InvalidOperationException) { }   // 調べている間に終了した
                }
            }
            RunningBox.ItemsSource = new[] { RunningHint }.Concat(names).ToList();
        }

        private void OnRunningPicked(object sender, SelectionChangedEventArgs e)
        {
            if (!(RunningBox.SelectedItem is string name) || name == RunningHint) return;
            List<string> apps = Settings.ParseApps(Lines(AppsBox.Text).Concat(new[] { name }));
            AppsBox.Text = string.Join(Environment.NewLine, apps);
            AppsBox.ScrollToEnd();
            Dispatcher.BeginInvoke(new Action(() => RunningBox.SelectedItem = RunningHint));
        }

        private static string[] Lines(string text)
        {
            return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            int modifiers = (int)ModifierBox.SelectedValue;
            char key = (char)KeyBox.SelectedItem;
            if (!_changeHotkey(modifiers, key))
            {
                ErrorText.Text = "そのキーは、他のアプリが使っています。別の組み合わせを選んでください。";
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            _settings.Position = (PanelPosition)PositionBox.SelectedValue;
            _settings.Easy = EasyBox.IsChecked == true;
            _settings.Theme = (ThemeChoice)ThemeBox.SelectedValue;
            _settings.BigText = (int)SizeBox.SelectedValue == 1;
            _settings.IconLook = (int)LookBox.SelectedValue;
            _settings.RetentionDays = (int)DaysBox.SelectedValue;
            _settings.ExcludedApps = Settings.ParseApps(Lines(AppsBox.Text));
            AutoStart.Set(StartupBox.IsChecked == true);
            _saved();
            Leave();
        }

        /// <summary>確かめの枠が出ている間の Esc は、枠だけを閉じる。</summary>
        private void OnKey(object sender, KeyEventArgs e)
        {
            if (!_ask.IsOpen || e.Key != Key.Escape) return;
            _ask.Keep();
            e.Handled = true;
        }

        private void OnExport(object sender, RoutedEventArgs e) => Said(BackupDone, BackupWindow.Export(this, _store));
        private void OnImport(object sender, RoutedEventArgs e) => Said(BackupDone, BackupWindow.Import(this, _store));

        private static void Said(DoneNote note, string done)
        {
            if (done != null) note.Say(done);
        }

        private void ShowFine()
        {
            bool fine = FinePart.Find() != null;
            FineText.Text = fine ? "いまは高精度の読み取りです（NDLOCR-Lite）" : "いまは標準の読み取りです";
            FineText.ToolTip = fine ? "国立国会図書館の NDLOCR-Lite を使っています（CC BY 4.0）" : "Windows に付いている機能を使っています";
            FineButton.Content = fine ? "標準に戻す" : "高精度の部品を追加";
            FineButton.IsEnabled = true;
        }

        private void OnFine(object sender, RoutedEventArgs e)
        {
            if (FinePart.Find() != null)
                _ask.Show("標準の読み取りに戻しますか？", "高精度の部品を消します。部品のファイルがあれば、また追加できます。", null, "戻る", "標準に戻す", false, RemoveFine);
            else AddFine();
        }

        private void RemoveFine()
        {
            try { FinePart.Remove(); }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException) { Busy(error); }
            ShowFine();
        }

        private async void AddFine()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "高精度の部品を選ぶ", FileName = FinePart.FileName, Filter = "coppe の部品|*.onnx" };
            if (dialog.ShowDialog(this) != true) return;
            FineButton.IsEnabled = false;
            FineText.Text = "確かめています…";
            try
            {
                string problem = await Task.Run(() => FinePart.Add(dialog.FileName));
                if (problem != null) _ask.Tell("部品を追加できませんでした", problem);
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException) { Busy(error); }
            ShowFine();
        }

        private void Busy(Exception error)
        {
            Log.Write(error);
            _ask.Tell("うまくいきませんでした", "読み取りの最中かもしれないので、少し待ってからもう一度お試しください。");
        }

        private void OnLeave(object sender, RoutedEventArgs e) => Leave();

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _ask.Show("コピーの履歴をすべて消しますか？", "ピン留めと、登録したものは残ります。\n消すと、元には戻せません。", null, "戻る", "すべて消す", true,
                () => ClearDone.Say(_store.ClearHistory() + "件を消しました"));
        }
    }
}
