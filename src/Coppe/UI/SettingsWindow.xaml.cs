using System.Windows.Interop;
using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

        private readonly Settings _settings;
        private readonly Func<int, char, bool> _changeHotkey;
        private readonly Action _saved;
        private readonly ClipStore _store;
        private Action _back;

        /// <param name="changeHotkey">キーを切り替える。使えなければ元に戻して false を返す。</param>
        public SettingsWindow(Settings settings, Func<int, char, bool> changeHotkey, Action saved, ClipStore store)
        {
            InitializeComponent();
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
            EasyBox.IsChecked = settings.Easy;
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
            _settings.RetentionDays = (int)DaysBox.SelectedValue;
            _settings.ExcludedApps = Settings.ParseApps(Lines(AppsBox.Text));
            AutoStart.Set(StartupBox.IsChecked == true);
            _saved();
            Leave();
        }

        private void OnExport(object sender, RoutedEventArgs e) => BackupWindow.Export(this, _store);
        private void OnImport(object sender, RoutedEventArgs e) => BackupWindow.Import(this, _store);

        private void ShowFine()
        {
            bool fine = FinePart.Find() != null;
            FineText.Text = fine ? "高精度" : "標準";
            FineText.ToolTip = fine ? "国立国会図書館の NDLOCR-Lite を使っています（CC BY 4.0）" : "Windows に付いている機能を使っています";
            FineButton.Content = fine ? "標準に戻す" : "高精度の部品を追加";
            FineButton.IsEnabled = true;
        }

        private async void OnFine(object sender, RoutedEventArgs e)
        {
            try
            {
                if (FinePart.Find() != null)
                {
                    MessageBoxResult answer = MessageBox.Show(this, "高精度の部品を消して、標準の読み取りに戻します。\n部品のファイルがあれば、また追加できます。",
                        "標準に戻す", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.OK) FinePart.Remove();
                }
                else
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog { Title = "高精度の部品を選ぶ", FileName = FinePart.FileName, Filter = "coppe の部品|*.onnx" };
                    if (dialog.ShowDialog(this) != true) return;
                    FineButton.IsEnabled = false;
                    FineText.Text = "確かめています…";
                    string problem = await Task.Run(() => FinePart.Add(dialog.FileName));
                    if (problem != null) MessageBox.Show(this, problem, "coppe", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                Log.Write(error);
                MessageBox.Show(this, "うまくいきませんでした。読み取りの最中かもしれないので、少し待ってからもう一度お試しください。", "coppe", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            ShowFine();
        }

        private void OnLeave(object sender, RoutedEventArgs e) => Leave();

        private void OnClear(object sender, RoutedEventArgs e)
        {
            MessageBoxResult answer = MessageBox.Show(this,
                "コピーの履歴をすべて消します。元には戻せません。\nピン留めと、登録したものは残ります。",
                "履歴をすべて消す", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK) return;
            int count = _store.ClearHistory();
            MessageBox.Show(this, count + "件を消しました。", "coppe");
        }
    }
}
