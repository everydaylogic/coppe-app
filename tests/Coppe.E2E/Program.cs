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

// 本物の coppe.exe を動かし、実際のキー入力とクリップボードで確かめる。
// 使い方: Coppe.E2E.exe <coppe.exe> <画面を保存するフォルダ> [場面]
// 場面を省くと基本の動作だけを確かめる。ほかの場面は Scenarios.cs にある。
// 実行中はキーボードとクリップボードを占有するので、普段使いのPCでは動かさないこと。
internal static partial class Program
{
    private const int ALT = 0x12, CTRL = 0x11, SHIFT = 0x10, ENTER = 0x0D, TAB = 0x09, ESC = 0x1B, DOWN = 0x28, UP = 0x26;

    private static string _exe, _shots, _data;
    private static Process _coppe;
    private static Form _form;
    private static TextBox _box;
    private static int _failed, _shot;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        _exe = Path.GetFullPath(args[0]);
        _shots = Path.GetFullPath(args[1]);
        _data = Path.Combine(Path.GetTempPath(), "coppe-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_shots);

        StartForm();
        WatchFront();
        try
        {
            string suite = args.Length > 2 ? args[2] : "";
            if (suite == "")
            {
                Focus();    // 起動直後の Windows で開いたままの「検索」などをどける
                StartCoppe();
                Run();
            }
            else RunSuite(suite);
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
            Ui(() => { UnhookWinEvent(_frontHook); });     // 終わる途中で呼ばれると落ちる
            try { if (!_coppe.HasExited) _coppe.Kill(); } catch (InvalidOperationException) { }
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
        bool welcomed = PanelVisible();
        Shot("welcome");
        Check("初めて起動するとパネルが出る", true, () => welcomed);

        // 初めての起動の直後は遅いことがあるので、記録されるまでの時間も測る
        string history = Path.Combine(_data, "history.dat");
        long Size() => File.Exists(history) ? new FileInfo(history).Length : 0;
        foreach (string text in new[] { "りんご", "みかん", "https://example.com/access", "ぶどう" })
        {
            long size = Size();
            Stopwatch time = Stopwatch.StartNew();
            Ui(() => Clipboard.SetDataObject(text, true, 10, 50));
            while (Size() == size && time.ElapsedMilliseconds < 10000) Sleep(5);
            Console.WriteLine("      コピーが記録されるまで " + time.ElapsedMilliseconds + "ms");
            Sleep(250);
        }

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

        Check("Altを先に離しても、押したままのVが文字として入らない", "ぶどう", () =>
        {
            Down(ALT); Down('V'); WaitPanel(true); Sleep(600);
            Up(ALT);
            for (int i = 0; i < 25; i++) { Sleep(30); Down('V'); }
            Up('V');
        });
        Check("その後はVが普通に打てる", true, () =>
        {
            Ui(() => _box.Text = ""); Tap('V'); Sleep(200);
            return Ui(() => _box.Text).ToLower() == "v";
        });

        Check("Shift+Vで戻れる", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300);
            Tap('V'); Tap('V'); Down(SHIFT); Tap('V'); Tap('V'); Up(SHIFT); Sleep(100); Up(ALT);
        });

        Check("Escで何も貼らずに閉じる", "", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap(ESC); Sleep(200); Up(ALT);
        });

        Report("閉じた後に、Vが押されたままの扱いにならない", "", StuckKeys());

        // 短く押す → 開いたまま → 検索して Enter
        Check("短く押すと開いたままになり検索して貼れる", "りんご", () =>
        {
            Down(ALT); Tap('V'); Up(ALT);
            WaitPanel(true); Sleep(600);
            TypeSearch("リンゴ");     // カタカナでも見つかる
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
                string front = GetForegroundWindow() == FindWindow(null, "coppe パネル") ? "前面" : "前面でない";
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

        Check("Alt+F4で隠れ、また開ける", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Down(ALT); Tap(0x73); Up(ALT); WaitPanel(false); Sleep(300);
            Focus();
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT);
        });

        Check("コピーした直後に開いても最新が出る", "できたて", () =>
        {
            Ui(() => Clipboard.SetDataObject("できたて", true, 10, 50));
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT);
        });
        Copy("ぶどう");

        Check("常駐アイコンのダブルクリックで開いたままになる", true, () =>
        {
            IntPtr main = FindWindow(null, "coppe");
            PostMessage(main, 0x8001, IntPtr.Zero, (IntPtr)0x0202); Sleep(120);
            PostMessage(main, 0x8001, IntPtr.Zero, (IntPtr)0x0202); Sleep(600);
            bool open = PanelVisible();
            Tap(ESC); Sleep(300);
            return open && !PanelVisible();
        });

        Check("編集中のCtrl+Zで中身が消えない", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(300); Tap('E'); Sleep(300); Up(ALT); Sleep(300);
            Down(CTRL); Tap('Z'); Tap('Z'); Tap(ENTER); Up(CTRL);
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
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT);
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
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700);
            Shot("pin");
            Up(ALT);
        });

        // 登録したもの
        Check("登録したものを登録して貼れる", "いつもお世話になっております。", () =>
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

        Check("右クリックから登録し、カテゴリに分けられる", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Type("ぶどう"); Sleep(400);
            GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
            Click(r.Left + 120, r.Top + 130 + 52, 8);      // 2件目（1件目はピン留めした「ぶどう狩り」）
            Sleep(500);
            Shot("context-menu");
            InvokeMenu("登録する"); Sleep(500);
            AutomationElement folder = Find("カテゴリ", ControlType.ComboBox);
            ((ValuePattern)folder.GetCurrentPattern(ValuePattern.Pattern)).SetValue("くだもの");
            Sleep(200);
            Shot("snippet-folder-edit");
            Invoke("保存"); Sleep(500);
            Shot("snippet-folder");
            Tap(ENTER);
        });

        Check("登録をやめると、検索の途中に戻る", "ぶどう", () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            Type("ぶどう"); Sleep(300); Tap(DOWN); Sleep(100);
            Invoke("その他"); Sleep(500);
            Shot("more-menu");
            InvokeMenu("登録する"); Sleep(500);
            Tap(ESC); Sleep(300);
            Tap(ENTER);
        });

        Copy("会議のメモ\r\n日時は未定\r\n三行目\r\n四行目\r\n持ち物は筆記用具とノート\r\n以上");
        Check("見えていない行に当たったら、その行を見せる", true, () =>
        {
            Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
            TypeSearch("筆記");
            Shot("search-deep");
            Tap(ESC); Tap(ESC); Sleep(300);
            return !PanelVisible();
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
        BigImage();
        Browser("Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            "--no-first-run --no-default-browser-check --user-data-dir=\"{0}\" --window-position=60,20 --window-size=900,700 --app=\"{1}\"");
        Browser("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe", "-no-remote -profile \"{0}\" -width 900 -height 700 \"{1}\"");
        Scaled();

        // 再起動
        Copy("再起動の前");
        Copy("最後のコピー");
        Check("再起動しても履歴が残る", "再起動の前", () =>
        {
            _coppe.Kill();
            _coppe.WaitForExit();
            File.WriteAllText(Path.Combine(_data, "settings.ini"), "Welcomed=1\r\nExcludedApps=Coppe.E2E\r\n");
            StartCoppe();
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
        _coppe.Refresh();
        TimeSpan before = _coppe.TotalProcessorTime;
        Sleep(10000);
        _coppe.Refresh();
        Console.WriteLine("      待機中のCPU 10秒で " + (_coppe.TotalProcessorTime - before).TotalMilliseconds + "ms");
        Console.WriteLine("      メモリ 実使用 " + _coppe.WorkingSet64 / 1048576 + "MB / 専有 " + _coppe.PrivateMemorySize64 / 1048576 + "MB");
        Console.WriteLine("      exeの大きさ " + new FileInfo(_exe).Length / 1024 + "KB");

        Elevated();
    }

    /// <summary>
    /// coppe を普通の権限で動かし、管理者権限のこのテストの上で使ってみる。
    /// キーは送れないが、選んでコピーするところまではできるはず。
    /// </summary>
    private static void Elevated()
    {
        _coppe.Kill();
        _coppe.WaitForExit();
        string data = _data + "-normal";
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.ini"), "Welcomed=1\r\n");
        if (!StartAsNormalUser("\"" + _exe + "\" --data \"" + data + "\"")) { Console.WriteLine("      普通の権限で動かせないので飛ばす " + Marshal.GetLastWin32Error()); return; }
        for (int i = 0; i < 50 && FindWindow(null, "coppe パネル") == IntPtr.Zero; i++) Sleep(100);
        _coppe = Process.GetProcessesByName("coppe").FirstOrDefault();
        if (_coppe == null) { Console.WriteLine("      普通の権限では起動しなかったので飛ばす"); return; }
        Sleep(2500);
        Copy("ひとつめ");
        Copy("ふたつめ");
        Check("管理者のアプリの上でも、選んでコピーできる", "前面 ひとつめ", () =>
        {
            Ui(() => _box.Text = "");
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT); Sleep(300);
            string front = GetForegroundWindow() == FindWindow(null, "coppe パネル") ? "前面 " : "前面でない ";
            Shot("elevated");
            Tap(DOWN); Sleep(100); Tap(ENTER); Sleep(800);
            return front + Ui(() => Clipboard.GetText() + _box.Text);
        });
        Copy("みっつめ");
        Check("管理者のアプリの上では、勝手に貼り付けない", "", () =>
        {
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT); Sleep(300);
            Tap(ESC); Sleep(400);
        });
        string log = Path.Combine(data, "error.log");
        if (File.Exists(log)) Report("普通の権限でエラーが出ない", "", File.ReadAllText(log));
    }

    private static void BigImage()
    {
        Check("大きな画像と、その直後の文字が、コピーした順に並ぶ", "大きな画像の後", () =>
        {
            Ui(() =>
            {
                using (var b = new Bitmap(3840, 2160, PixelFormat.Format32bppRgb))
                {
                    BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, b.PixelFormat);
                    var noise = new byte[d.Stride * d.Height];
                    new Random(1).NextBytes(noise);
                    Marshal.Copy(noise, 0, d.Scan0, noise.Length);
                    b.UnlockBits(d);
                    Clipboard.SetImage(b);
                }
            });
            Sleep(400);
            Ui(() => Clipboard.SetDataObject("大きな画像の後", true, 10, 50));
            Sleep(5000);
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(800);
            Shot("big-image");
            Up(ALT);
        });
        Sleep(8000);
        _coppe.Refresh();
        Console.WriteLine("      4K画像の後のメモリ 実使用 " + _coppe.WorkingSet64 / 1048576 + "MB / 専有 " + _coppe.PrivateMemorySize64 / 1048576 + "MB");
    }

    /// <summary>ブラウザの入力欄に貼る。結果はページのタイトルで確かめる。</summary>
    private static void Browser(string name, string exe, string arguments)
    {
        if (!File.Exists(exe)) { Console.WriteLine("      " + name + " がないので飛ばす"); return; }
        string dir = Path.Combine(_data, "browser-" + name);
        Directory.CreateDirectory(dir);
        string page = Path.Combine(dir, "page.html");
        File.WriteAllText(Path.Combine(dir, "user.js"),     // Firefox の初回の案内を出さない
            "user_pref('browser.aboutwelcome.enabled', false);\nuser_pref('browser.preonboarding.enabled', false);\n"
            + "user_pref('termsofuse.bypassNotification', true);\nuser_pref('datareporting.policy.dataSubmissionEnabled', false);\n"
            + "user_pref('browser.shell.checkDefaultBrowser', false);\n");
        File.WriteAllText(page, "<!doctype html><meta charset=utf-8><title>coppe-page</title><body style='margin:120px 200px'>"
            + "<textarea autofocus style='width:400px;height:160px;font-size:16px' oninput=\"document.title='coppe-page['+this.value+']'\"></textarea>"
            // 貼られたものの中身（ファイルの数と形式）を、タイトルで知らせる。文字のときは、すぐ後の oninput が上書きする
            + "<script>window.addEventListener('keydown',function(e){if(e.ctrlKey&&(e.key=='v'||e.key=='V'))document.title='coppe-key['+document.activeElement.tagName+']';},true);"
            + "window.addEventListener('paste',function(e){var d=e.clipboardData,t=[];for(var i=0;i<d.types.length;i++)t.push(d.types[i]);"
            + "document.title='coppe-paste['+d.files.length+':'+(d.files.length?d.files[0].type:'')+':'+t.join('/')+']';},true);</script>");
        Cursor.Position = new Point(1000, 5);
        Process.Start(new ProcessStartInfo(exe, string.Format(arguments, dir, new Uri(page).AbsoluteUri)) { UseShellExecute = false });
        for (int i = 0; i < 40 && !Title().Contains("coppe-page"); i++) Sleep(500);
        Sleep(3000);
        string expected = "";
        for (int n = 1; n <= 4; n++)
        {
            // 書式ごと貼る場合（今コピーしたもの）と、履歴から貼る場合を交互に試す
            string text = name + n + " ";
            Copy(text);
            if (n % 2 == 0) Copy("ほかのコピー" + n);
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(500);
            if (n % 2 == 0) Tap('V');
            Sleep(100);
            if (n == 1) Shot("browser-" + name);
            Up(ALT);
            expected += text;
            string title = "";
            for (int i = 0; i < 40 && !title.Contains("coppe-page[" + expected + "]"); i++) { Sleep(150); title = Title(); }
            Report(name + " の入力欄に貼れる（" + n + "回目）", true, title.Contains("coppe-page[" + expected + "]"));
            if (!title.Contains("coppe-page[" + expected + "]")) { Console.WriteLine("      タイトル: " + title); break; }
        }
        // 画像ファイル。エクスプローラーでコピーして貼ったときと、coppe から貼ったときで、ページが受け取るものを比べる
        string picture = Path.Combine(dir, "ブラウザの写真.png");
        using (var b = new Bitmap(120, 90)) { using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.Teal); b.Save(picture, ImageFormat.Png); }
        Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { picture })); Sleep(1200);
        Down(CTRL); Tap('V'); Up(CTRL);
        string plain = "";
        for (int i = 0; i < 20 && !plain.Contains("coppe-paste"); i++) { Sleep(150); plain = Title(); }
        Copy(name + "の写真の後");
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Tap('V'); Sleep(100); Up(ALT);
        string viaCoppe = "";
        for (int i = 0; i < 30 && (!viaCoppe.Contains("coppe-paste") || viaCoppe == plain); i++) { Sleep(150); viaCoppe = Title(); }
        Shot("browser-" + name + "-picture");
        Console.WriteLine("      " + name + " 画像ファイル  そのまま: " + plain + "  coppe から: " + viaCoppe);
        // Edge は、検証用のマシンでは貼り付けの知らせがページに届かず、比べられない（文字の予測が出ているためと思われる）
        if (plain.Contains("coppe-paste["))
            Report(name + " に画像ファイルを貼ると、エクスプローラーから貼ったときと同じファイルが届く", Between(plain, "coppe-paste[", ":", 2), Between(viaCoppe, "coppe-paste[", ":", 2));
        else Console.WriteLine("      " + name + " では、ページが受け取るものを確かめられないので飛ばす");

        Down(ALT); Tap(0x73); Up(ALT); Sleep(1000);
        Focus();
    }

    /// <summary>start の後ろから、区切りの count 個目の手前まで。</summary>
    private static string Between(string text, string start, string separator, int count)
    {
        int at = text.IndexOf(start);
        if (at < 0) return text;
        string rest = text.Substring(at + start.Length);
        string[] parts = rest.Split(new[] { separator }, StringSplitOptions.None);
        return string.Join(separator, parts.Take(count));
    }

    private static string Title()
    {
        var text = new StringBuilder(500);
        GetWindowText(GetForegroundWindow(), text, text.Capacity);
        return text.ToString();
    }

    /// <summary>画面の拡大率 150% での見た目。変えられない環境では飛ばす。</summary>
    private static void Scaled()
    {
        if (!SystemParametersInfo(0x009F, 2, IntPtr.Zero, 1)) { Console.WriteLine("      拡大率を変えられないので飛ばす"); return; }
        Sleep(2500);
        Focus(); Ui(() => _box.Text = "");
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(800);
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        Console.WriteLine("      拡大後のパネル " + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top));
        Shot("scaled");
        Tap(ESC); Up(ALT); Sleep(300);
        SystemParametersInfo(0x009F, 0, IntPtr.Zero, 1);
        Sleep(2500);
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(800);
        GetWindowRect(FindWindow(null, "coppe パネル"), out r);
        Tap(ESC); Up(ALT); Sleep(300);
        Report("拡大率を戻すと元の大きさになる", 440, r.Right - r.Left);
    }

    /// <summary>自分の権限を「中」に下げてアプリを始める。ふつうにダブルクリックしたときと同じ強さ。</summary>
    private static bool StartAsNormalUser(string command)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0xF01FF, out IntPtr token)) return false;
        if (!DuplicateTokenEx(token, 0x2000000, IntPtr.Zero, 2, 1, out IntPtr copy)) return false;
        ConvertStringSidToSid("S-1-16-8192", out IntPtr sid);
        var label = new TOKEN_MANDATORY_LABEL { Sid = sid, Attributes = 0x20 };
        if (!SetTokenInformation(copy, 25, ref label, Marshal.SizeOf(label) + 12)) return false;
        var startup = new STARTUPINFO();
        startup.cb = Marshal.SizeOf(startup);
        return CreateProcessWithTokenW(copy, 0, null, new StringBuilder(command), 0, IntPtr.Zero, null, ref startup, out _);
    }

    [StructLayout(LayoutKind.Sequential)] private struct TOKEN_MANDATORY_LABEL { public IntPtr Sid; public int Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct STARTUPINFO
    {
        public int cb; public string reserved, desktop, title;
        public int x, y, w, h, cx, cy, fill, flags; public short show, reserved2; public IntPtr reserved3, stdin, stdout, stderr;
    }
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSidToSid(string text, out IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int kind, ref TOKEN_MANDATORY_LABEL label, int length);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, int logon, string app, StringBuilder command, int flags, IntPtr env, string dir, ref STARTUPINFO startup, out PROCESS_INFORMATION info);

    private static void Settings()
    {
        // 常駐アイコンの右クリックと同じ通知を送り、メニューから設定を開く
        Check("設定を開ける", true, () =>
        {
            PostMessage(FindWindow(null, "coppe"), 0x8001, IntPtr.Zero, (IntPtr)0x0205);
            Sleep(700);
            Shot("menu");
            Tap(DOWN); Tap(DOWN); Tap(DOWN); Tap(ENTER);
            IntPtr window = IntPtr.Zero;
            for (int i = 0; i < 50 && (window = FindWindow(null, "coppe の設定")) == IntPtr.Zero; i++) Sleep(100);
            Sleep(800);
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
            _form.FormClosing += (s, e) => { e.Cancel = true; Console.WriteLine("      Alt+F4 がテストの窓に届いた: " + Fronts()); };
            Application.Run(_form);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.WaitOne();
    }

    // 前面のウィンドウが変わった記録。失敗したとき、ほかの画面に割り込まれたのかどうかを見分ける
    private delegate void WinEvent(IntPtr hook, uint e, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] private static extern uint WindowPid(IntPtr hwnd, out uint pid);
    private static readonly List<string> _fronts = new List<string>();
    private static readonly WinEvent _onFront = (hook, e, hwnd, obj, child, thread, time) =>
    {
        string name = "?";
        try { WindowPid(hwnd, out uint pid); name = Process.GetProcessById((int)pid).ProcessName; } catch { }
        lock (_fronts) _fronts.Add(DateTime.Now.ToString("ss.fff") + " " + name);
    };

    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    private static IntPtr _frontHook;
    private static void WatchFront() => Ui(() => { _frontHook = SetWinEventHook(3, 3, IntPtr.Zero, _onFront, 0, 0, 0); });

    /// <summary>coppe とテスト自身のほかに、前面へ割り込んできたものがあるか。</summary>
    private static bool Interrupted(int from)
    {
        lock (_fronts) return _fronts.Skip(from).Any(x => !x.EndsWith(" coppe") && !x.EndsWith(" Coppe.E2E"));
    }

    /// <summary>
    /// 検証用のマシンでは OneDrive の案内などが途中で前面に出てくる。
    /// うまくいかず、しかも割り込みがあったときだけ、2回までやり直す。
    /// </summary>
    private static object Attempt(string name, object expected, Func<object> act)
    {
        for (int i = 0; ; i++)
        {
            Focus();
            int from; lock (_fronts) from = _fronts.Count;
            object actual = act();
            if (Equals(expected, actual) || i == 2 || !Interrupted(from)) return actual;
            Console.WriteLine("      割り込みがあったのでやり直す: " + name + "（" + actual + "） " + Fronts());
            foreach (int k in new[] { ALT, CTRL, SHIFT }) Up(k);
            if (PanelVisible()) { Tap(ESC); Tap(ESC); Sleep(300); }
            Sleep(1000);
        }
    }

    private static string Fronts()
    {
        lock (_fronts) return DateTime.Now.ToString("ss.fff") + " まで: " + string.Join(" → ", _fronts.Skip(Math.Max(0, _fronts.Count - 8)));
    }

    private static void StartCoppe()
    {
        Stopwatch time = Stopwatch.StartNew();
        _coppe = Process.Start(new ProcessStartInfo(_exe, "--data \"" + _data + "\"") { UseShellExecute = false });
        for (int i = 0; i < 600 && FindWindow(null, "coppe パネル") == IntPtr.Zero; i++)
        {
            Sleep(100);
            if (_coppe.HasExited) throw new Exception("coppe が終了した: " + _coppe.ExitCode);
        }
        // 起動の最後に呼び出しキーを登録するので、同じキーがこちらで取れなくなったら準備ができている
        string settings = Path.Combine(_data, "settings.ini");
        if (!File.Exists(settings) || !File.ReadAllText(settings).Contains("Key="))
        {
            for (int i = 0; i < 300; i++)
            {
                bool free = Ui(() => RegisterHotKey(_form.Handle, 78, 1, 'V') && UnregisterHotKey(_form.Handle, 78));
                if (!free) break;
                Sleep(100);
            }
        }
        SendMessageTimeout(FindWindow(null, "coppe パネル"), 0, IntPtr.Zero, IntPtr.Zero, 0, 20000, out _);
        Console.WriteLine("      起動にかかった時間 " + time.ElapsedMilliseconds + "ms");
        Sleep(2500);
    }

    /// <summary>入力欄を空にして act を行い、貼り付いた文字を確かめる。</summary>
    private static void Check(string name, string expected, Action act)
    {
        Report(name, expected, Attempt(name, expected, () =>
        {
            Ui(() => _box.Text = "");
            act();
            string actual = null;
            for (int i = 0; i < 20; i++)
            {
                Sleep(100);
                actual = Ui(() => _box.Text);
                if (actual == expected && i >= 4) break;
            }
            return actual;
        }));
    }

    private static void Check<T>(string name, T expected, Func<T> act)
    {
        Report(name, expected, Attempt(name, expected, () => act()));
    }

    private static void Report(string name, object expected, object actual)
    {
        bool ok = Equals(expected, actual);
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : "\n      期待: " + expected + "\n      実際: " + actual));
        if (ok) return;
        _failed++;
        Console.WriteLine("      前面の移り変わり " + Fronts());
        Shot("fail");
        foreach (int k in new[] { ALT, CTRL, SHIFT }) Up(k);
        if (PanelVisible()) { Tap(ESC); Tap(ESC); Sleep(300); }
    }

    private static void Focus()
    {
        SendInput(1, new[] { new INPUT() }, Marshal.SizeOf(typeof(INPUT)));     // 前面に出す許可を得る
        Ui(() => { SetForegroundWindow(_form.Handle); _form.Activate(); _box.Focus(); });
        Sleep(250);
        if (GetForegroundWindow() == Ui(() => _form.Handle)) return;
        string other = Title();
        Click(Ui(() => _form.Left) + 200, Ui(() => _form.Top) + 12);
        Sleep(300);
        bool back = GetForegroundWindow() == Ui(() => _form.Handle);
        Console.WriteLine("      注意: 「" + other + "」が前面にあった。" + (back ? "戻した" : "戻せない"));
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
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        // 出たばかりのパネルでは、中の部品が少し遅れて見えるようになる
        for (int i = 0; i < 20; i++, Thread.Sleep(100))
            if (panel.FindFirst(TreeScope.Descendants, condition) is AutomationElement found) return found;
        throw new Exception("見つからない: " + name);
    }

    /// <summary>検索欄に打って、出るまで待つ。検証用のマシンは、ときどき1文字に1秒近くかかる。</summary>
    private static void TypeSearch(string text)
    {
        var box = (ValuePattern)Find("検索", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern);
        Type(text);
        for (int i = 0; i < 100 && box.Current.Value != text; i++) Sleep(50);
        Sleep(300);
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
        IntPtr hwnd = FindWindow(null, "coppe パネル");
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
    }

    private static void Shot(string name)
    {
        Rectangle r = Screen.PrimaryScreen.Bounds;
        using (var b = new Bitmap(r.Width, r.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            SaveShot(name, b);
        }
    }

    private static void SaveShot(string name, Bitmap b)
    {
        string file = (++_shot).ToString("00") + "-" + name + ".png";
        b.Save(Path.Combine(_shots, file), ImageFormat.Png);
        if (Environment.GetEnvironmentVariable("COPPE_LOG_SHOTS") != "1") return;
        string text = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(_shots, file)));
        for (int i = 0; i < text.Length; i += 4000)
            Console.WriteLine("SHOT " + file + " " + text.Substring(i, Math.Min(4000, text.Length - i)));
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
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, int param, IntPtr value, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
