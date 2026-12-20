using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Coppe.Core;
using Coppe.UI;
using Coppe.Windows;

namespace Coppe
{
    internal sealed class App : Application
    {
        private const int HotkeyId = 1;

        private readonly string _directory;
        private readonly uint _openMessage, _quitMessage;
        private readonly uint _taskbarMessage = Native.RegisterWindowMessage("TaskbarCreated");

        private HwndSource _messages;
        private Settings _settings;
        private ClipStore _store;
        private ClipboardWatcher _watcher;
        private TrayIcon _tray;
        private PanelWindow _panel;
        private ScreenText _screenText;
        private ImageTexts _imageTexts;
        private SettingsWindow _settingsWindow;
        private DateTime? _saveFailedAt;

        private string SettingsPath => Path.Combine(_directory, "settings.ini");

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == ImageReader.Argument)
            {
                ImageReader.Serve(args.Length > 1 ? args[1] : null);
                return;
            }
            bool quit = args.Length == 1 && args[0] == "--quit";
            // --data は動作テスト用。普段のデータを汚さずに試せる。
            string directory = args.Length == 2 && args[0] == "--data"
                ? Path.GetFullPath(args[1])
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "coppe");
            Directory.CreateDirectory(directory);
            Log.Open(directory);
            FinePart.Open(directory);

            string id = "coppe-" + ClipStore.HashBytes(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())).Replace('\\', '_').Replace('/', '_');
            uint openMessage = Native.RegisterWindowMessage(id), quitMessage = Native.RegisterWindowMessage(id + "-quit");
            if (quit)
            {
                QuitOthers(quitMessage);
                return;
            }
            using (var mutex = new Mutex(true, id, out bool first))
            {
                if (!first)
                {
                    // すでに動いているので、そちらのパネルを開く
                    Native.PostMessage(Native.HWND_BROADCAST, openMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                new App(directory, openMessage, quitMessage).Run();
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>動いている coppe を終わらせて、終わるまで待つ。インストーラーが exe を入れ替えたり消したりする前に呼ぶ。</summary>
        private static void QuitOthers(uint quitMessage)
        {
            Native.PostMessage(Native.HWND_BROADCAST, quitMessage, IntPtr.Zero, IntPtr.Zero);
            using (Process self = Process.GetCurrentProcess())
                foreach (Process other in Process.GetProcessesByName(self.ProcessName))
                    using (other)
                    {
                        if (other.Id == self.Id || other.SessionId != self.SessionId) continue;
                        // この知らせを知らない前の版は、待っても終わらないので閉じる。履歴は1件ごとに保存しているので失われない
                        try { if (!other.WaitForExit(4000)) { other.Kill(); other.WaitForExit(3000); } }
                        catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                    }
        }

        private App(string directory, uint openMessage, uint quitMessage)
        {
            _quitMessage = quitMessage;
            _directory = directory;
            _openMessage = openMessage;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/coppe;component/UI/Styles.xaml") });
            DispatcherUnhandledException += OnError;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                Begin();
            }
            catch (Exception error)
            {
                Log.Write(error);
                MessageBox.Show("coppe を始められませんでした。\n\n" + error.Message, "coppe", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        private void Begin()
        {
            _settings = Settings.Load(SettingsPath);
            Theme.Apply(_settings.Theme, _settings.PlainRowIcons);
            byte[] key = DataKey.LoadOrCreate(_directory, out string movedTo);
            _store = new ClipStore(_directory, key);
            _store.Purge(_settings.RetentionDays, DateTime.UtcNow);

            // 通知を受け取るための、見えないウィンドウ
            _messages = new HwndSource(new HwndSourceParameters("coppe") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) });
            _messages.AddHook(OnMessage);

            _tray = new TrayIcon(_messages.Handle);
            _tray.Clicked += () => _panel.OnTrayClick();
            _tray.MenuRequested += OnMenu;

            _watcher = new ClipboardWatcher(_store, _settings, Dispatcher);
            _watcher.SaveFailed += OnSaveFailed;
            _panel = new PanelWindow(_store, _settings, _watcher, _tray.Notify, OpenSettings, () => _settings.Save(SettingsPath), target => _screenText.Start(target));
            _screenText = new ScreenText(_store, _messages.Handle, _tray.Notify, _panel.ShowRead);
            _imageTexts = new ImageTexts(_store, _watcher, Dispatcher);
            _panel.Warm();
            _watcher.Warm();

            if (!Native.AddClipboardFormatListener(_messages.Handle)) throw new InvalidOperationException("コピーを見張れませんでした");
            bool ready = RegisterHotkey();
            UpdateTip();

            if (movedTo != null)
                _tray.Notify("新しい履歴で始めました", "以前の履歴が読めなかったため、消さずに別の場所へ移しました。\n" + movedTo);
            else if (_store.BrokenFileBackup != null)
                _tray.Notify("履歴の一部が読めませんでした", "読めた分で続けます。元のファイルは残してあります。");
            else if (!ready)
                _tray.Notify(_settings.HotkeyText + " が使えません", "他のアプリが使っています。このアイコンを右クリックし、設定でキーを変えてください。");
            else if (!_settings.Welcomed)
            {
                // 通知は見逃されやすいので、最初だけパネルそのものを見せる。使い方は空の一覧に書いてある。
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _panel.OpenAtMouse()));
                _settings.Welcomed = true;
                _settings.Save(SettingsPath);
            }

            AutoStart.Refresh();
            _imageTexts.Begin();
            var purge = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
            purge.Tick += (s, a) => Purge();
            purge.Start();
        }

        private void OnSaveFailed()
        {
            // コピーのたびに出るとうるさいので、10分に1回まで
            if (_saveFailedAt != null && DateTime.UtcNow - _saveFailedAt.Value < TimeSpan.FromMinutes(10)) return;
            _saveFailedAt = DateTime.UtcNow;
            _tray.Notify("履歴を保存できません", "ディスクの空きを確かめてください。終了すると、今の分は消えることがあります。");
        }

        private void Purge()
        {
            if (!_panel.IsVisible) _store.Purge(_settings.RetentionDays, DateTime.UtcNow);
        }

        private bool RegisterHotkey()
        {
            return Native.RegisterHotKey(_messages.Handle, HotkeyId, (uint)_settings.Modifiers | Native.MOD_NOREPEAT, _settings.Key);
        }

        private bool ChangeHotkey(int modifiers, char key)
        {
            // 変えていないなら、他のアプリに取られていても、ほかの設定は保存できるようにする
            if (modifiers == _settings.Modifiers && key == _settings.Key)
            {
                Native.UnregisterHotKey(_messages.Handle, HotkeyId);
                RegisterHotkey();
                return true;
            }
            int oldModifiers = _settings.Modifiers;
            char oldKey = _settings.Key;
            Native.UnregisterHotKey(_messages.Handle, HotkeyId);
            _settings.Modifiers = modifiers;
            _settings.Key = key;
            if (RegisterHotkey()) return true;
            _settings.Modifiers = oldModifiers;
            _settings.Key = oldKey;
            RegisterHotkey();
            return false;
        }

        private void UpdateTip()
        {
            _tray.SetTip("coppe（" + _settings.HotkeyText + " で開く）");
        }

        private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_CLIPBOARDUPDATE) _watcher?.OnClipboardChanged();
            else if (msg == Native.WM_HOTKEY) _panel.OnHotkey();
            else if (msg == TrayIcon.CallbackMessage) _tray.OnMessage(lParam);
            else if (msg == (int)_openMessage) _panel?.OpenAtMouse();
            else if (msg == (int)_quitMessage) Dispatcher.BeginInvoke(new Action(Shutdown));
            else if (msg == (int)_taskbarMessage) _tray?.Add();
            else if (Theme.IsColorChange(msg, lParam) && _settings != null) Theme.Apply(_settings.Theme, _settings.PlainRowIcons);    // Windows の明るい・暗いが変わった
            return IntPtr.Zero;
        }

        private void OnMenu()
        {
            switch (_tray.ShowMenu("開く", "画面の文字をコピー", "設定", null, "終了"))
            {
                case 1: _panel.OpenAtMouse(); break;
                case 2: _screenText.Start(IntPtr.Zero); break;
                case 3: OpenSettings(null); break;
                case 5: Shutdown(); break;
            }
        }

        /// <param name="back">coppe の画面から開いたときの、その画面に戻る方法。</param>
        /// <param name="near">一覧から開いたときの、一覧があった場所。同じ所で画面を入れ替えて、目線が動かないようにする。</param>
        private void OpenSettings(Action back, Native.RECT? near = null)
        {
            if (_settingsWindow != null)
            {
                if (back != null) _settingsWindow.SetBack(back);
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new SettingsWindow(_settings, ChangeHotkey, () =>
            {
                _settings.Save(SettingsPath);
                Theme.Apply(_settings.Theme, _settings.PlainRowIcons);
                UpdateTip();
                Purge();
            }, _store);
            _settingsWindow.SetBack(back);
            if (near != null) _settingsWindow.PlaceAt(near.Value);
            _settingsWindow.Closed += (s, e) => _settingsWindow = null;
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void OnError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // 常駐アプリなので、1つの操作の失敗では終わらせない
            Log.Write(e.Exception);
            _tray?.Notify("うまくいきませんでした", "もう一度お試しください。続く場合は coppe を起動し直してください。");
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_messages != null)
            {
                Native.RemoveClipboardFormatListener(_messages.Handle);
                Native.UnregisterHotKey(_messages.Handle, HotkeyId);
            }
            _tray?.Dispose();
            _store?.Dispose();
            base.OnExit(e);
        }
    }
}
