using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

// 本物の koppe.exe を動かし、実際のキー入力とクリップボードで確かめる。
// 使い方: Koppe.E2E.exe <koppe.exe> <画面を保存するフォルダ>
// 実行中はキーボードとクリップボードを占有するので、普段使いのPCでは動かさないこと。
internal static class Program
{
    private const int ALT = 0x12, CTRL = 0x11, SHIFT = 0x10, ENTER = 0x0D, TAB = 0x09, ESC = 0x1B, DOWN = 0x28;

    private static string _exe, _shots, _data;
    private static Process _koppe;
    private static Form _form;
    private static TextBox _box;
    private static int _failed, _shot;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        _exe = Path.GetFullPath(args[0]);
        _shots = Path.GetFullPath(args[1]);
        _data = Path.Combine(Path.GetTempPath(), "koppe-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_shots);

        StartForm();
        try
        {
            StartKoppe();
            Run();
        }
        catch (Exception e)
        {
            _failed++;
            Console.WriteLine("FAIL  途中で止まった\n" + e);
            Shot("error");
        }
        finally
        {
            foreach (int k in new[] { ALT, CTRL, SHIFT }) Up(k);
            try { if (!_koppe.HasExited) _koppe.Kill(); } catch (InvalidOperationException) { }
        }

        string log = Path.Combine(_data, "error.log");
        if (File.Exists(log))
        {
            _failed++;
            Console.WriteLine("FAIL  エラーが記録されている\n" + File.ReadAllText(log));
        }
        Console.WriteLine(_failed == 0 ? "すべて成功" : _failed + " 件失敗");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run()
    {
        Copy("りんご");
        Copy("みかん");
        Copy("https://example.com/access");
        Copy("ぶどう");

        // Alt+V、V、離す → 2つ目が貼り付く
        Check("2つ目を選んで離すと貼り付く", "https://example.com/access", () =>
        {
            OpenTimed("初回");
            Sleep(400); Tap('V'); Sleep(200);
            Shot("hold");
            Up(ALT);
        });
        Check("離すとパネルが閉じる", false, () => PanelVisible());

        Check("Vを押しっぱなしにしても動かない", "ぶどう", () =>
        {
            Down(ALT); Down('V'); WaitPanel(true);
            for (int i = 0; i < 20; i++) { Sleep(30); Down('V'); }
            Up('V'); Up(ALT);
        });

        Check("Shift+Vで戻れる", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300);
            Tap('V'); Tap('V'); Down(SHIFT); Tap('V'); Tap('V'); Up(SHIFT); Sleep(100); Up(ALT);
        });

        Check("数字で選べる", "みかん", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap('3'); Sleep(100); Up(ALT);
        });

        Check("Escで何も貼らずに閉じる", "", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap(ESC); Sleep(200); Up(ALT);
        });

        // 短く押す → 開いたまま → 検索して Enter
        Check("短く押すと開いたままになり検索して貼れる", "りんご", () =>
        {
            Down(ALT); Tap('V'); Up(ALT);
            WaitPanel(true); Sleep(600);
            Type("リンゴ"); Sleep(300);     // カタカナでも見つかる
            Shot("search");
            Tap(ENTER);
        });

        Check("押している間にFで検索できる", "みかん", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap('F'); Sleep(200); Up(ALT); Sleep(300);
            Type("みか"); Sleep(300); Tap(ENTER);
        });

        for (int i = 0; i < 5; i++)
        {
            Check("短く押すとパネルが前面になり、外をクリックすると閉じる", "前面 閉じた", () =>
            {
                Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(400);
                string front = GetForegroundWindow() == FindWindow(null, "koppe パネル") ? "前面" : "前面でない";
                Click(_form.Right + 60, _form.Top + 20); Sleep(400);
                return front + (PanelVisible() ? " 開いたまま" : " 閉じた");
            });
        }

        Check("短く2回押すと閉じる", false, () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(400);
            Down(ALT); Tap('V'); Up(ALT); Sleep(400);
            return PanelVisible();
        });

        Check("編集して貼り付け", "ぶどう狩り", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap('E'); Sleep(300); Up(ALT); Sleep(300);
            Type("狩り"); Sleep(200);
            Shot("edit");
            Down(CTRL); Tap(ENTER); Up(CTRL);
        });

        // 記録しない目印の付いたコピー
        Check("記録しない目印があれば履歴に入らない", "ぶどう狩り", () =>
        {
            Ui(() =>
            {
                var d = new DataObject();
                d.SetText("ひみつ", TextDataFormat.UnicodeText);
                d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
                Clipboard.SetDataObject(d, true, 10, 50);
            });
            Sleep(500);
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(400); Up(ALT);
        });

        // 画像
        CopyImage();
        Check("画像を貼り付けに使える", "320x200", () =>
        {
            Copy("画像の後");
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap('V'); Sleep(500);
            Shot("image");
            Up(ALT); Sleep(700);
            return Ui(() => Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height : "なし");
        });

        // ピン留め
        Check("ピン留めすると上に出て、最初の選択は新しいコピーのまま", "画像の後", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap(DOWN); Tap(DOWN); Sleep(100); Tap('P'); Sleep(200);
            Tap(ESC); Up(ALT); Sleep(300);
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(500);
            Shot("pin");
            Up(ALT);
        });

        // 定型文
        Check("定型文を登録して貼れる", "いつもお世話になっております。", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Shot("snippets-empty");
            Invoke("追加"); Sleep(500);
            Type("いつもお世話になっております。"); Sleep(200);
            Shot("snippet-edit");
            Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(500);
            Shot("snippets");
            Tap(ENTER);
        });

        Check("右クリックから定型文に追加し、フォルダに分けられる", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Type("ぶどう"); Sleep(400);
            GetWindowRect(FindWindow(null, "koppe パネル"), out RECT r);
            Click(r.Left + 120, r.Top + 130 + 52, 8);      // 2件目（1件目はピン留めした「ぶどう狩り」）
            Sleep(500);
            Shot("context-menu");
            for (int i = 0; i < 4; i++) Tap(DOWN);
            Tap(ENTER); Sleep(500);
            AutomationElement folder = Find("フォルダ", ControlType.ComboBox);
            ((ValuePattern)folder.GetCurrentPattern(ValuePattern.Pattern)).SetValue("くだもの");
            Sleep(200);
            Shot("snippet-folder-edit");
            Invoke("保存"); Sleep(500);
            Shot("snippet-folder");
            Tap(ENTER);
        });

        // たくさんコピーした状態
        for (int i = 1; i <= 12; i++) Copy("メモ " + i + "\r\n2行目の内容 " + i);
        Check("ファイルを記録できる", true, () =>
        {
            Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { _exe }));
            Sleep(500);
            for (int i = 0; i < 3; i++) { OpenTimed("2回目以降"); Sleep(300); Tap(ESC); Up(ALT); Sleep(300); }
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(500);
            Shot("many");
            Tap(ESC); Up(ALT);
            return true;
        });

        Settings();

        // 再起動
        Check("再起動しても履歴が残る", "メモ 12\r\n2行目の内容 12", () =>
        {
            _koppe.Kill();
            _koppe.WaitForExit();
            File.WriteAllText(Path.Combine(_data, "settings.ini"), "Welcomed=1\r\nExcludedApps=Koppe.E2E\r\n");
            StartKoppe();
            Focus(); Sleep(300);
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(400); Tap('V'); Sleep(200); Up(ALT);
        });

        // 上の再起動で、このテスト自身を「記録しないアプリ」にした
        Copy("除外アプリからのコピー");
        Sleep(500);
        Check("記録しないアプリからのコピーは残らない", "いつもお世話になっております。", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Type("除外アプリ"); Sleep(300);
            Shot("excluded");
            for (int i = 0; i < 5; i++) Tap(0x08);
            Type("いつも"); Sleep(300); Tap(ENTER);
        });

        Sleep(3000);
        _koppe.Refresh();
        TimeSpan before = _koppe.TotalProcessorTime;
        Sleep(10000);
        _koppe.Refresh();
        Console.WriteLine("      待機中のCPU 10秒で " + (_koppe.TotalProcessorTime - before).TotalMilliseconds + "ms");
        Console.WriteLine("      メモリ 実使用 " + _koppe.WorkingSet64 / 1048576 + "MB / 専有 " + _koppe.PrivateMemorySize64 / 1048576 + "MB");
        Console.WriteLine("      exeの大きさ " + new FileInfo(_exe).Length / 1024 + "KB");
    }

    private static void Settings()
    {
        // 常駐アイコンの右クリックと同じ通知を送り、メニューから設定を開く
        Check("設定を開ける", true, () =>
        {
            PostMessage(FindWindow(null, "koppe"), 0x8001, IntPtr.Zero, (IntPtr)0x0205);
            Sleep(700);
            Shot("menu");
            Tap(DOWN); Tap(DOWN); Tap(ENTER); Sleep(1200);
            IntPtr window = FindWindow(null, "koppe の設定");
            Shot("settings");
            SetForegroundWindow(window);
            Sleep(200);
            Tap(ESC);
            Sleep(500);
            return window != IntPtr.Zero && !IsWindow(window);
        });
    }

    // ---- 道具 ----

    private static void StartForm()
    {
        var ready = new ManualResetEvent(false);
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            _form = new Form
            {
                Text = "貼り付け先", StartPosition = FormStartPosition.Manual,
                Location = new Point(40, 30), Size = new Size(620, 260), Font = new Font("Yu Gothic UI", 12),
            };
            // Alt を押して離すとメニューに移る、よくあるアプリと同じ条件にする
            var menu = new MenuStrip();
            menu.Items.Add("ファイル(&F)");
            menu.Items.Add("表示(&V)");
            _box = new TextBox { Multiline = true, Dock = DockStyle.Fill, AcceptsReturn = true };
            _form.Controls.Add(_box);
            _form.Controls.Add(menu);
            _form.MainMenuStrip = menu;
            _form.Shown += (s, e) => ready.Set();
            Application.Run(_form);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.WaitOne();
    }

    private static void StartKoppe()
    {
        _koppe = Process.Start(new ProcessStartInfo(_exe, "--data \"" + _data + "\"") { UseShellExecute = false });
        for (int i = 0; i < 100 && FindWindow(null, "koppe パネル") == IntPtr.Zero; i++)
        {
            Sleep(100);
            if (_koppe.HasExited) throw new Exception("koppe が終了した: " + _koppe.ExitCode);
        }
        Sleep(2500);
    }

    /// <summary>入力欄を空にして act を行い、貼り付いた文字を確かめる。</summary>
    private static void Check(string name, string expected, Action act)
    {
        Focus();
        Ui(() => _box.Text = "");
        act();
        string actual = null;
        for (int i = 0; i < 20; i++)
        {
            Sleep(100);
            actual = Ui(() => _box.Text);
            if (actual == expected && i >= 4) break;
        }
        Report(name, expected, actual);
    }

    private static void Check<T>(string name, T expected, Func<T> act)
    {
        Focus();
        Report(name, expected, act());
    }

    private static void Report(string name, object expected, object actual)
    {
        bool ok = Equals(expected, actual);
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : "\n      期待: " + expected + "\n      実際: " + actual));
        if (ok) return;
        _failed++;
        Shot("fail");
        foreach (int k in new[] { ALT, CTRL, SHIFT }) Up(k);
        if (PanelVisible()) { Tap(ESC); Tap(ESC); Sleep(300); }
    }

    private static void Focus()
    {
        SendInput(1, new[] { new INPUT() }, Marshal.SizeOf(typeof(INPUT)));     // 前面に出す許可を得る
        Ui(() => { SetForegroundWindow(_form.Handle); _form.Activate(); _box.Focus(); });
        Sleep(250);
        if (GetForegroundWindow() != Ui(() => _form.Handle)) Console.WriteLine("      注意: 貼り付け先が前面になっていない");
    }

    private static void Copy(string text)
    {
        Ui(() => Clipboard.SetDataObject(text, true, 10, 50));
        Sleep(250);
    }

    private static void CopyImage()
    {
        Ui(() =>
        {
            using (var b = new Bitmap(320, 200))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.FromArgb(0xDC, 0xE9, 0xDF));
                    g.FillEllipse(Brushes.RoyalBlue, 130, 70, 60, 60);
                }
                Clipboard.SetImage(b);
            }
        });
        Sleep(900);
    }

    private static void OpenTimed(string label)
    {
        Down(ALT);
        Sleep(50);
        var sw = Stopwatch.StartNew();
        Down('V');
        WaitPanel(true);
        Console.WriteLine("      パネルが出るまで（" + label + "） " + sw.ElapsedMilliseconds + "ms");
        Up('V');
    }

    private static void Click(int x, int y, uint down = 2)
    {
        Cursor.Position = new Point(x, y);
        Sleep(50);
        foreach (uint flag in new[] { down, down * 2 })
        {
            var input = new INPUT();
            input.u.mi.flags = flag;
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
            Sleep(30);
        }
    }

    private static AutomationElement Find(string name, ControlType type)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "koppe パネル"));
        return panel.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            ?? throw new Exception("見つからない: " + name);
    }

    private static void Invoke(string name)
    {
        ((InvokePattern)Find(name, ControlType.Button).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    private static long WaitPanel(bool visible)
    {
        var sw = Stopwatch.StartNew();
        while (PanelVisible() != visible && sw.ElapsedMilliseconds < 3000) Thread.Sleep(1);
        if (PanelVisible() != visible) throw new Exception("パネルが" + (visible ? "出ない" : "消えない"));
        return sw.ElapsedMilliseconds;
    }

    private static bool PanelVisible()
    {
        IntPtr hwnd = FindWindow(null, "koppe パネル");
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
    }

    private static void Shot(string name)
    {
        Rectangle r = Screen.PrimaryScreen.Bounds;
        using (var b = new Bitmap(r.Width, r.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            string file = (++_shot).ToString("00") + "-" + name + ".png";
            b.Save(Path.Combine(_shots, file), ImageFormat.Png);
            if (Environment.GetEnvironmentVariable("KOPPE_LOG_SHOTS") != "1") return;
            string text = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(_shots, file)));
            for (int i = 0; i < text.Length; i += 4000)
                Console.WriteLine("SHOT " + file + " " + text.Substring(i, Math.Min(4000, text.Length - i)));
        }
    }

    private static void Sleep(int ms) => Thread.Sleep(ms);
    private static void Ui(Action a) => _form.Invoke(a);
    private static T Ui<T>(Func<T> f) => (T)_form.Invoke(f);

    private static void Tap(int vk) { Down(vk); Sleep(20); Up(vk); Sleep(20); }
    private static void Down(int vk) => Send((ushort)vk, 0, 0);
    private static void Up(int vk) => Send((ushort)vk, 0, 2);
    private static void Type(string text)
    {
        foreach (char c in text) { Send(0, c, 4); Send(0, c, 4 | 2); Sleep(15); }
    }

    private static void Send(ushort vk, ushort scan, uint flags)
    {
        if (vk == DOWN) flags |= 1;
        var input = new INPUT { type = 1 };
        input.u.ki.wVk = vk;
        input.u.ki.wScan = scan;
        input.u.ki.dwFlags = flags;
        if (SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) != 1) throw new Exception("キーを送れない");
    }

    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] private struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public UNION u; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
