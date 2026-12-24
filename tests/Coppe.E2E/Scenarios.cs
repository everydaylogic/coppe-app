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
using Coppe.Core;
using Coppe.Windows;

// 普段の使い方を離れた場面での確認。
internal static partial class Program
{
    private static void RunSuite(string suite)
    {
        Directory.CreateDirectory(_data);
        WriteSettings("");
        switch (suite)
        {
            case "odd": Odd(); break;
            case "trouble": Trouble(); break;
            case "stress": Stress(); break;
            case "apps": Apps(); break;
            case "ime": Ime(); break;
            case "look": Look(); break;
            case "extra": Extra(); break;
            case "read": Read(); break;
            case "fine": Fine(); break;
            case "easy": Easy(); break;
            case "pins": Pins(); break;
            case "mouse": MouseOnly(); break;
            case "lift": Lift(); break;
            case "marks": Marks(); break;
            case "copies": StartCoppe(); Copies(200); CopiesWhileStuck(); break;
            case "password": Password(); break;
            default: throw new ArgumentException("知らない場面: " + suite);
        }
    }

    private static void WriteSettings(string extra)
    {
        File.WriteAllText(Path.Combine(_data, "settings.ini"), "Welcomed=1\r\n" + extra + "\r\n");
    }

    /// <summary>場面ごとに例外を受け止め、残りを続ける。</summary>
    private static void Try(string name, Action act)
    {
        try { act(); }
        catch (Exception e)
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + " の途中で止まった " + Fronts() + "\n      " + e.Message + "\n" + e.StackTrace);
            Shot("stopped");
            foreach (int k in new[] { ALT, CTRL, SHIFT }) Up(k);
            if (PanelVisible()) { Tap(ESC); Tap(ESC); Sleep(300); }
        }
    }

    /// <summary>保存されている履歴を、新しい順に読む。動いている coppe の邪魔をしないよう写しを読む。</summary>
    private static List<Clip> Stored()
    {
        string copy = Path.Combine(Path.GetTempPath(), "coppe-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(copy);
        try
        {
            File.Copy(Path.Combine(_data, "key.dat"), Path.Combine(copy, "key.dat"));
            if (File.Exists(Path.Combine(_data, "history.dat")))
                using (var from = new FileStream(Path.Combine(_data, "history.dat"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var to = File.Create(Path.Combine(copy, "history.dat"))) from.CopyTo(to);
            using (var store = new ClipStore(copy, DataKey.LoadOrCreate(copy, out _))) return store.Clips.Concat(store.Snippets).ToList();
        }
        finally { Directory.Delete(copy, true); }
    }

    private static string Top() => Stored().FirstOrDefault()?.Text;

    private static void Restart()
    {
        if (_coppe != null && !_coppe.HasExited) { _coppe.Kill(); _coppe.WaitForExit(); }
        StartCoppe();
    }

    private static void Pick(int steps, int hold = 600)
    {
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(hold);
        for (int i = 0; i < steps; i++) Tap('V');
        Sleep(80);
        Up(ALT);
    }

    private static void OpenTap()
    {
        Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
    }

    private static void SetData(params object[] formatsAndValues)
    {
        Ui(() =>
        {
            var d = new DataObject();
            for (int i = 0; i < formatsAndValues.Length; i += 2) d.SetData((string)formatsAndValues[i], false, formatsAndValues[i + 1]);
            Clipboard.SetDataObject(d, true, 20, 50);
        });
        Sleep(350);
    }

    private static string Short(string s) => s == null ? "なし" : s.Length > 60 ? s.Substring(0, 60) + "…(" + s.Length + ")" : s;

    /// <summary>画像ファイルを、色を塗った絵で作る。orientation を渡すと、写真の向き（縦に撮った写真など）を書き込む。</summary>
    private static string MakePicture(string path, int width, int height, ImageFormat format, ushort orientation = 0)
    {
        using (var b = new Bitmap(width, height))
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(220, 80, 60));
                g.FillRectangle(Brushes.SteelBlue, 0, 0, width / 3, height / 3);     // 左上に印。向きが分かるように
            }
            if (orientation != 0)
            {
                var item = (PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PropertyItem));
                item.Id = 0x0112; item.Type = 3; item.Len = 2; item.Value = BitConverter.GetBytes(orientation);
                b.SetPropertyItem(item);
            }
            b.Save(path, format);
        }
        return path;
    }

    private static void CopyFiles(params string[] paths)
    {
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths);
        Ui(() => Clipboard.SetFileDropList(list));
        Sleep(1200);
    }

    /// <summary>履歴（ピン留めの組を除く）の中で、何番目か。</summary>
    private static int IndexOf(string text) => Stored().Where(c => !c.IsSnippet).ToList().FindIndex(c => c.Text == text);

    private static void Tab(string name)
    {
        ((SelectionItemPattern)Find(name, ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
    }

    private static void ImageFiles()
    {
        CloseAll();
        string dir = Path.Combine(_data, "画像ファイル");
        Directory.CreateDirectory(dir);
        string png = MakePicture(Path.Combine(dir, "写真 1.png"), 400, 300, ImageFormat.Png);
        string jpg = MakePicture(Path.Combine(dir, "縦の写真.JPG"), 1600, 1200, ImageFormat.Jpeg, 6);
        string broken = Path.Combine(dir, "壊れた.png");
        File.WriteAllText(broken, "これは画像ではない");
        string big = Path.Combine(dir, "大きすぎる.png");
        using (var fs = File.Create(big)) fs.SetLength(21L * 1024 * 1024);

        CopyFiles(jpg);
        CopyFiles(broken);
        CopyFiles(big);
        CopyFiles(png, jpg);
        CopyFiles(png);
        List<Clip> clips = Stored();
        Clip Of(string text) => clips.FirstOrDefault(c => c.Text == text);
        Report("1つだけコピーした画像ファイルは、大きさとサムネイルを持つ", "True 400x300", Of(png)?.IsImageFile + " " + Of(png)?.Width + "x" + Of(png)?.Height);
        Report("縦に撮った写真は、向きを直した大きさになる", "True 1200x1600", Of(jpg)?.IsImageFile + " " + Of(jpg)?.Width + "x" + Of(jpg)?.Height);
        Report("読めない画像ファイルは、ふつうのファイル", "False", Of(broken)?.IsImageFile + "");
        Report("20MB を超える画像ファイルは、ふつうのファイル", "False", Of(big)?.IsImageFile + "");
        Report("2つ以上まとめてコピーしたら、ふつうのファイル", "False", Of(png + "\n" + jpg)?.IsImageFile + "");

        // 画像タブにも、ファイルタブにも出る
        Focus();
        OpenTap(); Sleep(300);
        Tab("画像"); Sleep(500);
        string images = PanelTexts();
        Shot("imagefile-images");
        Report("画像タブに出る（ファイル名と大きさ）", "True True True False", images.Contains("写真 1.png") + " " + images.Contains("400 × 300") + " " + images.Contains("縦の写真.JPG") + " " + images.Contains("壊れた.png"));
        Tab("ファイル"); Sleep(500);
        string files = PanelTexts();
        Shot("imagefile-files");
        Report("ファイルタブにも出る", "True True True", files.Contains("写真 1.png") + " " + files.Contains("壊れた.png") + " " + files.Contains("大きすぎる.png"));
        // 大きく表示すると、元のファイルから大きく見せる
        Tab("すべて"); Sleep(300);
        Tap(0x20); Sleep(1200);
        Shot("imagefile-large");
        Tap(0x20); Sleep(300);
        CloseAll();

        // 貼るときは、ファイルとしても画像としても入れる
        Copy("画像ファイルの後");
        Focus();
        Pick(IndexOf(png)); Sleep(900);
        Report("貼ると、ファイルが入る", png, Ui(() => Clipboard.GetFileDropList().Cast<string>().FirstOrDefault()));
        Report("画像としても入る（PNG のまま）", "400x300 True", Ui(() => (Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height : "なし") + " " + Clipboard.ContainsData("PNG")));
        Copy("写真の後");
        Focus();
        Pick(IndexOf(jpg)); Sleep(1200);
        Report("JPEG は、向きを直したふつうの画像で入る", "1200x1600 False", Ui(() => (Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height : "なし") + " " + Clipboard.ContainsData("PNG")));
        CopyFiles(png);
        Focus();
        Pick(0); Sleep(900);
        Report("画像ファイルをコピーした直後に、そのまま貼っても、画像としても入る", "400x300 1",
            Ui(() => (Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height : "なし") + " " + Clipboard.GetFileDropList().Count));
        Copy("壊れたの後");
        Focus();
        Pick(IndexOf(broken)); Sleep(900);
        Report("読めない画像ファイルは、ファイルだけ入る", "1 False", Ui(() => Clipboard.GetFileDropList().Count + " " + Clipboard.ContainsImage()));

        // デスクトップに貼ると、元のファイルがそのまま入る
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string[] before = Directory.GetFiles(desktop);
        Copy("デスクトップの前");
        Down(0x5B); Tap('D'); Up(0x5B); Sleep(1500);
        Pick(IndexOf(png)); Sleep(2500);
        string placed = Path.Combine(desktop, Path.GetFileName(png));
        string[] added = Directory.GetFiles(desktop).Except(before).ToArray();
        Report("デスクトップには、元のファイルがそのまま1つ入る", "True 1", (File.Exists(placed) && File.ReadAllBytes(placed).SequenceEqual(File.ReadAllBytes(png))) + " " + added.Length);
        Console.WriteLine("      デスクトップに増えた: " + string.Join(" ", added.Select(Path.GetFileName)));
        foreach (string f in added) File.Delete(f);
        Down(0x5B); Tap('D'); Up(0x5B); Sleep(1000);
        Focus();

        // 元のファイルがなくなっていたら、貼らずに知らせる（サムネイルは残る）
        string moved = png + ".moved";
        File.Move(png, moved);
        Copy("消えた後");
        Focus();
        Pick(IndexOf(png)); Sleep(900);
        Report("元がなくなっていたら、クリップボードを変えない", "消えた後", Ui(() => Clipboard.GetText()));
        Focus();
        OpenTap(); Sleep(300);
        Tab("画像"); Sleep(500);
        Report("（元がなくても）画像タブには残る", true, PanelTexts().Contains("写真 1.png"));
        Shot("imagefile-missing");
        Tab("すべて"); Sleep(300);
        CloseAll();
        File.Move(moved, png);
        Copy("画像ファイルの後1"); Copy("画像ファイルの後2");
        Check("その後も普通に使える", "画像ファイルの後1", () => Pick(1));
    }

    private static AutomationElement TryFind(string name, ControlType type, int wait)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var condition = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        for (int waited = 0; ; waited += 100, Thread.Sleep(100))
        {
            if (panel.FindFirst(TreeScope.Descendants, condition) is AutomationElement found) return found;
            if (waited >= wait) return null;
        }
    }

    private static string FieldValue(string name) => ((ValuePattern)Find(name, ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
    private static void SetField(string name, string value) => ((ValuePattern)Find(name, ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);

    /// <summary>左上に青い印がある画像か。回したときの向きを見る。どの角にあるかを返す。</summary>
    private static string MarkCorner(Image image)
    {
        using (var b = new Bitmap(image))
        {
            bool Blue(int x, int y) { Color c = b.GetPixel(x, y); return c.B > 120 && c.R < 120; }
            int w = b.Width - 3, h = b.Height - 3;
            return Blue(2, 2) ? "左上" : Blue(w, 2) ? "右上" : Blue(2, h) ? "左下" : Blue(w, h) ? "右下" : "なし";
        }
    }

    private static void ImageEdit()
    {
        CloseAll();
        string dir = Path.Combine(_data, "画像を直す");
        Directory.CreateDirectory(dir);
        string png = MakePicture(Path.Combine(dir, "直す写真.png"), 400, 300, ImageFormat.Png);
        Ui(() => { using (var b = new Bitmap(png)) Clipboard.SetImage(b); });
        Sleep(1200);

        Focus();
        OpenTap(); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Shot("imageedit-open");
        Report("画像の編集を開くと、回すボタンと大きさが出る", "True True 400 300",
            (Find("右に回す", ControlType.Button) != null) + " " + (Find("大きさ", ControlType.Slider) != null) + " " + FieldValue("幅") + " " + FieldValue("高さ"));
        ((RangeValuePattern)Find("大きさ", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(50); Sleep(300);
        Report("大きさを 50% にすると、幅と高さが半分", "200 150 True", FieldValue("幅") + " " + FieldValue("高さ") + " " + PanelTexts().Contains("50%"));
        SetField("幅", "100"); Sleep(300);
        Report("幅を打つと、高さが縦横の比率どおりに決まる", "75 25%", FieldValue("高さ") + " " + (PanelTexts().Contains("25%") ? "25%" : "?"));
        SetField("高さ", "６０"); Sleep(300);
        Report("全角の数字で高さを打っても、幅が決まる", "80", FieldValue("幅"));
        SetField("幅", "5000"); Sleep(300);
        Report("元より大きくはしない", "300 100%", FieldValue("高さ") + " " + (PanelTexts().Contains("100%") ? "100%" : "?"));
        SetField("幅", "200"); Sleep(300);
        Invoke("右に回す"); Sleep(400);
        Report("右に回すと、幅と高さが入れ替わる", "150 200", FieldValue("幅") + " " + FieldValue("高さ"));
        Shot("imageedit-turned");
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1800);
        Report("貼ると、直した画像が入る（150×200、印が右上）", "150x200 右上",
            Ui(() => Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height + " " + MarkCorner(i) : "なし"));
        List<Clip> clips = Stored();
        Report("元の画像も、一覧に残る", "True True",
            clips.Any(c => c.Kind == ClipKind.Image && c.Width == 400 && c.Height == 300) + " " + clips.Any(c => c.Kind == ClipKind.Image && c.Width == 150 && c.Height == 200));

        // 画像ファイルも直せる。保存は、貼らずに一覧の一番上へ
        CopyFiles(png);
        Focus();
        OpenTap(); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Down(CTRL); Tap(0x25); Up(CTRL); Sleep(400);     // Ctrl+← で左に回す
        Report("Ctrl+← で左に回せる", "300 400", FieldValue("幅") + " " + FieldValue("高さ"));
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(1500);
        clips = Stored();
        Report("画像ファイルを直して保存すると、画像として一番上に入り、ファイルも残る", "Image 300x400 左下 True",
            clips[0].Kind + " " + clips[0].Width + "x" + clips[0].Height + " " + Ui(() => Clipboard.GetImage() is Image i ? MarkCorner(i) : "なし") + " " + clips.Any(c => c.IsImageFile && c.Text == png));
        Report("（保存したら）一覧に戻る", false, TryFind("右に回す", ControlType.Button, 300) != null);
        CloseAll();

        // 何も直さなければ保存できない。直してから Esc なら確かめる
        Focus();
        OpenTap(); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Report("何も直していないときは、保存は押せない", false, Find("保存", ControlType.Button).Current.IsEnabled);
        Invoke("左に回す"); Sleep(300);
        Tap(ESC); Sleep(500);
        Report("直してから戻ろうとすると、確かめる", true, TryFind("保存せずに戻る", ControlType.Button, 1500) != null);
        Shot("imageedit-ask");
        Invoke("保存せずに戻る"); Sleep(500);
        Report("（確かめた後）元の画像は変わらない", "300x400", Stored()[0].Width + "x" + Stored()[0].Height);
        CloseAll();
    }

    /// <summary>登録したものの一覧で、名前が title の1件を選んだところまで。後から入れたものほど下に並ぶ。</summary>
    private static void OpenSnippetTitled(string title)
    {
        int index = Stored().Where(c => c.IsSnippet).ToList().FindIndex(c => c.Title == title);
        if (index < 0) throw new Exception("登録が見つからない: " + title);
        OpenTap();
        Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
        for (int i = 0; i < index; i++) { Tap(DOWN); Sleep(80); }
        Sleep(200);
    }

    private static Clip Snippet(string title) => Stored().FirstOrDefault(c => c.IsSnippet && c.Title == title);

    private static void SnippetNewAndOverwrite()
    {
        CloseAll();
        // ---- 文の登録 ----
        Focus();
        OpenTap();
        Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
        Invoke("追加"); Sleep(500);
        SetField("名前", "あいさつ");
        SetField("内容", "定型文A");
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(600);
        CloseAll();

        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        Shot("snippet-edit-buttons");
        Report("登録したものの編集には、新しく登録・上書き保存・貼り付けが並ぶ", "True True True",
            (TryFind("新しく登録", ControlType.Button, 500) != null) + " " + (TryFind("上書き保存", ControlType.Button, 500) != null) + " " + (TryFind("貼り付け", ControlType.Button, 500) != null));
        Report("何も直していないときは、上書き保存は押せない", false, Find("上書き保存", ControlType.Button).Current.IsEnabled);
        SetField("内容", "定型文B"); Sleep(200);
        Down(CTRL); Down(SHIFT); Tap('S'); Up(SHIFT); Up(CTRL); Sleep(500);
        Shot("snippet-naming");
        Report("名前とカテゴリが元のままなら、名前を確かめる（〜のコピー）", "あいさつのコピー True", FieldValue("名前") + " " + PanelTexts().Contains("名前を確かめてから登録します"));
        Tap(ENTER); Sleep(700);
        Report("Enter で、別の1件として登録し、元は変わらない", "定型文A 定型文B", Snippet("あいさつ")?.Text + " " + Snippet("あいさつのコピー")?.Text);
        CloseAll();

        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        SetField("内容", "定型文C"); Sleep(200);
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(600);
        Report("上書き保存すると、登録が書き換わり、数は増えない", "定型文C 2", Snippet("あいさつ")?.Text + " " + Stored().Count(c => c.IsSnippet && c.Title.StartsWith("あいさつ")));
        CloseAll();

        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        SetField("名前", "あいさつ（夜）"); Sleep(200);
        Invoke("新しく登録"); Sleep(700);
        Report("名前を変えてあれば、確かめずにすぐ登録する", "定型文C あいさつ True",
            Snippet("あいさつ（夜）")?.Text + " " + (Snippet("あいさつ") != null ? "あいさつ" : "なし") + " " + (TryFind("上書き保存", ControlType.Button, 300) == null));
        CloseAll();

        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        Invoke("新しく登録"); Sleep(500);
        Report("「〜のコピー」がもうあれば、番号を付ける", "あいさつのコピー 2", FieldValue("名前"));
        Tap(ESC); Sleep(400);
        Report("名前の確かめで Esc なら、直していた画面に戻り、名前も元に戻る", "あいさつ True", FieldValue("名前") + " " + (TryFind("上書き保存", ControlType.Button, 300) != null));
        Tap(ESC); Sleep(400);
        Report("（何も直していなければ）もう一度 Esc で一覧に戻る", true, TryFind("上書き保存", ControlType.Button, 300) == null);
        CloseAll();

        // 名前を変えても、同じカテゴリにその名前がもうあれば確かめる（番号を付ける）
        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        SetField("名前", "あいさつ（夜）"); Sleep(200);
        Invoke("新しく登録"); Sleep(500);
        Report("付けた名前がもうあれば、番号を付けて確かめる", "あいさつ（夜） 2", FieldValue("名前"));
        Tap(ENTER); Sleep(700);
        Report("（確かめた名前で）登録される", "定型文C", Snippet("あいさつ（夜） 2")?.Text);
        CloseAll();

        OpenSnippetTitled("あいさつのコピー");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        SetField("名前", "あいさつ"); Sleep(200);
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(500);
        Shot("snippet-naming-save");
        Report("上書き保存で、ほかと同じ名前にすると確かめる（ボタンは「保存」）", "あいさつ 2 True",
            FieldValue("名前") + " " + (TryFind("保存", ControlType.Button, 300) != null));
        Tap(ESC); Sleep(400);
        Report("Esc で戻ると、打った名前に戻る", "あいさつ", FieldValue("名前"));
        SetField("名前", "あいさつ（朝）"); Sleep(200);
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(600);
        Report("重ならない名前なら、そのまま上書き保存", "定型文B False", Snippet("あいさつ（朝）")?.Text + " " + (Snippet("あいさつのコピー") != null));
        CloseAll();

        Focus();
        OpenTap();
        Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
        Invoke("追加"); Sleep(500);
        SetField("名前", "あいさつ（朝）");
        SetField("内容", "おはようございます");
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(500);
        Report("初めて登録するときも、名前がもうあれば確かめる", "あいさつ（朝） 2", FieldValue("名前"));
        Tap(ENTER); Sleep(700);
        Report("（確かめた名前で）初めての登録もできる", "おはようございます", Snippet("あいさつ（朝） 2")?.Text);
        CloseAll();

        // ---- 画像の登録 ----
        string dir = Path.Combine(_data, "登録の画像");
        Directory.CreateDirectory(dir);
        string png = MakePicture(Path.Combine(dir, "地図.png"), 400, 300, ImageFormat.Png);
        Ui(() => { using (var b = new Bitmap(png)) Clipboard.SetImage(b); });
        Sleep(1200);
        Focus();
        OpenTap(); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Invoke("右に回す"); Sleep(300);
        Shot("image-edit-register");
        Down(CTRL); Down(SHIFT); Tap('S'); Up(SHIFT); Up(CTRL); Sleep(1500);
        Report("履歴の画像を直して「登録」すると、登録する画面になる", true, PanelTexts().Contains("登録する"));
        SetField("名前", "地図");
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(700);
        Report("直した画像が登録される（300×400）", "Image 300x400", Snippet("地図")?.Kind + " " + Snippet("地図")?.Width + "x" + Snippet("地図")?.Height);
        Report("直した画像は、コピーの一覧にも入る", true, Stored().Any(c => !c.IsSnippet && c.Kind == ClipKind.Image && c.Width == 300 && c.Height == 400));
        CloseAll();

        OpenSnippetTitled("地図");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Report("登録した画像も、回したり大きさを変えたりできる", "True 300 400", (TryFind("右に回す", ControlType.Button, 500) != null) + " " + FieldValue("幅") + " " + FieldValue("高さ"));
        ((RangeValuePattern)Find("大きさ", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(50); Sleep(300);
        Shot("snippet-image-edit");
        Report("小さくすると、上書きで元に戻せないことを知らせる", true, PanelTexts().Contains("上書きすると、元の大きさには戻せません。"));
        Down(CTRL); Down(SHIFT); Tap('S'); Up(SHIFT); Up(CTRL); Sleep(500);
        Report("（画像も）名前が元のままなら、名前を確かめる", "地図のコピー", FieldValue("名前"));
        Tap(ENTER); Sleep(1500);
        Report("小さくした画像を、別の1件として登録し、元は変わらない", "150x200 300x400",
            Snippet("地図のコピー")?.Width + "x" + Snippet("地図のコピー")?.Height + " " + Snippet("地図")?.Width + "x" + Snippet("地図")?.Height);
        CloseAll();

        OpenSnippetTitled("地図");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(700);
        Down(CTRL); Tap(0x25); Up(CTRL); Sleep(300);
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(1500);
        Report("画像を上書き保存すると、登録した画像が置き換わり、数は増えない", "400x300 2",
            Snippet("地図")?.Width + "x" + Snippet("地図")?.Height + " " + Stored().Count(c => c.IsSnippet && c.Title.StartsWith("地図")));
        // 置き換えた画像を貼って、向きを見る
        CloseAll();
        OpenSnippetTitled("地図");
        Tap(ENTER); Sleep(1200);
        Report("（上書きした画像を貼ると）印が左上", "400x300 左上", Ui(() => Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height + " " + MarkCorner(i) : "なし"));
        CloseAll();

        // カテゴリが違えば、同じ名前でも並ぶ所が違うので確かめない
        OpenSnippetTitled("あいさつ");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
        ((ValuePattern)Find("カテゴリ", ControlType.ComboBox).GetCurrentPattern(ValuePattern.Pattern)).SetValue("仕事"); Sleep(200);
        Invoke("新しく登録"); Sleep(700);
        Report("カテゴリが違えば、同じ名前でもすぐ登録する", "仕事 True",
            Stored().FirstOrDefault(c => c.IsSnippet && c.Title == "あいさつ" && c.Folder == "仕事")?.Folder + " " + (TryFind("上書き保存", ControlType.Button, 300) == null));
        CloseAll();
    }

    /// <summary>登録したもの（名前が「並び」で始まるもの）の並び。</summary>
    private static string Order() => string.Join(",", Stored().Where(c => c.IsSnippet && c.Title.StartsWith("並び")).Select(c => c.Title.Substring(2)));

    /// <summary>並びが expected になるまで待って、並びを返す。検証機が遅いと、動かしてから保存されるまでに時間がかかる。</summary>
    private static string OrderSoon(string expected)
    {
        var time = Stopwatch.StartNew();
        while (Order() != expected && time.ElapsedMilliseconds < 3000) Thread.Sleep(50);
        if (time.ElapsedMilliseconds > 100) Console.WriteLine("      並びが変わるまで、さらに " + time.ElapsedMilliseconds + "ms");
        return Order();
    }

    /// <summary>登録したものの行の、左のつまみの真ん中。</summary>
    private static Point GripOf(string title)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        AutomationElement row = panel.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, title), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
            ?? throw new Exception("行がない: " + title);
        AutomationElement grip = row.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "並べ替え"))
            ?? throw new Exception("つまみがない: " + title);
        System.Windows.Rect r = grip.Current.BoundingRectangle;
        return new Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
    }

    private static System.Windows.Rect RowRect(string title)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return panel.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, title), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))).Current.BoundingRectangle;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetCursor();
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern IntPtr LoadCursorOf(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    /// <summary>
    /// パネルが今出しているマウスカーソルの形。試験用のパソコンにはマウスがなく、画面のカーソルは隠れているので、
    /// パネルのスレッドにつないで、そこが持っているカーソルを読む。
    /// </summary>
    private static string CursorName()
    {
        uint mine = GetCurrentThreadId(), panel = GetWindowThreadProcessId(FindWindow(null, "coppe パネル"), IntPtr.Zero);
        if (!AttachThreadInput(mine, panel, true)) return "つなげない";
        IntPtr now = GetCursor();
        AttachThreadInput(mine, panel, false);
        if (now == LoadCursorOf(IntPtr.Zero, (IntPtr)32512)) return "矢印";
        if (now == LoadCursorOf(IntPtr.Zero, (IntPtr)32646)) return "十字の矢印";
        return "ほか " + now;
    }

    private static void SnippetReorder()
    {
        CloseAll();
        foreach (string name in new[] { "A", "B", "C", "D" })
        {
            Focus();
            OpenTap();
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Invoke("追加"); Sleep(500);
            SetField("名前", "並び" + name);
            SetField("内容", "並べ替えの" + name);
            Down(CTRL); Tap('S'); Up(CTRL); Sleep(500);
            CloseAll();
        }
        Report("（はじめは）登録した順", "A,B,C,D", Order());

        // キーボード：Ctrl+↑↓
        OpenSnippetTitled("並びD");
        Down(CTRL); Tap(UP); Up(CTRL); Sleep(400);
        Down(CTRL); Tap(UP); Up(CTRL); Sleep(400);
        Report("Ctrl+↑ で、選んだものが上へ動く", "A,D,B,C", OrderSoon("A,D,B,C"));
        Shot("reorder-keys");
        Down(CTRL); Tap(DOWN); Up(CTRL); Sleep(400);
        Report("Ctrl+↓ で、下へ動く（選んだままついていく）", "A,B,D,C", OrderSoon("A,B,D,C"));
        CloseAll();

        // 右クリックの「上へ」「下へ」。一番上では「上へ」を出さない
        OpenSnippetTitled("並びC");
        Invoke("その他"); Sleep(400);
        InvokeMenu("上へ（Ctrl+↑）"); Sleep(500);
        Report("メニューの「上へ」で動く", "A,B,C,D", OrderSoon("A,B,C,D"));
        CloseAll();

        // ドラッグ：D のつまみをつかんで、A の上へ（D を選んで、4件とも見えるようにしてから）
        OpenSnippetTitled("並びD"); Sleep(300);
        System.Windows.Rect a = RowRect("並びA");
        Point grip = GripOf("並びD");
        // 行の中で少し動かしてから乗せる（開いたときにたまたま下にあるだけでは、形を変えないため）
        SetCursorPos(grip.X + 60, grip.Y); Sleep(80); SetCursorPos(grip.X + 30, grip.Y); Sleep(80); SetCursorPos(grip.X, grip.Y); Sleep(500);
        Shot("reorder-grip");      // マウスを乗せると ⋮⋮ になる
        Report("つまみに乗せても、カーソルはふつうの矢印", "矢印", CursorName());
        Drag(grip, new Point(grip.X, (int)a.Top + 4)); Sleep(300);
        Report("動かしている間は、握った手のカーソル", true, CursorName().StartsWith("ほか"));
        Shot("reorder-drag");
        Drop(); Sleep(600);
        Report("つまみをつかんで、A の上へドラッグすると一番上へ", "D,A,B,C", Order());
        Report("（ドラッグの後も）パネルは開いたまま", true, PanelVisible());

        // 一覧の外で離すと、元に戻す
        grip = GripOf("並びA");
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT panelRect);
        Drag(grip, new Point(panelRect.Right + 80, grip.Y)); Sleep(200);
        Drop(); Sleep(500);
        Report("一覧の外で離すと、動かさない", "D,A,B,C", Order());
        Shot("reorder-outside");
        Console.WriteLine("      外で離した後: 開いている " + PanelVisible() + "、見えている行: " + string.Join(" ", ShownNames()));
        Report("（外で離した後も）パネルは開いたまま", true, PanelVisible());

        // Esc でやめる
        grip = GripOf("並びA");
        System.Windows.Rect c = RowRect("並びC");
        Drag(grip, new Point(grip.X, (int)c.Bottom - 4)); Sleep(200);
        Tap(ESC); Sleep(200);
        Drop(); Sleep(500);
        Report("ドラッグ中に Esc を押すと、動かさない", "D,A,B,C True", Order() + " " + PanelVisible());

        // 一覧の上の端まで持っていって待つと、スクロールして、見えていなかった一番上へ運べる
        AutomationElement list = AutomationElement.FromHandle(FindWindow(null, "coppe パネル")).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        System.Windows.Rect listRect = list.Current.BoundingRectangle;
        Console.WriteLine("      端へ運ぶ前に見えている行: " + string.Join(" ", ShownNames()));
        grip = GripOf("並びC");
        Drag(grip, new Point(grip.X, (int)listRect.Top + 6));
        Sleep(3000);
        Shot("reorder-autoscroll");
        Drop(); Sleep(600);
        int at = Stored().Where(x => x.IsSnippet).ToList().FindIndex(x => x.Title == "並びC");
        Report("一覧の上の端で待つと、スクロールして一番上へ運べる", 0, at);
        Report("（端へ運んだ後の）並び", "C,D,A,B", Order());

        // 後の試験が一番上の登録を使うので、C を一番下へ戻しておく（Ctrl+↓ を続けて押すと、一番下で止まる）
        CloseAll();
        OpenSnippetTitled("並びC");
        int count = Stored().Count(x => x.IsSnippet);
        for (int i = 0; i < count + 2; i++) { Down(CTRL); Tap(DOWN); Up(CTRL); Sleep(150); }
        Sleep(300);
        Report("Ctrl+↓ を続けると一番下で止まる", count - 1, Stored().Where(x => x.IsSnippet).ToList().FindIndex(x => x.Title == "並びC"));

        // 検索中は並べ替えない（Ctrl+↓ はふつうの ↓ と同じ）
        Type("並び"); Sleep(500);
        Down(CTRL); Tap(DOWN); Up(CTRL); Sleep(400);
        Report("検索中は、Ctrl+↓ でも並べ替えない", "D,A,B,C", Order());
        Report("検索中は、つまみが出ない", false, PanelHasName("並べ替え"));
        CloseAll();

        // つまみを押したまま Alt+V で閉じても、次に開いたときの Esc は1回で効く（並べ替えの途中のまま残さない）
        Focus();
        OpenTap();
        Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(500);
        AutomationElement anyGrip = AutomationElement.FromHandle(FindWindow(null, "coppe パネル")).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "並べ替え")).Cast<AutomationElement>().First(g => !g.Current.IsOffscreen);
        System.Windows.Rect gr = anyGrip.Current.BoundingRectangle;
        SetCursorPos((int)(gr.Left + gr.Width / 2), (int)(gr.Top + gr.Height / 2)); Sleep(150);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(200);
        Down(ALT); Tap('V'); Up(ALT); Sleep(700);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero); Sleep(300);
        Report("（つまみを押したまま Alt+V を押すと）パネルは閉じる", false, PanelVisible());
        Focus();
        OpenTap(); Sleep(400);
        Tap(ESC); Sleep(500);
        Report("つまみを押したまま閉じても、次に開いて Esc 1回で閉じる", false, PanelVisible());
        CloseAll();
    }

    private static bool PanelHasName(string name)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name)) != null;
    }

    // ======== 変わったコピー ========

    private static void Odd()
    {
        StartCoppe();
        var texts = new Dictionary<string, string>
        {
            ["絵文字"] = "👨‍👩‍👧‍👦 家族 🇯🇵 𠮷野家 🍞",
            ["改行とタブ"] = "\t先頭タブ\r\n\r\n\r\n空行の後\r\n  字下げ\t途中\r\n",
            ["LFだけの改行"] = "一行目\n二行目\n三行目",
            ["右から左の文字"] = "שלום עולם مرحبا بالعالم 123",
            ["結合文字"] = "が ぎ ぐ é ñ Z͑ͫ̓ͪ̂ͫ̽͏̴̙̤̞͉͚̯̞̠͍A̴̵̜̰͔ͫ͗͢",
            ["HTMLやタグ"] = "<script>alert(1)</script> &amp; {{x}} ${y} %s {0}",
            ["1文字"] = "a",
            ["前後の空白"] = "   両端に空白   ",
            ["ゼロ幅だけ"] = "\u200B\u200B\u2060",
            ["制御文字入り"] = "a\u0001b\u0007c\u001Bd",
            ["片割れのサロゲート"] = "x\uD83Dy",
            ["とても長い1行"] = new string('長', 50000),
        };
        foreach (KeyValuePair<string, string> t in texts)
            Try(t.Key, () =>
            {
                Ui(() => _box.MaxLength = 0);
                Copy("合間"); Copy(t.Value); Copy("別のもの");
                Check("変わった文字を貼れる: " + t.Key, true, () =>
                {
                    Ui(() => _box.Text = "");
                    Pick(1);
                    Sleep(900);
                    string got = Ui(() => Clipboard.GetText());
                    if (got != t.Value) Console.WriteLine("      期待 " + Short(t.Value) + " / 実際 " + Short(got));
                    return got == t.Value;
                });
            });
        Shot2("odd-list");

        Try("長文", () =>
        {
            string big = string.Concat(Enumerable.Range(0, 60000).Select(i => "行" + i + " あいう\r\n"));
            Console.WriteLine("      長文 " + big.Length + "文字");
            Copy(big); Sleep(500); Copy("長文の後");
            var sw = Stopwatch.StartNew();
            Check("80万文字でも固まらず貼れる", true, () =>
            {
                Pick(1);
                for (int i = 0; i < 50 && Ui(() => _box.TextLength) < big.Length; i++) Sleep(100);
                return Ui(() => _box.Text) == big;
            });
            Ui(() => _box.Text = "");
            OpenTap();
            long lag = TypeLag("行59999");
            Console.WriteLine("      長文がある状態で、検索の文字が出そろうまで " + lag + "ms");
            Report("長文があっても、検索が遅れない", true, lag < 700);
            Sleep(300);
            Shot("odd-long-search");
            Tap(ESC); Tap(ESC); Sleep(300);
            Copy(new string('x', 1000001)); Sleep(500);
            Report("100万文字を超えるコピーは記録しない", "長文の後", Top() == big ? "長文" : Short(Top()));
        });

        Try("画像いろいろ", () =>
        {
            void Image(string name, int w, int h, PixelFormat f, string expect)
            {
                Copy("前 " + name);
                Ui(() =>
                {
                    using (var b = new Bitmap(w, h, f))
                    {
                        using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.OrangeRed);
                        Clipboard.SetImage(b);
                    }
                });
                Sleep(1500);
                Clip top = Stored()[0];
                Report("画像を記録できる: " + name, expect, top.Kind == ClipKind.Image ? top.Width + "x" + top.Height : Short(top.Text));
            }
            Image("1ピクセル", 1, 1, PixelFormat.Format32bppArgb, "1x1");
            Image("とても横長", 5000, 2, PixelFormat.Format24bppRgb, "5000x2");
            Image("とても縦長", 2, 5000, PixelFormat.Format24bppRgb, "2x5000");
            Image("8K", 7680, 4320, PixelFormat.Format24bppRgb, "7680x4320");

            // 透明な PNG（ブラウザの「画像をコピー」と同じ形）
            byte[] png;
            using (var b = new Bitmap(120, 80, PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                using (Graphics g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); g.FillEllipse(Brushes.Teal, 10, 10, 60, 60); }
                b.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
            SetData("PNG", new MemoryStream(png), DataFormats.Html, "Version:0.9\r\n<img src='x'>");
            for (int i = 0; i < 50 && Stored()[0].Width != 120; i++) Sleep(100);    // 直前の8K画像の処理を待つ
            Report("透明なPNGを記録できる", "120x80", Stored()[0].Width + "x" + Stored()[0].Height);
            Copy("PNGの後");
            Pick(1); Sleep(900);
            Report("透明なPNGを、透明のまま戻せる", true, Ui(() =>
            {
                if (!(Clipboard.GetDataObject().GetData("PNG") is MemoryStream ms)) return false;
                using (var b = new Bitmap(ms)) return b.GetPixel(0, 0).A == 0 && b.GetPixel(40, 40).A == 255;
            }));

            SetData("PNG", new MemoryStream(new byte[] { 1, 2, 3 }), DataFormats.Bitmap, new Bitmap(33, 44));
            Sleep(800);
            Report("壊れたPNGが付いていても、もう一方の画像を使う", "33x44", Stored()[0].Width + "x" + Stored()[0].Height);
            string log = Path.Combine(_data, "error.log");
            if (File.Exists(log)) { Console.WriteLine("      " + File.ReadAllLines(log)[0]); File.Delete(log); }
        });

        Try("複数の形式", () =>
        {
            SetData(DataFormats.UnicodeText, "A1\tB1\r\nA2\tB2\r\n", DataFormats.Html, "<table>", DataFormats.Bitmap, new Bitmap(50, 20),
                "Csv", new MemoryStream(Encoding.UTF8.GetBytes("A1,B1")));
            Report("表計算のセルは、画像ではなく文字で記録する", "A1\tB1\r\nA2\tB2\r\n", Top());
            SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]), DataFormats.UnicodeText, "記録しない1");
            SetData("Clipboard Viewer Ignore", new MemoryStream(new byte[4]), DataFormats.UnicodeText, "記録しない2");
            Report("「記録しない」の目印を守る", "A1\tB1\r\nA2\tB2\r\n", Top());
            SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[] { 1, 0, 0, 0 }), DataFormats.UnicodeText, "記録してよい");
            Report("「記録してよい」の目印なら記録する", "記録してよい", Top());
            SetData("何かの独自形式", new MemoryStream(new byte[] { 1 }));
            Ui(() => Clipboard.Clear()); Sleep(300);
            Copy("   \r\n  ");
            Report("独自形式、空、空白だけは記録しない", "記録してよい", Top());
        });

        Try("ファイル", () =>
        {
            string dir = Path.Combine(_data, "ファイル 置き場 #1%20&");
            Directory.CreateDirectory(dir);
            var files = new System.Collections.Specialized.StringCollection();
            for (int i = 0; i < 300; i++)
            {
                string f = Path.Combine(dir, "書類 (" + i + ") 👍.txt");
                File.WriteAllText(f, "x");
                files.Add(f);
            }
            Ui(() => Clipboard.SetFileDropList(files)); Sleep(500);
            Copy("ファイルの後");
            Pick(1); Sleep(900);
            Report("300個のファイルを戻せる", 300, Ui(() => Clipboard.GetFileDropList().Count));
            Copy("また後");
            for (int i = 0; i < 299; i++) File.Delete(files[i]);
            Pick(2); Sleep(900);
            Report("消えたファイルは除いて戻す", 1, Ui(() => Clipboard.GetFileDropList().Count));
            File.Delete(files[299]);
            Copy("全部消した後");
            Pick(3); Sleep(900);
            Report("全部消えていたら、クリップボードを変えない", "全部消した後", Ui(() => Clipboard.GetText()));
            Check("その後も普通に使える", "また後", () => Pick(1));
        });
    }

    private static void Shot2(string name)
    {
        OpenTap(); Shot(name); Tap(ESC); Sleep(300);
    }

    /// <summary>coppe の画面が応答するまでの時間。</summary>
    private static long Responds()
    {
        var sw = Stopwatch.StartNew();
        SendMessageTimeout(FindWindow(null, "coppe パネル"), 0, IntPtr.Zero, IntPtr.Zero, 0, 15000, out _);
        return sw.ElapsedMilliseconds;
    }

    /// <summary>検索欄に打ち終えてから、その文字が全部表示されるまでの時間。</summary>
    private static long TypeLag(string text)
    {
        AutomationElement box = Find("検索", ControlType.Edit);
        foreach (char c in text) { Send(0, c, 4); Send(0, c, 4 | 2); }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 15000 && ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value != text) Thread.Sleep(5);
        return sw.ElapsedMilliseconds;
    }

    // ======== 困った状況 ========

    private static void Trouble()
    {
        StartCoppe();

        Try("クリップボードの取り合い", () =>
        {
            Copy("取り合いの前");
            OpenTap(); Sleep(500); Tap(ESC); Sleep(400);    // 最初の1回だけは、準備で少し遅い
            Hog(2500, () =>
            {
                Sleep(150);
                // 他のアプリが使っている最中に開く
                var sw = Stopwatch.StartNew();
                Down(ALT); Tap('V');
                WaitPanel(true);
                long open = sw.ElapsedMilliseconds;
                Sleep(300);
                long respond = Responds();
                Console.WriteLine("      取り合い中に開くまで " + open + "ms、応答 " + respond + "ms");
                Report("他のアプリがクリップボードを使っていても固まらない", true, open < 1000 && respond < 300);
                Tap(ESC); Up(ALT);
            });
            Sleep(1500);
            // コピーの直後に、別のアプリがしばらくつかんで離さない
            Ui(() => Clipboard.SetDataObject("つかまれたコピー", true, 10, 50));
            Hog(1500, () =>
            {
                Sleep(300);
                long worst = 0;
                for (int i = 0; i < 10; i++) { worst = Math.Max(worst, Responds()); Sleep(80); }
                Console.WriteLine("      読み取り待ちの間の応答 最悪 " + worst + "ms");
                Report("読み取りを待つ間も固まらない", true, worst < 300);
            });
            Sleep(1500);
            Report("つかまれていたコピーも、後から記録する", "つかまれたコピー", Top());

            // Windows の履歴機能や Qt のアプリのように、変わったと知るとすぐ読みに来るものがいても貼れること
            Snoop(4, () =>
            {
                Copy("のぞき見1"); Copy("のぞき見2");
                long pasted = 0;
                Ui(() => { _box.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.V) pasted = _snoopClock.ElapsedMilliseconds; }; });
                const int rounds = 60;
                // 貼れなかったときを2つに分ける。
                // ・coppe が防げたもの：Ctrl+V を送った時に、ほかのアプリがもう開いていた（送る前に確かめれば待てた）。Ctrl+V が届かなかったときも
                // ・防げないもの：Ctrl+V を送った後、貼り付け先が読むまでの数 ms に、ほかのアプリが割り込んだ
                int avoidable = 0, unavoidable = 0; long slowest = 0;
                for (int i = 0; i < rounds; i++)
                {
                    Focus(); Ui(() => _box.Text = "");
                    Down(ALT); Tap('V'); WaitPanel(true); Sleep(450); Tap('V'); Sleep(60);
                    lock (_snoops) _snoops.Clear();
                    pasted = 0;
                    long up = _snoopClock.ElapsedMilliseconds;
                    Up(ALT);
                    var time = Stopwatch.StartNew();
                    while (time.ElapsedMilliseconds < 2500 && !Ui(() => _box.Text).StartsWith("のぞき見")) Sleep(10);
                    if (time.ElapsedMilliseconds >= 2500)
                    {
                        string[] reads;
                        lock (_snoops) reads = _snoops.ToArray();
                        long at = pasted;
                        // 記録は「知った時刻/開いた時刻-閉じた時刻」
                        bool held = reads.Any(r =>
                        {
                            string[] t = r.TrimEnd('x').Split('/', '-');
                            return t.Length == 3 && long.Parse(t[1]) < at && long.Parse(t[2]) >= at;
                        });
                        bool ours = at == 0 || held;
                        if (ours) avoidable++; else unavoidable++;
                        Console.WriteLine("      貼れない（" + (ours ? "coppe が防げた" : "防げない") + "）: 離した" + up + " Ctrl+V" + at + " 読んだ " + string.Join(" ", reads) + " 中身 " + Ui(() => Clipboard.GetText()) + " パネル " + PanelVisible());
                    }
                    else slowest = Math.Max(slowest, time.ElapsedMilliseconds);
                }
                Console.WriteLine("      すぐ読みに来るアプリがいるとき: 貼れない " + (avoidable + unavoidable) + "/" + rounds +
                    "（coppe が防げた " + avoidable + "、防げない " + unavoidable + "） 一番遅い " + slowest + "ms");
                // 4つが毎回一斉に読むのは極端な条件。Ctrl+V を送った後の割り込みは coppe では防げないので、2回までは許す。
                // Ctrl+V を送った時にもう開いていたものは、送る前に待てば防げるので、1回も許さない
                Report("すぐ読みに来るアプリがいても、遅れずに貼れる", true, avoidable == 0 && unavoidable <= 2 && slowest < 600);
            });

            Copy("貼る前"); Copy("最後");
            Check("貼り付ける瞬間に使われていても、少し待って貼る", "貼る前", () =>
            {
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Tap('V'); Sleep(100);
                Hog(700, () => { Up(ALT); Sleep(900); });
                Sleep(800);
            });
        });

        Try("貼り付け先がなくなる", () =>
        {
            Copy("行き先なし1"); Copy("行き先なし2");
            using (Process p = Process.Start("notepad.exe"))
            {
                Sleep(2500);
                Down(ALT); Tap('V'); Up(ALT); WaitPanel(true); Sleep(500);
                foreach (Process n in Process.GetProcessesByName("notepad")) using (n) n.Kill();
                Sleep(500);
                if (PanelVisible()) { Tap(DOWN); Tap(ENTER); }
                Sleep(1000);
                Report("貼り付け先が閉じても、クリップボードには入る", "行き先なし1", Ui(() => Clipboard.GetText()));
            }
            Report("パネルが残らない", false, PanelVisible());
        });

        Try("coppe が固まっている間に離す", () =>
        {
            Copy("勝手に貼られた");
            // Windows は、フックがすぐに答えないと知らせを飛ばす。その状態を、coppe を一時停止して作る
            string Freeze(int hold)
            {
                Focus(); Ui(() => _box.Text = "");
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(hold);
                NtSuspendProcess(_coppe.Handle);
                try { Up(ALT); Sleep(1300); } finally { NtResumeProcess(_coppe.Handle); }
                Sleep(1200);
                string result = Ui(() => _box.Text) + " " + PanelVisible();
                CloseAll();
                return result;
            }
            for (int i = 0; i < 5; i++) Report("短く押しただけなら、貼り付けずに開く（" + i + "）", " True", Freeze(i * 20));
            for (int i = 0; i < 3; i++) Report("長く押していたなら、貼り付ける（" + i + "）", "勝手に貼られた False", Freeze(900));
            Check("その後も、ふつうに使える", "勝手に貼られた", () => Pick(0));
            Report("キーが残らない", "", StuckKeys());
        });

        Try("デスクトップ", () =>
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string file = Path.Combine(_data, "coppe見本.txt"), copied = Path.Combine(desktop, "coppe見本.txt");
            File.WriteAllText(file, "x");
            Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { file })); Sleep(400);
            Copy("文字");
            Down(0x5B); Tap('D'); Up(0x5B); Sleep(1500);
            Pick(1); Sleep(2500);
            Report("デスクトップにファイルを貼れる", true, File.Exists(copied));
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(600); Shot("desktop"); Up(ALT); Sleep(600);
            Report("デスクトップで文字を選ぶと、コピーだけする", "文字", Ui(() => Clipboard.GetText()));
            File.Delete(copied);
            Down(0x5B); Tap('D'); Up(0x5B); Sleep(1000);
            Focus();
        });

        Try("画像ファイル", ImageFiles);
        Try("画像を直す", ImageEdit);

        Try("エクスプローラーの再起動", () =>
        {
            foreach (Process p in Process.GetProcessesByName("explorer")) using (p) p.Kill();
            Sleep(3000);
            if (Process.GetProcessesByName("explorer").Length == 0) Process.Start("explorer.exe");
            Sleep(6000);
            Report("エクスプローラーが落ちても、常駐アイコンが戻る", true, TrayExists());
            Focus();
            Copy("再起動後のコピー1"); Copy("再起動後のコピー2");
            Check("その後も使える", "再起動後のコピー1", () => Pick(1));
        });

        Try("二重起動", () =>
        {
            Process second = Process.Start(new ProcessStartInfo(_exe, "--data \"" + _data + "\"") { UseShellExecute = false });
            Report("2つ目はすぐ終わる", true, second.WaitForExit(5000));
            Sleep(800);
            Report("2つ目を開くと、パネルが出る", true, PanelVisible());
            Tap(ESC); Sleep(300);
        });

        foreach (string combo in new[] { "Modifiers=3\r\nKey=B", "Modifiers=6\r\nKey=V", "Modifiers=5\r\nKey=C", "Modifiers=1\r\nKey=E" })
            Try("呼び出しキー " + combo, () =>
            {
                WriteSettings(combo);
                Restart();
                Copy("キー1"); Copy("キー2"); Copy("キー3");
                int mods = combo[10] - '0';
                int key = combo[combo.Length - 1];
                var held = new List<int>();
                if ((mods & 2) != 0) held.Add(CTRL);
                if ((mods & 1) != 0) held.Add(ALT);
                if ((mods & 4) != 0) held.Add(SHIFT);
                string name = combo.Replace("\r\n", " ");
                Check("呼び出しキーを変えても貼れる " + name, "キー2", () =>
                {
                    foreach (int k in held) Down(k);
                    Tap(key); WaitPanel(true); Sleep(600); Tap(key); Sleep(100);
                    foreach (int k in held) Up(k);
                });
                Check("短押しと検索 " + name, "キー1", () =>
                {
                    foreach (int k in held) Down(k);
                    Tap(key);
                    foreach (int k in held) Up(k);
                    WaitPanel(true); Sleep(600); Type("キー1"); Sleep(200); Tap(ENTER);
                });
                if ((mods & 4) != 0)
                {
                    Check("Shift を含む呼び出しキーでも、押したまま Enter でふつうに貼る " + name, "キー2", () =>
                    {
                        foreach (int k in held) Down(k);
                        Tap(key); WaitPanel(true); Sleep(600); Tap(key); Sleep(150); Tap(ENTER); Sleep(300);
                        foreach (int k in held) Up(k);
                        Sleep(300);
                    });
                    Report("（貼った後）パネルは閉じている " + name, false, PanelVisible());
                    CloseAll();
                }
                Report("修飾キーが押されたままにならない " + name, "", StuckKeys());
            });

        Try("呼び出しキーが取られている", () =>
        {
            WriteSettings("");
            _coppe.Kill(); _coppe.WaitForExit();
            Ui(() => RegisterHotKey(_form.Handle, 77, 1, 'V'));
            StartCoppe();
            Report("Alt+Vを他のアプリが使っていても起動する", false, _coppe.HasExited);
            Shot("hotkey-taken");
            PostMessage(FindWindow(null, "coppe"), 0x8001, IntPtr.Zero, (IntPtr)0x0202); Sleep(800);
            Report("それでもアイコンからは開ける", true, PanelVisible());
            Tap(ESC); Sleep(200);
            Ui(() => UnregisterHotKey(_form.Handle, 77));
        });

        Try("壊れたファイル", () =>
        {
            Restart();
            Copy("壊れる前1"); Copy("壊れる前2");
            _coppe.Kill(); _coppe.WaitForExit();
            File.WriteAllBytes(Path.Combine(_data, "settings.ini"), new byte[] { 0xFF, 0xFE, 0, 1, 2, 0xD8, 61, 61 });
            using (var f = new FileStream(Path.Combine(_data, "history.dat"), FileMode.Append)) f.Write(new byte[] { 9, 9, 9, 9, 9, 9 }, 0, 6);
            StartCoppe();
            Tap(ESC); Sleep(300);
            Report("設定と履歴の端が壊れても起動し、履歴が残る", "壊れる前2", Top());
            _coppe.Kill(); _coppe.WaitForExit();
            File.WriteAllBytes(Path.Combine(_data, "key.dat"), new byte[200]);
            StartCoppe();
            Tap(ESC); Sleep(300);
            Report("鍵が壊れても起動する", false, _coppe.HasExited);
            Report("前のデータは消さずに取っておく", 1, Directory.GetDirectories(_data, "old-*").Length);
            Copy("新しい鍵1"); Copy("新しい鍵2");
            Check("その後も使える（鍵の作り直し後）", "新しい鍵1", () => Pick(1));
            string log = Path.Combine(_data, "error.log");
            if (File.Exists(log)) { Console.WriteLine("      記録されたエラー: " + File.ReadAllLines(log)[0]); File.Delete(log); }
        });

        Try("離した知らせを受け取り損ねる", () =>
        {
            // パソコンが一瞬重くなると、キーを離した知らせが coppe に届かないことがある。
            // その後すぐに呼び出しても、開けること
            Copy("損ねる1"); Copy("損ねる2");
            int opened = 0;
            for (int i = 0; i < 5; i++)
            {
                Focus();
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Down('V'); Sleep(50); Up(ALT);    // V を離さないまま
                Sleep(300);
                Down(ALT); Down('V');
                for (int w = 0; w < 100 && !PanelVisible(); w++) Sleep(10);
                if (PanelVisible()) opened++;
                Up('V'); Tap(ESC); Up(ALT); Sleep(1500);
            }
            Report("キーを離した知らせが抜けても、次の呼び出しで開く", 5, opened);
            Report("その後もキーが残らない", "", StuckKeys());
            Ui(() => _box.Text = "");
        });

        Try("重い間に短く押す", TapWhileBusy);

        Try("画面の端", () =>
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            foreach (Point p in new[] { new Point(0, 0), new Point(area.Right - 300, 0), new Point(0, area.Bottom - 160), new Point(area.Right - 300, area.Bottom - 160), new Point(200, area.Height / 2 - 80) })
            {
                Ui(() => { _form.Location = p; _form.Size = new Size(300, 160); });
                Copy("端");
                Focus();
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500);
                GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
                Point caret = Ui(() => _box.PointToScreen(Point.Empty));
                bool inside = r.Left >= area.Left && r.Top >= area.Top && r.Right <= area.Right && r.Bottom <= area.Bottom;
                bool covers = caret.X + 4 >= r.Left && caret.X + 4 <= r.Right && caret.Y + 10 >= r.Top && caret.Y + 10 <= r.Bottom;
                Report("画面の端でもはみ出さず、書いている所を隠さない " + p, "True False", inside + " " + covers);
                Tap(ESC); Up(ALT); Sleep(300);
            }
            Ui(() => { _form.Location = new Point(40, 30); _form.Size = new Size(620, 260); });
        });

        Try("出す場所", () =>
        {
            Copy("場所1"); Copy("場所2");
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Func<string> where = () =>
            {
                Ui(() => _box.Text = "");
                Focus();
                SetCursorPos(500, 150);
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(400);
                GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
                Tap(ESC); Up(ALT); Sleep(300);
                return r.Left + "," + r.Top;
            };
            string auto = where();
            Report("自動では、文字カーソルの近く", true, Math.Abs(int.Parse(auto.Split(',')[0]) - _form.Left) < 60);
            foreach (string[] choice in new[] { new[] { "マウスの近く", "500,156" },
                new[] { "画面の中央", (area.Left + (area.Width - 440) / 2) + "," + (area.Top + (area.Height - 470) / 2) }, new[] { "自動（文字カーソルの近く）", auto } })
            {
                // 設定の画面から変える。coppe を開き直さなくても効くこと
                OpenTap(); Sleep(300);
                Invoke("設定");
                IntPtr window = IntPtr.Zero;
                for (int i = 0; i < 50 && (window = FindWindow(null, "coppe の設定")) == IntPtr.Zero; i++) Sleep(100);
                Sleep(600);
                AutomationElement settings = AutomationElement.FromHandle(window);
                AutomationElement box = settings.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "パネルを出す場所"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox)));
                ((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                Sleep(400);
                Shot("position-" + choice[1].Replace(',', '-'));
                string[] names = { "自動（文字カーソルの近く）", "マウスの近く", "画面の中央" };
                AutomationElementCollection options = box.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                ((SelectionItemPattern)options[Array.IndexOf(names, choice[0])].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                ((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
                Sleep(200);
                ((InvokePattern)settings.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "保存"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                Sleep(700);
                Report("保存すると、一覧に戻る（" + choice[0] + "）", true, PanelVisible());
                CloseAll();
                Report("出す場所を変えられる: " + choice[0], choice[1], where());
            }
            SetCursorPos(500, 700);
            Check("出す場所を変えた後も貼れる", "場所1", () => Pick(1));
        });
    }

    private static string StuckKeys()
    {
        Sleep(150);
        return string.Join(",", new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x56 }.Where(k => (GetAsyncKeyState(k) & 0x8000) != 0).Select(k => k.ToString("X")));
    }

    private static bool TrayExists()
    {
        var id = new NOTIFYICONIDENTIFIER { hWnd = FindWindow(null, "coppe"), uID = 1 };
        id.cbSize = Marshal.SizeOf(id);
        return Shell_NotifyIconGetRect(ref id, out _) == 0;
    }

    /// <summary>別のスレッドがクリップボードをつかんだままにする間に act を行う。</summary>
    private static void Hog(int ms, Action act)
    {
        var ready = new ManualResetEvent(false);
        var t = new Thread(() =>
        {
            for (int i = 0; i < 200 && !OpenClipboard(IntPtr.Zero); i++) Thread.Sleep(5);
            ready.Set();
            Thread.Sleep(ms);
            CloseClipboard();
        });
        t.Start();
        ready.WaitOne();
        act();
        t.Join();
    }

    private static readonly Stopwatch _snoopClock = Stopwatch.StartNew();
    private static readonly List<string> _snoops = new List<string>();
    private sealed class SnoopWindow : NativeWindow
    {
        public SnoopWindow() { CreateHandle(new CreateParams()); AddClipboardFormatListener(Handle); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x031D)
            {
                long t0 = _snoopClock.ElapsedMilliseconds;
                bool got = false;
                for (int i = 0; i < 50 && !(got = OpenClipboard(Handle)); i++) Thread.Sleep(1);
                long t1 = _snoopClock.ElapsedMilliseconds;
                if (got) { GetClipboardData(13); Thread.Sleep(2); CloseClipboard(); }
                lock (_snoops) _snoops.Add(t0 + "/" + t1 + "-" + _snoopClock.ElapsedMilliseconds + (got ? "" : "x"));
            }
            base.WndProc(ref m);
        }
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetOpenClipboardWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    /// <summary>クリップボードが変わるたびにすぐ読みに来るものを、count 個動かしながら act を行う。</summary>
    private static void Snoop(int count, Action act)
    {
        var threads = new List<Thread>();
        var contexts = new List<ApplicationContext>();
        for (int n = 0; n < count; n++)
        {
            var context = new ApplicationContext();
            var t = new Thread(() => { var w = new SnoopWindow(); Application.Run(context); w.DestroyHandle(); }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            threads.Add(t); contexts.Add(context);
        }
        Sleep(500);
        try { act(); }
        finally { foreach (ApplicationContext c in contexts) c.ExitThread(); Sleep(200); }
    }

    private static void CopyHard(object data)
    {
        // 読みに来るアプリが多いと、コピーする側も失敗することがある。確かめたいのは coppe なので、できるまで試す
        if (data is string text)
        {
            // WinForms は2回に分けて書くので、その間に読まれるとお互いに待ち合って失敗する。一度に書く
            var sw = Stopwatch.StartNew();
            while (!OpenClipboard(IntPtr.Zero))
            {
                if (sw.ElapsedMilliseconds > 5000)
                {
                    GetWindowThreadProcessId(GetOpenClipboardWindow(), out uint pid);
                    throw new Exception("クリップボードが空かない。つかんでいるのは " + (pid == 0 ? "不明" : Process.GetProcessById((int)pid).ProcessName));
                }
                Thread.Sleep(1);
            }
            EmptyClipboard();
            SetClipboardData(13, Marshal.StringToHGlobalUni(text));
            CloseClipboard();
        }
        else
            Ui(() =>
            {
                for (int i = 0; ; i++)
                    try { Clipboard.SetDataObject(data, true, 50, 10); return; }
                    catch (ExternalException) when (i < 5)
                    {
                        GetWindowThreadProcessId(GetOpenClipboardWindow(), out uint pid);
                        Console.WriteLine("      コピーする側が失敗。つかんでいるのは " + (pid == 0 ? "なし" : Process.GetProcessById((int)pid).ProcessName));
                    }
            });
        Sleep(250);
    }

    /// <summary>続けてコピーしたものが、1件も抜けずに記録されること。ほかのアプリが同じ瞬間に読んでいても。</summary>
    private static void Copies(int count)
    {
        Try("続けてコピー", () =>
        {
            Copy("準備"); Sleep(1500);
            for (int apps = 0; apps <= 4; apps += 2)
            {
                string mark = apps + "個の";
                int lost = 0;
                Snoop(apps, () =>
                {
                    for (int i = 0; i < count; i++) CopyHard(mark + i);
                    Sleep(1500);
                    var stored = new HashSet<string>(Stored().Select(c => c.Text));
                    string[] missing = Enumerable.Range(0, count).Select(i => mark + i).Where(t => !stored.Contains(t)).ToArray();
                    lost = missing.Length;
                    Console.WriteLine("      すぐ読みに来るアプリが" + apps + "個: 抜けた " + lost + "/" + count + " " + string.Join(" ", missing.Take(8)));
                });
                Report("続けてコピーしても抜けない（読みに来るアプリ " + apps + "個）", 0, lost);
            }
            int images = Stored().Count(c => c.Kind == ClipKind.Image), lostFiles = 0;
            Snoop(4, () =>
            {
                for (int i = 0; i < count / 8; i++)
                {
                    int n = i;
                    using (var b = new System.Drawing.Bitmap(60 + n, 40)) CopyHard(b);
                    Sleep(250);
                }
                Sleep(1500);
                Report("画像も抜けない", count / 8, Stored().Count(c => c.Kind == ClipKind.Image) - images);
                var files = new List<string>();
                for (int i = 0; i < count / 8; i++)
                {
                    string file = Path.Combine(Path.GetTempPath(), "coppe-copies-" + i + ".txt");
                    File.WriteAllText(file, "x");
                    files.Add(file);
                    CopyHard(new DataObject(DataFormats.FileDrop, new[] { file }));
                }
                Sleep(1500);
                var stored = new HashSet<string>(Stored().Where(c => c.Kind == ClipKind.Files).Select(c => c.Text));
                lostFiles = files.Count(f => !stored.Contains(f));
                foreach (string f in files) File.Delete(f);
                Report("ファイルも抜けない", 0, lostFiles);
            });
        });
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);

    /// <summary>coppe の画面を動かしている所だけを止めている間に、act を行う。ディスクが待たされたときと同じように、画面が固まる。</summary>
    private static void WithUiStopped(Action act)
    {
        IntPtr thread = OpenThread(2, false, GetWindowThreadProcessId(FindWindow(null, "coppe パネル"), out _));     // THREAD_SUSPEND_RESUME
        if (thread == IntPtr.Zero || SuspendThread(thread) == uint.MaxValue) throw new Exception("coppe の画面を止められない");
        try { act(); }
        finally { ResumeThread(thread); CloseHandle(thread); }
    }

    private static void CopyPicture(int width, int height, bool noise)
    {
        using (var b = new System.Drawing.Bitmap(width, height))
        {
            if (noise)      // 縮みにくい絵にして、保存の準備に時間がかかるようにする
            {
                BitmapData data = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                var bytes = new byte[data.Stride * height];
                new Random(1).NextBytes(bytes);
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                b.UnlockBits(data);
            }
            CopyHard(b);
        }
    }

    private static int Pictures() => Stored().Count(c => c.Kind == ClipKind.Image && !c.IsSnippet);

    /// <summary>coppe の画面が固まっている間や、保存の途中に、コピー、すべて消す、終了が重なったとき。</summary>
    private static void CopiesWhileStuck()
    {
        Try("画面が固まっている間のコピー", () =>
        {
            Copy("固まる前"); Sleep(1000);
            int pictures = Pictures();
            WithUiStopped(() =>
            {
                for (int i = 0; i < 6; i++) CopyHard("固まっている間" + i);
                CopyPicture(77, 33, false); Sleep(250);
                for (int i = 6; i < 12; i++) CopyHard("固まっている間" + i);
            });
            Sleep(2000);
            List<Clip> stored = Stored();
            Report("画面が固まっている間のコピーも、全部コピーした順で残る",
                string.Join(",", Enumerable.Range(0, 12).Select(i => 11 - i)),
                string.Join(",", stored.Where(c => c.Text.StartsWith("固まっている間")).Select(c => c.Text.Substring(7))));
            Report("画面が固まっている間の画像も残る", 1, Pictures() - pictures);
            List<Clip> order = stored.Where(c => c.Text.StartsWith("固まっている間") || c.Kind == ClipKind.Image).ToList();
            Report("画像も、コピーした順の所に入る", 6, order.FindIndex(c => c.Kind == ClipKind.Image));
        });

        Try("固まりが解けた直後に開く", () =>
        {
            Focus();
            Check("固まっている間にコピーしてすぐ開いても、最新が貼れる", "固まりの最後", () =>
            {
                CopyHard("固まりの前");      // クリップボードの持ち主を、coppe でなくしておく（止めている間は返事ができない）
                WithUiStopped(() => { CopyHard("固まりの途中"); CopyHard("固まりの最後"); });
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(700); Up(ALT);
            });
        });

        Try("保存できない間のコピー", () =>
        {
            int pictures = Pictures();
            string images = Path.Combine(_data, "images"), away = images + "-よけた";
            Directory.Move(images, away);
            try { CopyPicture(91, 41, false); Sleep(900); }
            finally { Directory.Move(away, images); }
            Sleep(2500);
            Report("一時的に保存できなくても、やり直して残る", 1, Pictures() - pictures);
        });

        Try("画像を保存する前にすべて消す", () =>
        {
            IntPtr settings = OpenSettingsWindow();
            Press(settings, "履歴をすべて消す");
            CopyPicture(5000, 4000, true);
            int before = Pictures();
            Press(settings, "すべて消す");
            int just = Pictures();
            Sleep(6000);
            Console.WriteLine("      消す前 " + before + " 直後 " + just);
            Report("保存の準備をしていた画像が、消した後に戻ってこない", 0, Pictures());
            Press(settings, "戻る"); Sleep(500); CloseAll();
            CopyPicture(55, 44, false); Copy("消した後のコピー"); Sleep(1000);
            Report("消した後のコピーは残る", "1 消した後のコピー", Pictures() + " " + Top());
        });

        Try("コピーした直後に終わる", () =>
        {
            CopyHard("終わる前"); Sleep(500);
            // インストーラーが coppe を終わらせるときと同じ知らせ（App.Main と合わせる）
            uint quit = RegisterWindowMessage("coppe-" + ClipStore.HashBytes(Encoding.UTF8.GetBytes(Path.GetFullPath(_data).ToUpperInvariant())).Replace('\\', '_').Replace('/', '_') + "-quit");
            while (!OpenClipboard(IntPtr.Zero)) Thread.Sleep(1);
            EmptyClipboard();
            SetClipboardData(13, Marshal.StringToHGlobalUni("終わる直前"));
            CloseClipboard();
            PostMessage((IntPtr)0xFFFF, quit, IntPtr.Zero, IntPtr.Zero);
            var time = Stopwatch.StartNew();
            bool ended = _coppe.WaitForExit(4000);
            Console.WriteLine("      終わるまで " + time.ElapsedMilliseconds + "ms");
            Report("コピーした直後に終わっても、残ってから終わる", "True 終わる直前", ended + " " + Top());
            StartCoppe();
        });
    }

    // ======== 連打、無茶な操作、長時間 ========

    /// <summary>
    /// coppe が止まっていないかを、裏でずっと見張る。止まったときは、マシン全体が止まったのかどうかも分かるようにする。
    /// </summary>
    private static void WatchStalls()
    {
        new Thread(() =>
        {
            while (true)
            {
                var sw = Stopwatch.StartNew();
                Thread.Sleep(10);
                if (sw.ElapsedMilliseconds > 250) Console.WriteLine("      [マシンが止まった " + sw.ElapsedMilliseconds + "ms " + DateTime.Now.ToString("HH:mm:ss.fff") + "]");
            }
        }) { IsBackground = true, Priority = ThreadPriority.Normal }.Start();
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(20);
                if (_coppe == null || _coppe.HasExited) continue;
                long ms = Responds();
                if (ms > 250) Console.WriteLine("      [coppe が止まった " + ms + "ms " + DateTime.Now.ToString("HH:mm:ss.fff") + "]");
            }
        }) { IsBackground = true }.Start();
    }

    /// <summary>中身を渡すのに時間がかかるアプリのまね。</summary>
    private sealed class SlowData : DataObject
    {
        public SlowData(string text) { SetData(DataFormats.UnicodeText, text); }
        public override object GetData(string format, bool autoConvert) { Thread.Sleep(700); return base.GetData(format, autoConvert); }
    }

    /// <summary>コピー元の返事が遅くて coppe が待っている間に短く押しても、貼り付けずに開くこと。</summary>
    private static void TapWhileBusy()
    {
        int opened = 0, pasted = 0;
        string detail = "";
        for (int i = 0; i < 10; i++)
        {
            Copy("重い時の目印");
            Focus();
            Ui(() => _box.Text = "");
            string text = "遅いアプリのコピー" + i;
            Ui(() => Clipboard.SetDataObject(new SlowData(text), false));
            Down(ALT); Down('V'); Up('V'); Up(ALT);
            for (int w = 0; w < 500 && !PanelVisible(); w++) Sleep(10);
            Sleep(1500);
            bool open = PanelVisible();
            if (open) opened++;
            if (Ui(() => _box.TextLength) > 0) pasted++;
            detail += open ? "開 " : "閉 ";
            for (int e = 0; e < 4 && PanelVisible(); e++) { Tap(ESC); Sleep(250); }
            Sleep(1500);
        }
        Console.WriteLine("      重い間に短く押す: " + detail);
        Report("coppe が重い間に短く押しても、貼り付けずに開く", "10 0", opened + " " + pasted);
    }

    private static void Stress()
    {
        StartCoppe();
        WatchStalls();

        Try("連続コピー", () =>
        {
            Copy("最初の1件だけは、準備で少し遅い"); Sleep(1000);
            for (int i = 0; i < 300; i++)
            {
                int n = i;
                Ui(() => Clipboard.SetDataObject("連続 " + n, true, 20, 20));
                Sleep(150);
            }
            Sleep(800);
            List<string> got = Stored().Select(c => c.Text).Where(t => t.StartsWith("連続")).ToList();
            string[] lost = Enumerable.Range(0, 300).Select(i => "連続 " + i).Except(got).ToArray();
            Console.WriteLine("      取りこぼし: " + string.Join(",", lost));
            Report("0.15秒ごとに300回コピーしても、取りこぼさない", true, lost.Length == 0);
            Report("順番も正しい", true, got.SequenceEqual(got.OrderByDescending(t => int.Parse(t.Substring(3)))));
        });

        Try("突然の終了", () =>
        {
            var rng = new Random(5);
            int lost = 0;
            for (int round = 0; round < 6; round++)
            {
                for (int i = 0; i < 5; i++) Copy("終了 " + round + "-" + i);
                Ui(() => Clipboard.SetDataObject("ぎりぎり " + round, true, 20, 20));
                Sleep(rng.Next(0, 120));
                _coppe.Kill(); _coppe.WaitForExit();
                StartCoppe();
                HashSet<string> texts = new HashSet<string>(Stored().Select(c => c.Text));
                for (int i = 0; i < 5; i++) if (!texts.Contains("終了 " + round + "-" + i)) lost++;
            }
            Report("突然終了しても、記録済みのものは失わない", 0, lost);
            Report("壊れたファイルの控えができない", 0, Directory.GetFiles(_data, "*.broken-*").Length);
        });

        Try("長時間", () =>
        {
            Copy("長時間1"); Copy("長時間2");
            for (int i = 0; i < 15; i++) { Pick(1, 450); Sleep(250); }
            Sleep(3000);
            Usage before = Measure();
            int miss = 0;
            for (int i = 0; i < 150; i++)
            {
                Focus();
                Ui(() => _box.Text = "");
                Pick(1, 450);
                for (int w = 0; w < 20 && Ui(() => _box.TextLength) == 0; w++) Sleep(50);
                if (Ui(() => _box.Text) != "長時間1") miss++;
            }
            Sleep(4000);
            Usage after = Measure();
            Console.WriteLine("      前 " + before + "\n      後 " + after);
            Report("150回続けて貼っても、失敗しない", 0, miss);
            Report("使い続けても、資源を持ったままにしない", true,
                after.Handles < before.Handles + 60 && after.Gdi < before.Gdi + 30 && after.User < before.User + 20 && after.Memory < before.Memory + 40);
        });

        Monkey(11, 240);
        Monkey(29, 240);

        Try("画像の多い一覧と、大きな画像ファイルの速さ", ImageSpeed);
        Try("開いたまま、画像ファイルを書き換えてコピーし直す", ImageFileRewritten);

        Try("履歴1万件", () =>
        {
            _coppe.Kill(); _coppe.WaitForExit();
            using (var store = new ClipStore(_data, DataKey.LoadOrCreate(_data, out _)))
            {
                string body = string.Concat(Enumerable.Repeat("お世話になっております。確認をお願いします。", 10));
                DateTime now = DateTime.UtcNow.AddDays(-3);
                for (int i = 0; i < 10000; i++) store.AddText(ClipKind.Text, "大量 " + i + " " + body, now.AddSeconds(i));
            }
            var sw = Stopwatch.StartNew();
            _coppe = Process.Start(new ProcessStartInfo(_exe, "--data \"" + _data + "\"") { UseShellExecute = false });
            while (!TrayExists() && sw.ElapsedMilliseconds < 20000) Sleep(20);
            Console.WriteLine("      1万件での起動 " + sw.ElapsedMilliseconds + "ms");
            Sleep(3000);
            Focus();
            for (int i = 0; i < 3; i++) { OpenTimed("1万件"); Sleep(300); Tap(ESC); Up(ALT); Sleep(300); }
            OpenTap();
            long type = TypeLag("大量 777");
            Sleep(300);
            Shot("10000");
            Console.WriteLine("      1万件で、検索の文字が出そろうまで " + type + "ms、メモリ " + Measure());
            Report("1万件でも、打った文字に遅れず付いてくる", true, type < 700);
            Tap(ESC); Tap(ESC); Sleep(300);
        });
    }

    /// <summary>
    /// 画像が多いときの速さを測る。パネルが出るまで、大きく表示への切り替え、一覧を送るときの応答、
    /// 大きな画像ファイルを貼るとき（クリップボードに置き直すまで）、メモリ。
    /// </summary>
    private static void ImageSpeed()
    {
        var rng = new Random(3);
        for (int i = 0; i < 60; i++)
        {
            int n = i;
            Ui(() =>
            {
                using (var b = new Bitmap(1600, 1000))
                {
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.Clear(Color.FromArgb(40 + n * 3, 120, 200 - n * 2));
                        for (int k = 0; k < 30; k++)
                            using (var brush = new SolidBrush(Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256))))
                                g.FillEllipse(brush, rng.Next(1500), rng.Next(900), 40 + rng.Next(200), 40 + rng.Next(200));
                    }
                    Clipboard.SetImage(b);
                }
            });
            Sleep(250);
        }
        Sleep(2000);
        Focus();
        Usage before = Measure();
        // 応答の時間は、試験のパソコンの混み具合で大きくぶれる。coppe が使った CPU の時間も測る（こちらの方がぶれにくい）
        TimeSpan Cpu() { _coppe.Refresh(); return _coppe.TotalProcessorTime; }
        TimeSpan cpuStart = Cpu();
        for (int i = 0; i < 3; i++) { OpenTimed("画像60件"); Sleep(500); Tap(ESC); Up(ALT); Sleep(400); }

        // 開いたまま、大きく表示と元に戻すを繰り返し、一覧を下へ送る
        OpenTap(); Sleep(800);
        long toggle = 0, page = 0;
        for (int i = 0; i < 6; i++)
        {
            Tap(0x20); toggle = Math.Max(toggle, Responds()); Sleep(300);
        }
        for (int i = 0; i < 12; i++) { Tap(0x22); page = Math.Max(page, Responds()); Sleep(150); }      // PageDown
        for (int i = 0; i < 12; i++) { Tap(0x21); page = Math.Max(page, Responds()); Sleep(150); }      // PageUp
        Shot("image-speed");
        CloseAll();
        Console.WriteLine("      画像60件: 開く・大きく表示・一覧を送る間に coppe が使った CPU " + (long)(Cpu() - cpuStart).TotalMilliseconds + "ms");
        Sleep(2000);
        Usage after = Measure();
        Console.WriteLine("      画像60件: 大きく表示の切り替えの応答 最悪 " + toggle + "ms、一覧を送るときの応答 最悪 " + page + "ms");
        Console.WriteLine("      画像60件: 前 " + before + "\n      画像60件: 後 " + after);
        Report("画像が多くても、大きく表示や一覧を送るときに固まらない", true, toggle < 700 && page < 700);

        // 大きな画像ファイル（PNG）を貼るとき、クリップボードに置き直すまで
        string picture = Path.Combine(_data, "big-photo.png");
        // 写真のように、縮めにくい画像（12MB ほど）
        using (var b = new Bitmap(2400, 1600, PixelFormat.Format24bppRgb))
        {
            BitmapData bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, b.PixelFormat);
            var pixels = new byte[bits.Stride * b.Height];
            new Random(9).NextBytes(pixels);
            Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
            b.UnlockBits(bits);
            b.Save(picture, ImageFormat.Png);
        }
        Console.WriteLine("      大きな画像ファイル " + new FileInfo(picture).Length / 1024 + "KB");
        long slowest = 0;
        for (int i = 0; i < 3; i++)
        {
            // 画像ファイルを一番上にし、その上に1つ挟む。2つ目（画像ファイル）を貼る
            Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { picture }));
            Sleep(2500);
            Copy("間に挟む " + i);
            Focus();
            uint seq = GetClipboardSequenceNumber();
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(450); Tap('V'); Sleep(60);
            TimeSpan cpuPaste = Cpu();
            var sw = Stopwatch.StartNew();
            Up(ALT);
            // 置き直すと番号が進む。置き終わるまで
            while (sw.ElapsedMilliseconds < 8000 && GetClipboardSequenceNumber() == seq) Sleep(5);
            long set = sw.ElapsedMilliseconds;
            Sleep(1500);
            Console.WriteLine("      大きな画像ファイルを1回貼る間に coppe が使った CPU " + (long)(Cpu() - cpuPaste).TotalMilliseconds + "ms");
            slowest = Math.Max(slowest, set);
            bool image = Ui(() => Clipboard.ContainsImage());
            Console.WriteLine("      大きな画像ファイルを貼るとき、置き直し始めるまで " + set + "ms（画像として入った " + image + "）");
        }
        Report("大きな画像ファイルも、遅れずに貼り始める", true, slowest < 3000);
    }

    /// <summary>パネルを開いたまま、同じ場所の画像ファイルを書き換えてコピーし直すと、サムネイルも新しくなる（取っておいた古い絵を出さない）。</summary>
    private static void ImageFileRewritten()
    {
        string picture = Path.Combine(_data, "rewrite.png");
        void Paint(Color color)
        {
            using (var b = new Bitmap(400, 240))
            {
                using (Graphics g = Graphics.FromImage(b)) g.Clear(color);
                b.Save(picture, ImageFormat.Png);
            }
        }
        // 一覧の一番上の行の、サムネイルの辺りの色。赤が多ければ "赤"、青が多ければ "青"
        string TopThumb()
        {
            AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
            AutomationElement row = panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            System.Windows.Rect r = row.Current.BoundingRectangle;
            var area = new Rectangle((int)r.Left + 30, (int)r.Top + 12, 50, (int)r.Height - 24);
            using (var b = new Bitmap(area.Width, area.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                long red = 0, blue = 0;
                for (int y = 0; y < b.Height; y += 2)
                    for (int x = 0; x < b.Width; x += 2) { Color c = b.GetPixel(x, y); red += c.R - c.B; blue += c.B - c.R; }
                return red > blue ? "赤" : "青";
            }
        }
        CloseAll();
        Paint(Color.Red);
        Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { picture }));
        Sleep(1500);
        Focus();
        OpenTap(); Sleep(800);
        string before = TopThumb();
        Paint(Color.Blue);
        Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { picture }));
        Sleep(2000);
        Shot("thumb-rewritten");
        Report("開いたまま書き換えてコピーし直すと、サムネイルも新しくなる", "赤 青", before + " " + TopThumb());
        CloseAll();
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    /// <summary>でたらめな操作を続け、固まらないか、キーが押されたままにならないかを見る。</summary>
    private static void Monkey(int seed, int steps)
    {
        Try("でたらめな操作 " + seed, () =>
        {
            var rng = new Random(seed);
            var recent = new Queue<string>();
            int[] keys = { 'V', 'V', 'V', 'F', 'E', 'P', 'T', 0x25, 0x26, 0x27, 0x28, ENTER, ESC, '1', '5', 0x2E, 0x20, 0x21, 0x22, 0x08, 'A', TAB };
            int held = 0, bad = 0;
            for (int i = 0; i < steps; i++)
            {
                string did;
                switch (rng.Next(10))
                {
                    case 0: case 1: Down(ALT); held |= 1; did = "Alt↓"; break;
                    case 2: Up(ALT); held &= ~1; did = "Alt↑"; break;
                    case 3: Down(SHIFT); held |= 2; did = "Shift↓"; break;
                    case 4: Up(SHIFT); held &= ~2; did = "Shift↑"; break;
                    case 5: { string t = "猿" + i; Ui(() => Clipboard.SetDataObject(t, true, 20, 20)); did = "コピー"; break; }
                    case 6:
                        if (PanelVisible())
                        {
                            GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
                            int x = r.Left + rng.Next(10, 380), y = r.Top + rng.Next(10, Math.Max(20, r.Bottom - r.Top - 10));
                            Click(x, y, rng.Next(4) == 0 ? 8u : 2u);
                            did = "クリック " + (x - r.Left) + "," + (y - r.Top);
                        }
                        else did = "-";
                        break;
                    default:
                        int k = keys[rng.Next(keys.Length)];
                        if (k == TAB && (held & 1) != 0) k = 'V';     // Alt+Tab は試験の画面から離れてしまう
                        Tap(k); did = "キー" + k.ToString("X"); break;
                }
                recent.Enqueue(did); if (recent.Count > 25) recent.Dequeue();
                Sleep(rng.Next(0, 90));

                if (i % 20 != 19) continue;
                foreach (int m in new[] { ALT, SHIFT, CTRL }) Up(m);
                held = 0;
                Sleep(700);
                for (int e = 0; e < 5 && PanelVisible(); e++)
                {
                    // 編集で文を変えていると、Escは「保存せずに戻りますか？」を出すだけで、もう一度のEscでは編集に戻る
                    if (PanelTexts().Contains("変更を保存せずに戻りますか？")) { Invoke("保存せずに戻る"); Sleep(250); continue; }
                    Tap(ESC); Sleep(250);
                }
                string stuck = StuckKeys();
                long respond = Responds();
                bool visible = PanelVisible();
                if (stuck != "" || respond > 1000 || visible || _coppe.HasExited)
                {
                    bad++;
                    Console.WriteLine("      おかしい: 押されたまま[" + stuck + "] 応答" + respond + "ms 開いたまま" + visible + " 終了" + _coppe.HasExited + "\n      直前: " + string.Join(" ", recent));
                    Shot("monkey");
                    if (_coppe.HasExited) { StartCoppe(); }
                }
                Focus();
            }
            Report("でたらめに操作しても、固まらずキーも残らない（" + seed + "）", 0, bad);
            Copy("猿の後1"); Copy("猿の後2");
            Check("その後も普通に使える（" + seed + "）", "猿の後1", () => Pick(1));
        });
    }

    private struct Usage
    {
        public int Handles, Gdi, User; public long Memory;
        public override string ToString() => "メモリ専有" + Memory + "MB ハンドル" + Handles + " GDI" + Gdi + " USER" + User;
    }

    private static Usage Measure()
    {
        _coppe.Refresh();
        return new Usage
        {
            Handles = _coppe.HandleCount, Memory = _coppe.PrivateMemorySize64 / 1048576,
            Gdi = GetGuiResources(_coppe.Handle, 0), User = GetGuiResources(_coppe.Handle, 1),
        };
    }

    // ======== いろいろなアプリ ========

    private static void Apps()
    {
        StartCoppe();
        string tools = Environment.GetEnvironmentVariable("COPPE_TOOLS") ?? "";

        App("メモ帳", "notepad.exe", "", "メモ帳|Notepad");
        App("コマンドプロンプト", "conhost.exe", "cmd.exe /k title coppe-cmd", "coppe-cmd", shell: true);
        App("PowerShell", "conhost.exe", "cmd.exe /k title coppe-ps & powershell.exe -NoLogo -NoProfile", "coppe-ps", shell: true);
        App("Tk（Python）", "python", "\"" + Path.Combine(tools, "tk_app.py") + "\"", "coppe-tk");
        App("Qt（LINEなどと同じ部品）", "python", "\"" + Path.Combine(tools, "qt_app.py") + "\"", "coppe-qt");
        App("Java", "java", "-Dfile.encoding=UTF-8 \"" + Path.Combine(tools, "JavaApp.java") + "\"", "coppe-java");
        App("Electron（SlackやDiscordなどと同じ部品）", Find1(tools, "electron.exe"), "\"" + Path.Combine(tools, "electron") + "\"", "coppe-electron");
        App("LibreOffice Writer", @"C:\Program Files\LibreOffice\program\soffice.exe", "--norestore --nologo --writer", "LibreOffice Writer");
        App("LibreOffice Calc", @"C:\Program Files\LibreOffice\program\soffice.exe", "--norestore --nologo --calc", "LibreOffice Calc", calc: true);
    }

    private static string Find1(string dir, string name)
    {
        return Directory.Exists(dir) ? Directory.GetFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault() ?? name : name;
    }

    private static void App(string name, string exe, string args, string title, bool shell = false, bool calc = false)
    {
        Try(name, () =>
        {
            Process p;
            try { p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = shell }); }
            catch (System.ComponentModel.Win32Exception e) { Console.WriteLine("      " + name + " を起動できないので飛ばす: " + e.Message); return; }
            string[] titles = title.Split('|');
            for (int i = 0; i < 80 && !titles.Any(t => Title().Contains(t)); i++)
            {
                Sleep(500);
                if (i % 8 == 7)     // 後ろに開いてしまったら、前に出す
                    foreach (IntPtr behind in titles.Select(t => FindWindow(null, t)).Where(h => h != IntPtr.Zero))
                    {
                        GetWindowRect(behind, out RECT b);
                        Click(b.Right - 40, b.Bottom - 30);
                    }
                if (i == 20 && shell) { Console.WriteLine("      窓が出ないので、もう一度起動する"); p = Process.Start(new ProcessStartInfo(exe, args)); }
            }
            if (!titles.Any(t => Title().Contains(t)))
            {
                Console.WriteLine("      前面は「" + Title() + "」");
                throw new Exception(name + " の画面が出ない");
            }
            Sleep(2500);
            // 起動した直後は、窓が出ていてもキーを受け取れないアプリがある。普通のキーが届くまで待つ
            SendMessageTimeout(GetForegroundWindow(), 0, IntPtr.Zero, IntPtr.Zero, 0, 20000, out _);
            for (int i = 0; i < 20 && !shell && !calc; i++)
            {
                Copy("準備"); Tap('X'); Sleep(200);
                Down(CTRL); Tap('A'); Up(CTRL); Sleep(150); Down(CTRL); Tap('C'); Up(CTRL); Sleep(300);
                if (Ui(() => Clipboard.GetText()).StartsWith("x")) break;
            }
            if (!shell && !calc)
            {
                // 初めて日本語を表示するとき、フォントの準備で数秒止まるアプリがある（Qt）。先に済ませておく
                var font = Stopwatch.StartNew();
                Type("準備"); Sleep(300);
                SendMessageTimeout(GetForegroundWindow(), 0, IntPtr.Zero, IntPtr.Zero, 0, 20000, out _);
                Console.WriteLine("      " + name + " が初めて日本語を表示するまで " + font.ElapsedMilliseconds + "ms");
                Down(CTRL); Tap('A'); Up(CTRL); Tap(0x2E); Sleep(300);
            }
            if (calc) { Tap(ESC); Sleep(500); }
            IntPtr window = GetForegroundWindow();
            string mark = Path.Combine(_data, "mark-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");

            string first = shell ? "echo ok1 > \"" + mark + "\"" : name + " いち";
            string second = shell ? "echo ok2 >> \"" + mark + "\"" : name + " に";
            if (shell) { first = first.Replace("\"", ""); second = second.Replace("\"", ""); }
            Sleep(800);
            Copy(second); Copy("はさむ"); Copy(first);

            // 1回目は今コピーしたもの、2回目は履歴の古いもの
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700);
            GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
            GetWindowRect(window, out RECT w);
            Shot("app-" + exe.Split('\\').Last().Split('.')[0] + (shell ? title : "") + (calc ? "-calc" : ""));
            Console.WriteLine("      " + name + " 窓 " + w.Left + "," + w.Top + "-" + w.Right + "," + w.Bottom + " パネル " + r.Left + "," + r.Top);
            Up(ALT); Sleep(900);
            if (shell || calc) { Tap(ENTER); Sleep(500); }
            Pick(2); Sleep(900);
            if (shell || calc) { Tap(ENTER); Sleep(500); }
            Report(name + ": 貼った後も、そのアプリが前面のまま", true, GetForegroundWindow() == window || titles.Any(t => Title().Contains(t)));

            string got;
            if (shell)
            {
                got = File.Exists(mark) ? File.ReadAllText(mark).Replace("\0", "").Replace("\uFEFF", "").Replace("\r\n", "|") : "なし";
                got = string.Concat(got.Where(c => c < 128 && c != ' '));
                Report(name + ": 2回とも貼れる", "ok1|ok2|", got);
            }
            else
            {
                if (calc) { Tap(0x26); Tap(0x26); Sleep(200); Down(SHIFT); Tap(DOWN); Up(SHIFT); Sleep(200); }
                else { Down(CTRL); Tap('A'); Up(CTRL); Sleep(300); }
                Down(CTRL); Tap('C'); Up(CTRL); Sleep(900);
                got = Ui(() => Clipboard.GetText()).TrimEnd('\r', '\n').Replace("\r\n", "\n").Replace("\n", "");
                Report(name + ": 2回とも貼れる", first + second, got);
                Report(name + ": ここからのコピーも文字として記録する", ClipKind.Text.ToString(), Stored()[0].Kind.ToString());
            }
            if (!shell)
            {
                if (calc) { Tap(ESC); for (int i = 0; i < 4; i++) Tap(0x27); Sleep(300); }      // 右の空いた列へ
                else { Down(CTRL); Tap('A'); Up(CTRL); Tap(0x2E); Sleep(300); }
                Copy("その3"); Copy("その2"); Copy("その1");
                HoldOpen(); Tap('C'); Sleep(700); Tap('V'); Sleep(150); Tap('C'); Sleep(700); Tap('V'); Sleep(150); Up(ALT); Sleep(900);
                if (calc) { Shot("calc-stay"); Down(SHIFT); Tap(0x26); Tap(0x26); Up(SHIFT); }
                else { Down(CTRL); Tap('A'); Up(CTRL); }
                Sleep(300); Down(CTRL); Tap('C'); Up(CTRL); Sleep(900);
                got = Ui(() => Clipboard.GetText()).Replace("\r\n", "\n").TrimEnd('\n').Replace("\n", "|");
                Report(name + ": Cで改行しながら続けて貼れる", "その1|その2|その3", got);
            }
            Report(name + ": 修飾キーが残らない", "", StuckKeys());

            foreach (string n in new[] { Path.GetFileNameWithoutExtension(exe), "soffice", "soffice.bin", "cmd", "powershell", "electron" })
                if (n != "explorer") foreach (Process x in Process.GetProcessesByName(n)) using (x) try { if (x.StartTime >= p.StartTimeSafe()) x.Kill(); } catch { }
            Sleep(1000);
            Focus();
        });
    }

    private static DateTime StartTimeSafe(this Process p)
    {
        try { return p.StartTime; } catch { return DateTime.Now.AddMinutes(-1); }
    }

    // ======== 開く瞬間の見え方 ========

    /// <summary>act の間の画面を撮れるだけ撮り、変わったコマだけを時刻つきで1枚に並べる。戻り値は変わった回数。</summary>
    private static int Film(string name, Rectangle area, int milliseconds, Action act)
    {
        var frames = new List<KeyValuePair<long, Bitmap>>();
        var clock = Stopwatch.StartNew();
        int shots = 0;
        var camera = new Thread(() =>
        {
            byte[] last = null;
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                var b = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                long at = clock.ElapsedMilliseconds;
                shots++;
                BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, b.PixelFormat);
                var bytes = new byte[d.Stride * d.Height];
                Marshal.Copy(d.Scan0, bytes, 0, bytes.Length);
                b.UnlockBits(d);
                if (last == null || !last.SequenceEqual(bytes)) { frames.Add(new KeyValuePair<long, Bitmap>(at, b)); last = bytes; }
                else b.Dispose();
            }
        });
        camera.Start();
        Sleep(60);
        long began = clock.ElapsedMilliseconds;
        act();
        camera.Join();
        Console.WriteLine("      " + name + ": 撮った " + shots + " 変わった " + (frames.Count - 1) + " 時刻 " + string.Join(" ", frames.Skip(1).Select(f => f.Key - began)));
        int columns = Math.Min(6, frames.Count), w = area.Width * 2 / 3, h = area.Height * 2 / 3;
        using (var sheet = new Bitmap(columns * (w + 6), (Math.Min(frames.Count, 12) + columns - 1) / columns * (h + 26)))
        {
            using (Graphics g = Graphics.FromImage(sheet))
            using (var font = new Font("Segoe UI", 11))
            {
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                for (int i = 0; i < frames.Count && i < 12; i++)
                {
                    int x = i % columns * (w + 6), y = i / columns * (h + 26);
                    g.DrawString((frames[i].Key - began) + " ms", font, Brushes.Black, x + 4, y + 2);
                    g.DrawImage(frames[i].Value, x, y + 24, w, h);
                }
            }
            SaveShot(name, sheet);
        }
        foreach (var f in frames) f.Value.Dispose();
        return frames.Count - 1;
    }

    private static void Look()
    {
        StartCoppe();
        foreach (string text in new[] { "会議室は3階の奥です", "https://example.com/access", "ありがとうございます。確認しました。", "03-1234-5678", "見積書の件、明日までに送ります", "りんご", "みかん", "ぶどう" }) Copy(text);
        Ui(() => _box.Text = "ここに書いています");
        Focus();
        Action tap = () => { Down(ALT); Sleep(10); Down('V'); Sleep(60); Up('V'); Sleep(20); Up(ALT); };
        OpenTap(); Sleep(500);
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        var area = new Rectangle(r.Left - 20, r.Top - 40, 500, 540);
        Tap(ESC); Sleep(500);

        // 押している間と離した後で、一覧の位置が動かないこと
        Func<string> layout = () =>
        {
            AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
            var first = panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Current.BoundingRectangle;
            var search = panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)).Current.BoundingRectangle;
            return "一覧 " + first.Top + " 検索欄 " + search.Top + "+" + search.Height;
        };
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(700);
        string held = layout();
        Tap('F'); Up(ALT); Sleep(500);
        Report("離しても、一覧と検索欄の位置が動かない", held, layout());
        Tap(ESC); Sleep(400);
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(700);
        Click(r.Left + 120, r.Top + 68); Up(ALT); Sleep(400);
        Type("みかん"); Sleep(500);
        Report("押している間に検索欄をクリックしても、検索できる", "みかん", SearchText());
        for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(200); }
        int opened = 0, pasted = 0;
        for (int i = 0; i < 6; i++)
        {
            Focus(); Ui(() => _box.Text = "");
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(700);
            string slow = "遅いコピー" + i;
            Ui(() => Clipboard.SetDataObject(new SlowData(slow), false));
            Sleep(90);
            Click(r.Left + 120, r.Top + 68); Up(ALT); Sleep(2500);
            if (PanelVisible()) opened++;
            if (Ui(() => _box.TextLength) > 0) pasted++;
            for (int j = 0; j < 5 && PanelVisible(); j++) { Tap(ESC); Sleep(250); }
            Copy("見積書" + i); Sleep(300);
        }
        Report("coppe が重い間に検索欄をクリックして離しても、貼り付けない", "6 0", opened + " " + pasted);
        for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(200); }

        for (int i = 1; i <= 2; i++)
        {
            Film("look-tap" + i, area, 900, tap);
            // 前回と違う状態で閉じておく（検索して別の一覧になっている）
            foreach (char c in "example") { Send(0, c, 4); Send(0, c, 4 | 2); Sleep(20); }
            Sleep(400); Shot("look-before-close"); Tap(ESC); Sleep(200); if (PanelVisible()) Tap(ESC);
            Sleep(500);
        }
        Film("look-hold", area, 1100, () => { Down(ALT); Sleep(10); Tap('V'); Sleep(600); Tap(ESC); Up(ALT); });
        Sleep(300);
        for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(200); }
        Try("画面の色と文字の大きさ", ThemeAndSize);
        Try("アイコンとコピーした時", IconsAndTimes);
        Try("大きく表示しても見ていた所のまま", LargeKeepsPlace);
        Try("タブや下の空いている所をつかんで動かす", DragByTabs);
    }

    private static string[] ShownNames() => VisibleRows().Select(r => r.Key).ToArray();

    private static string SelectedRow()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return panel.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>()
            .FirstOrDefault(i => ((SelectionItemPattern)i.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected)?.Current.Name;
    }

    private static void LargeKeepsPlace()
    {
        CloseAll();
        for (int i = 1; i <= 15; i++) Copy("位置" + i);
        Focus();
        OpenTap(); Sleep(400);
        for (int i = 0; i < 9; i++) Tap(DOWN);
        Sleep(300);
        string chosen = SelectedRow();
        Console.WriteLine("      選んだ行: " + chosen + "、見えている行: " + string.Join(" ", ShownNames()));
        Tap(0x20); Sleep(700);
        Shot("large-keep-chosen");
        Report("下の方を選んで大きくしても、選んだ行が見えている", true, ShownNames().Contains(chosen));
        Report("（大きくしても）一番上の行には戻らない", false, ShownNames().Contains("位置15"));
        Tap(0x20); Sleep(600);
        Report("元に戻しても、選んだ行が見えている", true, ShownNames().Contains(chosen));
        CloseAll();

        Focus();
        OpenTap(); Sleep(400);
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2); Sleep(200);
        for (int i = 0; i < 3; i++) { mouse_event(0x0800, 0, 0, unchecked((uint)-120), UIntPtr.Zero); Sleep(300); }
        string first = ShownNames().FirstOrDefault();
        Console.WriteLine("      ホイールの後に見えている行: " + string.Join(" ", ShownNames()));
        Tap(0x20); Sleep(700);
        Shot("large-keep-wheel");
        Report("ホイールで下を見ているときに大きくしても、見ていた行が一番上のまま", first, ShownNames().FirstOrDefault());
        Tap(0x20); Sleep(400);
        CloseAll();
    }

    private static void DragByTabs()
    {
        CloseAll();
        Focus();
        OpenTap(); Sleep(400);
        IntPtr panel = FindWindow(null, "coppe パネル");
        GetWindowRect(panel, out RECT before);
        System.Windows.Rect tab = Find("テキスト", ControlType.RadioButton).Current.BoundingRectangle;
        var from = new Point((int)(tab.Left + tab.Width / 2), (int)(tab.Top + tab.Height / 2));
        Drag(from, new Point(from.X + 80, from.Y + 40)); Drop(); Sleep(500);
        GetWindowRect(panel, out RECT after);
        Console.WriteLine("      タブで動いた: " + (after.Left - before.Left) + "," + (after.Top - before.Top));
        Report("タブの上を押したまま動かすと、パネルが動く", true, after.Left - before.Left > 40 && after.Top - before.Top > 20);
        Report("（動かしたとき）タブは選ばれない", "True False",
            ((SelectionItemPattern)Find("すべて", ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected + " " +
            ((SelectionItemPattern)Find("テキスト", ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);

        System.Windows.Rect more = Find("その他", ControlType.Button).Current.BoundingRectangle;
        GetWindowRect(panel, out before);
        var blank = new Point((int)more.Right + 40, (int)(more.Top + more.Height / 2));
        Drag(blank, new Point(blank.X - 60, blank.Y - 30)); Drop(); Sleep(500);
        GetWindowRect(panel, out after);
        Console.WriteLine("      下の空いている所で動いた: " + (after.Left - before.Left) + "," + (after.Top - before.Top));
        Report("下のボタンのない所をつかんでも、パネルが動く", true, after.Left - before.Left < -40 && after.Top - before.Top < -20);

        tab = Find("テキスト", ControlType.RadioButton).Current.BoundingRectangle;
        Click((int)(tab.Left + tab.Width / 2), (int)(tab.Top + tab.Height / 2)); Sleep(400);
        Report("動かさずに押せば、今までどおりタブを選ぶ", true,
            ((SelectionItemPattern)Find("テキスト", ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        Shot("drag-tabs");
        CloseAll();
    }

    // ======== 行のアイコンと、コピーした時 ========

    private static void IconsAndTimes()
    {
        string ini = Path.Combine(_data, "settings.ini");
        CloseAll();
        Copy("https://example.com/icons");
        Ui(() => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { _exe })); Sleep(400);
        Copy("アイコンの文");
        Focus();
        OpenTap(); Sleep(400);
        Report("行の右端に、コピーした時（今）が出る", true, PanelTexts().Split('|').Contains("今"));
        Shot("icons-1");

        // アイコンにマウスを乗せるとピンの形になり、押すとピン留め
        AutomationElement panelElement = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        AutomationElement[] cells = panelElement.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "ピン留めする"), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
            .Cast<AutomationElement>().Where(b => !b.Current.IsOffscreen).ToArray();
        Report("どの行にも、押せるアイコンがある", true, cells.Length >= 3);
        System.Windows.Rect cell = cells[1].Current.BoundingRectangle;
        var at = new Point((int)(cell.Left + cell.Width / 2), (int)(cell.Top + cell.Height / 2));
        SetCursorPos(at.X - 30, at.Y + 4); Sleep(80); SetCursorPos(at.X - 10, at.Y); Sleep(80); SetCursorPos(at.X, at.Y); Sleep(300);
        Shot("icons-hover");
        Click(at.X, at.Y); Sleep(500);
        string file = Path.GetFileName(_exe);
        Report("アイコンを押すと、貼り付けずにピン留めになる", "True True", Stored().Any(c => c.Pinned && c.Text.Contains(file)) + " " + PanelVisible());
        SetCursorPos(at.X + 300, at.Y); Sleep(300);
        Shot("icons-pinned");
        Invoke("ピン留めをやめる"); Sleep(400);
        Report("もう一度押すと、ピンが外れる", false, Stored().Any(c => c.Pinned && c.Text.Contains(file)));
        CloseAll();

        // 見せ方は「行だけ・色付き」に決めた。タブにはアイコンを出さず、幅も広げない
        Focus();
        OpenTap(); Sleep(400);
        Report("タブの名前は「登録済み」、幅はいつもの 440", "True 440", (Find("登録済み", ControlType.RadioButton) != null) + " " + PanelSize().Width);
        CloseAll();
        IntPtr settings = SettingsFromTray();
        Report("設定に、お試しの欄はもうない", false, WindowTexts(settings).Contains("アイコン（お試し）"));
        Choose(settings, "画面の色", 2);
        Press(settings, "保存"); Sleep(800);
        Focus();
        OpenTap(); Sleep(400);
        Shot("icons-dark");
        CloseAll();
        settings = SettingsFromTray();
        Choose(settings, "画面の色", 0);
        Press(settings, "保存"); Sleep(800);
        Report("お試しの値は、設定に書かれない", false, File.ReadAllText(ini).Contains("IconLook"));
    }

    // ======== 画面の色と文字の大きさ ========

    private static void ThemeAndSize()
    {
        string ini = Path.Combine(_data, "settings.ini");
        CloseAll(); Focus();
        OpenTap(); Sleep(300);
        IntPtr panel = FindWindow(null, "coppe パネル");
        double light = Brightness(panel);
        Size normal = PanelSize();
        Shot("theme-light");
        CloseAll();

        IntPtr window = SettingsFromTray();
        Shot("theme-settings-light");
        Report("はじめは「Windows に合わせる」と「標準」", "0 0", Chosen(window, "画面の色") + " " + Chosen(window, "文字の大きさ"));
        Choose(window, "画面の色", 2);
        Choose(window, "文字の大きさ", 1);
        Press(window, "保存"); Sleep(800);
        string saved = File.ReadAllText(ini);
        Report("画面の色と文字の大きさが残る", "True True", saved.Contains("Theme=Dark") + " " + saved.Contains("BigText=1"));

        Copy("暗い画面から貼る");
        Focus();
        OpenTap(); Sleep(300);
        double dark = Brightness(panel);
        Size big = PanelSize();
        Shot("theme-dark-big");
        Report("「暗い」にすると、パネルが暗くなる", true, dark < 70 && light > 190);
        Console.WriteLine("      明るさ 明るい " + light.ToString("0") + " 暗い " + dark.ToString("0") + "、大きさ " + normal + " → " + big);
        Report("「大きい」にすると、パネルが 1.2 倍になる", true,
            Math.Abs(big.Width - normal.Width * 1.2) <= 3 && Math.Abs(big.Height - normal.Height * 1.2) <= 3);
        Report("大きいパネルにも、いつもの部品が全部ある", true, PanelTexts().Contains("暗い画面から貼る") && Find("検索", ControlType.Edit) != null);
        Tap(DOWN); Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400);
        Shot("theme-dark-undo");
        Report("暗い画面でも「削除しました」が出て、取り消せる", "True True", PanelTexts().Contains("削除しました") + " " + PanelButtons().Contains("取り消す"));
        Down(CTRL); Tap('Z'); Up(CTRL); Sleep(400);
        Tap(0x20); Sleep(500);          // Space で大きく表示
        Shot("theme-dark-big-large");
        Tap(0x20); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(500);
        Shot("theme-dark-edit");
        Tap(ESC); Sleep(400);
        CloseAll();
        Check("暗くて大きいままでも貼れる", "暗い画面から貼る", () => Pick(0));

        window = SettingsFromTray();
        Shot("theme-settings-dark");
        Report("設定の画面も暗くなる", true, Brightness(window) < 70);
        // かんたんモードには、かんたんモードの大きさがある
        AutomationElement easy = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
        ((TogglePattern)easy.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); Sleep(300);
        Report("かんたんモードに印を付けると、文字の大きさは選べない", false, Combo(window, "文字の大きさ").Current.IsEnabled);
        Shot("theme-settings-easy");
        ((TogglePattern)easy.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); Sleep(300);
        Report("印を外すと、また選べる", true, Combo(window, "文字の大きさ").Current.IsEnabled);
        ((TogglePattern)easy.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); Sleep(300);
        Press(window, "保存"); Sleep(800);
        Focus();
        OpenTap(); Sleep(300);
        Shot("theme-dark-easy");
        Report("かんたんモードも暗くなり、大きさはかんたんモードのまま（幅 540）", "True 540", (Brightness(panel) < 70) + " " + PanelSize().Width);
        CloseAll();
        window = SettingsFromTray();
        easy = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
        ((TogglePattern)easy.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); Sleep(300);
        Choose(window, "画面の色", 0);
        Choose(window, "文字の大きさ", 0);
        Press(window, "保存"); Sleep(800);

        // Windows の明るい・暗いに、開き直さなくても合わせる
        const string personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        object before;
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(personalize)) before = key.GetValue("AppsUseLightTheme");
        try
        {
            foreach (int appsLight in new[] { 0, 1 })
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(personalize)) key.SetValue("AppsUseLightTheme", appsLight, Microsoft.Win32.RegistryValueKind.DWord);
                SendMessageTimeoutText((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 2, 3000, out _);
                Sleep(600);
                Focus();
                OpenTap(); Sleep(300);
                double now = Brightness(panel);
                Shot("theme-windows-" + (appsLight == 0 ? "dark" : "light"));
                Report("Windows を" + (appsLight == 0 ? "暗く" : "明るく") + "すると、coppe も合わせる", true, appsLight == 0 ? now < 70 : now > 190);
                Report("大きさは標準に戻る", normal, PanelSize());
                CloseAll();
            }
        }
        finally
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(personalize))
            {
                if (before == null) key.DeleteValue("AppsUseLightTheme", false);
                else key.SetValue("AppsUseLightTheme", before, Microsoft.Win32.RegistryValueKind.DWord);
            }
            SendMessageTimeoutText((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 2, 3000, out _);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutText(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint ms, out IntPtr result);

    /// <summary>窓の中の明るさ（0〜255）。縁は避ける。</summary>
    private static double Brightness(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out RECT r);
        var area = new Rectangle(r.Left + 12, r.Top + 12, r.Right - r.Left - 24, r.Bottom - r.Top - 24);
        using (var b = new Bitmap(area.Width, area.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            double sum = 0;
            int n = 0;
            for (int y = 0; y < b.Height; y += 4)
                for (int x = 0; x < b.Width; x += 4)
                {
                    Color c = b.GetPixel(x, y);
                    sum += 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                    n++;
                }
            return sum / n;
        }
    }

    private static AutomationElement Combo(IntPtr window, string name)
    {
        return AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox))) ?? throw new Exception("選ぶ欄がない: " + name);
    }

    /// <summary>設定の選ぶ欄で、上から何番目を選んでいるか。</summary>
    private static int Chosen(IntPtr window, string name)
    {
        AutomationElement box = Combo(window, name);
        var expand = (ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expand.Expand(); Sleep(300);
        var options = box.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().ToList();
        int at = options.FindIndex(o => ((SelectionItemPattern)o.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        expand.Collapse(); Sleep(200);
        return at;
    }

    private static void Choose(IntPtr window, string name, int index)
    {
        AutomationElement box = Combo(window, name);
        var expand = (ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expand.Expand(); Sleep(400);
        var options = box.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        ((SelectionItemPattern)options[index].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        expand.Collapse(); Sleep(200);
    }

    // ======== 穴埋め、大きく表示、書き出しと読み込み ========

    /// <summary>パネルに出ている文字を全部つなげる。</summary>
    /// <summary>入力して貼る画面の、文と説明の文字。後ろに隠れている一覧の文字は入れない。</summary>
    private static string FillTexts()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return string.Join("|", new[] { "FillBody", "FillNote" }.Select(id =>
            panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id))?.Current.Name ?? ""));
    }

    private static string PanelTexts()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var texts = panel.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
        return string.Join("|", texts.Cast<AutomationElement>().Where(t => !t.Current.IsOffscreen).Select(t => t.Current.Name));
    }

    private static Size PanelSize()
    {
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        return new Size(r.Right - r.Left, r.Bottom - r.Top);
    }

    private static void CloseAll()
    {
        for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(250); }
    }

    private static IntPtr WaitWindow(string title)
    {
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 80 && (window = FindWindow(null, title)) == IntPtr.Zero; i++) Sleep(100);
        if (window == IntPtr.Zero) throw new Exception("「" + title + "」が出ない");
        Sleep(700);
        return window;
    }

    private static void Press(IntPtr window, string button)
    {
        AutomationElement found = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, button), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
        if (found == null) throw new Exception("ボタンがない: " + button);
        // ダイアログが出るボタンは Invoke だと閉じるまで戻らないことがあるので、キーで押す
        found.SetFocus();
        Sleep(150);
        Tap(0x20);
        Sleep(600);
    }

    private static void SetPassword(IntPtr window, string name, string value)
    {
        AutomationElement box = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
        ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Sleep(100);
    }

    private static string WindowTexts(IntPtr window)
    {
        return string.Join("|", AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(t => t.Current.Name));
    }

    /// <summary>その場に出る「終わりました」の知らせを待って読む。</summary>
    private static string DoneText(IntPtr window, string id)
    {
        for (int i = 0; i < 300; i++)
        {
            AutomationElement found = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            if (found != null && found.Current.Name.Length > 0) { Sleep(300); return found.Current.Name; }
            Sleep(100);
        }
        return "出ない";
    }

    /// <summary>画面の上に出た知らせ（題で探す）を待って読み、Escで閉じる。</summary>
    private static string Told(IntPtr window, string title)
    {
        for (int i = 0; i < 300; i++)
        {
            string texts = WindowTexts(window);
            if (texts.Contains(title))
            {
                Sleep(300);
                Shot("told");
                Tap(ESC); Sleep(500);
                return texts;
            }
            Sleep(100);
        }
        return "出ない";
    }

    /// <summary>編集の欄の中身。</summary>
    private static string EditText()
    {
        AutomationElement box = Find("内容", ControlType.Edit);
        return box == null ? "編集の欄がない" : ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
    }

    private static IntPtr OpenSettingsWindow()
    {
        // 検証機の別の窓が前に出てパネルが閉じることがあるので、開き直す
        for (int i = 0; ; i++)
        {
            try { OpenTap(); Sleep(300); Invoke("設定"); return WaitWindow("coppe の設定"); }
            catch (Exception) when (i < 2) { CloseAll(); Focus(); Sleep(1000); }
        }
    }

    private static void Extra()
    {
        StartCoppe();
        CloseAll();
        Copy("ふつうのコピー"); Copy("https://example.com/access"); Copy("一番新しい");

        Try("キーの案内", () =>
        {
            // 文字を読むのに時間がかかるので、先に一度読んで慣らし、間に合ったときだけ確かめる
            OpenTap(); PanelTexts(); CloseAll();
            string early = null;
            for (int i = 0; i < 10 && early == null; i++)
            {
                Focus();
                var time = Stopwatch.StartNew();
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(40);
                early = PanelTexts();
                if (time.ElapsedMilliseconds > 370) { early = null; Tap(ESC); Up(ALT); Sleep(400); }
            }
            if (early == null) throw new Exception("マシンが遅くて確かめられない");
            Sleep(700);
            string late = PanelTexts();
            Shot("hint-late");
            Tap(ESC); Up(ALT); Sleep(300);
            Console.WriteLine("      すぐ: " + early + "\r\n      長く: " + late);
            Report("開いてすぐは、キーの案内も「離すと貼り付け」も出さない", "False False", early.Contains("次・前へ") + " " + early.Contains("離すと"));
            Report("長く押すと、キーの案内と「離すと貼り付け」が出る", "True True", late.Contains("次・前へ") + " " + late.Contains("離すと貼り付け"));
            Check("案内が出る前に離せば、何も貼り付けない", "", () => { Down(ALT); Tap('V'); Sleep(200); Up(ALT); Sleep(600); CloseAll(); });
            Check("案内が出た後に離せば、貼り付ける", "一番新しい", () => { Down(ALT); Tap('V'); Sleep(800); Up(ALT); });
        });

        Try("穴埋め", () =>
        {
            Check("「入力欄を入れる」で作った登録したものに、名前を入れて貼れる", "田中さま　お世話になっております。", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Invoke("追加"); Sleep(500);
                Invoke("入力欄を入れる"); Sleep(300);
                Shot("fill-make");
                Tap(0x23); Sleep(100);      // End
                Type("さま　お世話になっております。"); Sleep(200);
                Shot("fill-made");
                Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(500);
                Tap(ENTER); Sleep(500);
                Type("田中"); Sleep(300);
                Shot("fill");
                Tap(ENTER);
            });
            Report("仕上がったものが履歴に入り、登録したものは元のまま", "田中さま　お世話になっております。 / {{宛名}}さま　お世話になっております。",
                Top() + " / " + Stored().First(c => c.IsSnippet).Text);

            OpenTap();
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Invoke("追加"); Sleep(500);
            ((ValuePattern)Find("内容", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue("{{宛名}}さま\r\nお世話になっております。\r\n{{日付}}の{{場所}}で問題ございません。\r\n{{宛名}}さまにお会いできるのを楽しみにしております。");
            ((ValuePattern)Find("名前", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue("日程の返信");
            Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(500);
            CloseAll();

            DateTime d = DateTime.Now;
            string day = d.Month + "月" + d.Day + "日（" + "日月火水木金土"[(int)d.DayOfWeek] + "）";
            Check("Altを離したときも穴埋めが開き、日付は初めから入っている",
                "佐藤さま\r\nお世話になっております。\r\n" + day + "の会議室で問題ございません。\r\n佐藤さまにお会いできるのを楽しみにしております。", () =>
            {
                Ui(() => _box.MaxLength = 0);
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500);
                Tap(0x25); Sleep(300); Tap(DOWN); Sleep(200);
                Shot("fill-hold");
                Up(ALT); Sleep(700);
                Type("佐藤"); Tap(ENTER); Sleep(300);
                Type("会議室"); Sleep(300);
                Shot("fill-many");
                Tap(ENTER);
            });
            Check("穴埋めをEscでやめると、何も貼らずに戻る", "", () =>
            {
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Tap(0x25); Sleep(300); Up(ALT); Sleep(700);
                Type("やめる"); Tap(ESC); Sleep(400);
                CloseAll();
            });
            Check("やめた後、元のアプリにそのまま打てる", "ok", () => Type("ok"));
            OpenTap();
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Tap(ENTER); Sleep(600);
            Report("差し込みのない穴埋めでは、点線の説明は出ない", "True False", FillTexts().Contains("お世話になっております") + " " + FillTexts().Contains("点線の所は"));
            CloseAll();
            Check("入力せずに貼り付けることもできる", "{{宛名}}さま　お世話になっております。", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Invoke("その他"); Sleep(500);
                Shot("fill-menu");
                Tap(DOWN); Tap(DOWN); Tap(ENTER);
            });
            Check("穴のある登録したものを編集して貼ると、直した後で穴埋めになる", "鈴木さま　お世話になっております。追伸", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Down(CTRL); Tap('E'); Up(CTRL); Sleep(500);
                Type("追伸"); Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(600);
                Type("鈴木"); Tap(ENTER);
            });
            Check("穴埋めの途中で別の窓を見ても、入れたものが残る", "山田さま　お世話になっております。", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Tap(ENTER); Sleep(500);
                Type("山"); Sleep(200);
                Click(_form.Left + 300, _form.Top + 12); Sleep(500);
                Down(ALT); Tap('V'); Up(ALT); Sleep(600);
                Tap(0x23); Type("田"); Tap(ENTER);
            });
            Copy("{{履歴}}は聞かない");
            Check("履歴にある {{ }} は、そのまま貼り付ける", "{{履歴}}は聞かない", () => { Down(ALT); Tap('V'); Sleep(800); Up(ALT); });
        });

        Try("差し込み", () =>
        {
            // 登録したものは、後から入れたものほど下に並ぶ。その位置まで下げる
            void OpenSnippet(string text)
            {
                int index = Stored().Where(c => c.IsSnippet).ToList().FindIndex(c => c.Text == text);
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                for (int i = 0; i < index; i++) { Tap(DOWN); Sleep(80); }
                Sleep(200);
            }
            const string made = "日付は{今日:年/月/日}、資料は{コピー中}です。[{カーソル}]以上";
            DateTime d = DateTime.Now;
            string slash = d.Year + "/" + d.Month + "/" + d.Day;
            Copy("https://example.com/差し込み");
            OpenTap();
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Invoke("追加"); Sleep(500);
            Type("日付は"); Sleep(200);
            Invoke("差し込む"); Sleep(500);
            Shot("insert-menu");
            InvokeMenu("今日の日付 年/月/日"); Sleep(300);
            Type("、資料は"); Sleep(200);
            Invoke("差し込む"); Sleep(500); InvokeMenu("コピー中のもの"); Sleep(300);
            Type("です。["); Sleep(200);
            Invoke("差し込む"); Sleep(500); InvokeMenu("貼った後のカーソルの位置"); Sleep(300);
            Type("]以上"); Sleep(300);
            Shot("insert-made");
            Report("「差し込む」で、打っている所に入る", made,
                ((ValuePattern)Find("内容", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).Current.Value);
            Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(600);
            CloseAll();

            string done = "日付は" + slash + "、資料はhttps://example.com/差し込みです。[]以上";
            Check("貼ると今日の日付とコピー中のものに置き換わり、カーソルが {カーソル} の所に来る", done.Replace("[]", "[続き]"), () =>
            {
                OpenSnippet(made);
                Tap(ENTER); Sleep(900);
                Type("続き");
            });
            Report("登録したものは元のままで、置き換えたものが履歴に入る", made + " / " + done,
                (Stored().FirstOrDefault(c => c.IsSnippet && c.Text == made)?.Text ?? "なし") + " / " + Stored().First(c => !c.IsSnippet).Text);
            Check("貼って改行のときは、カーソルを戻さない", done + "\r\n後", () =>
            {
                OpenSnippet(made);
                Down(SHIFT); Tap(ENTER); Up(SHIFT); Sleep(900);
                CloseAll();
                Type("後");
            });

            // 直してから今回だけ貼るときも、差し込みを置き換える
            Check("登録したものを直して貼っても、差し込みを置き換え、カーソルも戻す", "日付は" + slash + "です続き。", () =>
            {
                OpenSnippet(made);
                Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
                SetField("内容", "日付は{今日:年/月/日}です{カーソル}。"); Sleep(200);
                Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(900);
                Type("続き");
            });
            Report("（直して貼っても）登録したものは元のまま", made, Stored().FirstOrDefault(c => c.IsSnippet && c.Text == made)?.Text ?? "なし");

            // 前の仕上がりと同じ文を、自分でコピーし直したら、{コピー中} に使う
            const string wrap = "[{コピー中}]";
            OpenTap();
            Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
            Invoke("追加"); Sleep(500);
            SetField("内容", wrap);
            Down(CTRL); Tap('S'); Up(CTRL); Sleep(600);
            CloseAll();
            Copy("ABC");
            Check("{コピー中} にコピーしたものが入る", "[ABC]", () => { OpenSnippet(wrap); Tap(ENTER); Sleep(900); });
            Copy("[ABC]");
            Check("前の仕上がりと同じ文でも、自分でコピーし直したら {コピー中} に入る", "[[ABC]]", () => { OpenSnippet(wrap); Tap(ENTER); Sleep(900); });

            // 全角で打ったものと、穴埋めといっしょに使うもの
            string week = "日月火水木金土"[(int)d.DayOfWeek].ToString();
            string fillShown = "";
            foreach (string body in new[] { "｛今日：月日（曜）｝に伺います", "{{宛名}}さま{カーソル}　{今日:和暦}" })
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Invoke("追加"); Sleep(500);
                ((ValuePattern)Find("内容", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue(body);
                Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(600);
                CloseAll();
                if (body.StartsWith("｛"))
                    Check("全角の ｛ ： ｝ で打っても差し込める", d.Month + "月" + d.Day + "日（" + week + "）に伺います", () =>
                    {
                        OpenSnippet(body);
                        Tap(ENTER); Sleep(900);
                    });
                else
                    Check("穴埋めといっしょでも、入れた後に差し込み、カーソルも戻す", "佐藤さま、　令和" + (d.Year - 2018) + "年" + d.Month + "月" + d.Day + "日", () =>
                    {
                        OpenSnippet(body);
                        Tap(ENTER); Sleep(600);
                        Type("佐藤"); Sleep(200);
                        Shot("insert-fill");
                        fillShown = FillTexts();
                        Tap(ENTER); Sleep(900);
                        Type("、");
                    });
            }
            Console.WriteLine("      入力して貼る画面の文字: " + fillShown);
            Report("入力して貼る画面では、差し込みの所に今の中身を見せる（{カーソル} は見せない）", "True False False",
                fillShown.Contains("令和" + (d.Year - 2018) + "年" + d.Month + "月" + d.Day + "日") + " " + fillShown.Contains("{今日") + " " + fillShown.Contains("カーソル"));
            Report("（差し込みがあるときは）点線の所の説明が出る", true, fillShown.Contains("点線の所は"));
        });

        Try("新しく登録と上書き保存", SnippetNewAndOverwrite);
        Try("検索の × と「すべて」で見る", SearchClearAndAll);
        Try("画像として保存", SaveImageFile);
        Try("登録したものの並べ替え", SnippetReorder);

        Try("大きく表示", () =>
        {
            string lines = string.Join("\r\n", Enumerable.Range(1, 60).Select(i => i + "行目。大きく表示すると、一覧では見えない続きまで読めます。"));
            CopyImage(); Copy(lines); Copy("短い文");
            Ui(() => _box.Text = "");
            OpenTap();
            Size small = PanelSize();
            Tap(0x20); Sleep(500);
            Report("開いたままでSpaceを押すと広がり、もう一度で戻る", "True True " + small, (PanelSize().Width == 600) + " " + PanelTexts().Contains("5行目") + " " + new Func<Size>(() =>
            {
                Tap(DOWN); Sleep(400); Shot("large-text");
                Tap(DOWN); Sleep(900); Shot("large-image");
                Tap(0x20); Sleep(400);
                return PanelSize();
            })());
            Tap(0x20); Sleep(400); Type("58行目"); Sleep(700); Shot("large-search");
            Report("検索しながらでも広げられ、当たった所が見える", "True", PanelTexts().Contains("…").ToString());
            for (int i = 0; i < 6; i++) Tap(0x08);
            Sleep(400); Tap(0x20); Sleep(400);
            Type("文 短"); Sleep(400);
            Report("検索の途中の空白では広がらない", "文 短 " + small, SearchText() + " " + PanelSize());
            CloseAll();
            Check("押している間もSpaceで広がり、離すと貼り付く", lines, () =>
            {
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Tap(0x20); Sleep(300); Tap('V'); Sleep(400);
                Shot("large-hold");
                Up(ALT);
            });
            Ui(() => _box.Text = "");
            Focus();
            OpenTap();
            Report("次に開くと、いつもの大きさ", small, PanelSize());
            CloseAll();
            Check("普通のSpaceは、閉じた後も打てる", "a b", () => Type("a b"));

            Copy(new string('長', 300000) + "終わり");
            OpenTap(); Sleep(300);
            var time = Stopwatch.StartNew();
            Tap(0x20);
            Sleep(30);
            long wait = Responds();
            Console.WriteLine("      30万文字を大きく表示 " + time.ElapsedMilliseconds + "ms " + wait + "ms");
            Sleep(500); Shot("large-long");
            Report("とても長い文でも固まらない", true, wait < 700);
            CloseAll();
        });

        Try("書式なしで貼り付け", () =>
        {
            string MenuNames() => string.Join("|", AutomationElement.RootElement.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)).Cast<AutomationElement>().Select(m => m.Current.Name));
            string Menu() { OpenTap(); Invoke("その他"); Sleep(600); string names = MenuNames(); Tap(ESC); Sleep(200); CloseAll(); return names; }
            bool Styled() => Ui(() => Clipboard.ContainsData(DataFormats.Html));
            void Bold() => SetData(DataFormats.UnicodeText, "太字の文", DataFormats.Html, "Version:0.9\r\n<b>太字の文</b>");
            CloseAll();
            Bold();
            string menu = Menu(); Console.WriteLine("      その他: " + menu);
            Report("書式の付いたコピーには「書式なしで貼り付け」が出る", true, menu.Contains("書式なしで貼り付け"));
            Report("メニューの並びは、貼り付け・貼って改行・書式なしで貼り付け", "貼り付け|貼って改行|書式なしで貼り付け", string.Join("|", menu.Split('|').Take(3)));
            Check("ふつうに貼ると、書式は付いたまま", "太字の文", () => { OpenTap(); Tap(ENTER); });
            Report("クリップボードに書式が残る", true, Styled());
            Check("Ctrl+Shift+Vなら、書式なしで貼る", "太字の文", () => { OpenTap(); Down(CTRL); Down(SHIFT); Tap('V'); Up(SHIFT); Up(CTRL); });
            Report("クリップボードは文字だけになる", false, Styled());
            Report("履歴は増えない", 1, Stored().Count(c => c.Text == "太字の文"));
            Copy("書式のない文");
            Report("書式のないコピーには出さない", false, Menu().Contains("書式なし"));
            Bold();
            string before = "", after = "";
            Check("Altを押したまま N を押して離すと、書式なしで貼る", "太字の文", () =>
            {
                HoldOpen(); Tap('V'); Tap('B'); Sleep(300);
                before = PanelTexts() + "|" + PanelButtons(); Shot("plain-switch-1");
                Tap('N'); Sleep(300);
                after = PanelTexts() + "|" + PanelButtons(); Shot("plain-switch-2");
                Up(ALT);
            });
            Console.WriteLine("      N の前: " + before + "\n      N の後: " + after);
            Report("書式の付いたものを選ぶと「離すと貼り付け」と「N 書式なし」が出る", "True True", before.Contains("離すと貼り付け") + " " + before.Split('|').Contains("書式なし"));
            Report("N を押すと「離すと書式なし」と「書式付き」に変わる", "True True", after.Contains("離すと書式なし") + " " + after.Split('|').Contains("書式付き"));
            Report("（押したまま）クリップボードは文字だけになる", false, Styled());
            Bold();
            Check("N をもう一度押すと、書式付きに戻る", "太字の文", () => { HoldOpen(); Tap('V'); Tap('B'); Tap('N'); Sleep(150); Tap('N'); Sleep(300); Up(ALT); });
            Report("（N を2回）クリップボードに書式が残る", true, Styled());
            Check("N の後で別の行に移ると、切り替えは戻る", "太字の文", () => { HoldOpen(); Tap('V'); Tap('B'); Tap('N'); Sleep(150); Tap('V'); Tap('B'); Sleep(300); Up(ALT); });
            Report("（移った後）クリップボードに書式が残る", true, Styled());
            Check("N の後、Enter でも書式なしで貼る", "太字の文", () => { HoldOpen(); Tap('V'); Tap('B'); Tap('N'); Sleep(150); Tap(ENTER); Sleep(300); Up(ALT); });
            Report("（Enter）クリップボードは文字だけになる", false, Styled());
            Copy("書式のない文");
            string plainRow = "";
            Check("書式のないものでは、N の案内は出ず、N を押してもふつうに貼る", "書式のない文", () =>
            {
                HoldOpen(); Tap('V'); Tap('B'); Sleep(300); plainRow = PanelTexts() + "|" + PanelButtons(); Tap('N'); Sleep(200); Up(ALT);
            });
            Report("（書式なし）「書式なし」の案内は出ない", false, plainRow.Split('|').Contains("書式なし"));
            CloseAll();
        });

        Stay();
        Backups();
    }

    // ======== かんたんモード ========

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);

    /// <summary>常駐アイコンの右クリックから設定を開く。かんたんモードの画面には、設定のボタンがない。</summary>
    private static IntPtr SettingsFromTray()
    {
        Focus();
        AllowSetForegroundWindow(-1);       // 本物のクリックなら、coppe は前面に出られる
        PostMessage(FindWindow(null, "coppe"), 0x8001, IntPtr.Zero, (IntPtr)0x0205);
        Sleep(900);
        Tap(DOWN); Tap(DOWN); Tap(DOWN); Tap(ENTER);
        IntPtr window = WaitWindow("coppe の設定");
        if (window == IntPtr.Zero) throw new Exception("設定が開かない");
        Sleep(600);
        return window;
    }

    private static void Easy()
    {
        StartCoppe();
        CloseAll();
        Copy("https://www.example.com/access?from=1"); CopyPicture("写真のかわり"); Copy("000-0000-0000"); Copy("来週の土曜日、10時に駅の改札で待っています。");

        Try("設定で切り替える", () =>
        {
            IntPtr window = SettingsFromTray();
            Shot("easy-settings");
            AutomationElement box = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
            ((TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            Press(window, "保存"); Sleep(800);
            Report("設定を保存すると残る", true, File.ReadAllText(Path.Combine(_data, "settings.ini")).Contains("Easy=1"));
        });

        Try("かんたんモード", () =>
        {
            void Row(int n)
            {
                var rows = AutomationElement.FromHandle(FindWindow(null, "coppe パネル")).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                var place = rows[n].Current.BoundingRectangle;
                Click((int)(place.Left + place.Width / 2), (int)(place.Top + place.Height / 2));
                Sleep(500);
            }
            void Open() { Down(ALT); Tap('V'); WaitPanel(true); Sleep(500); Up(ALT); Sleep(700); }

            Check("Altを離しても、貼り付かずに開いたまま", "", () =>
            {
                Open(); Shot("easy-open");
                if (!PanelVisible()) throw new Exception("閉じてしまった");
                Tap(ESC); Sleep(300);
            });
            OpenTap(); Sleep(400);
            string texts = PanelTexts();
            Console.WriteLine("      " + texts);
            Report("ふだんの言葉で並び、キーの案内は出ない", "True True True True False False", texts.Contains("貼りたいものを押してください") + " " + texts.Contains("さっきコピー") + " "
                + texts.Contains("写真") + " " + texts.Contains("example.com/access") + " " + texts.Contains("検索") + " " + texts.Contains("離すと"));
            Report("大きさは540×556", new Size(540, 556), PanelSize());
            CloseAll();
            Check("押すだけで貼れる", "000-0000-0000", () => { Open(); Row(1); });
            Check("Enterなら一番新しいもの", "来週の土曜日、10時に駅の改札で待っています。", () => { Open(); Tap(ENTER); });
            Check("矢印でも選べる", "000-0000-0000", () => { Open(); Tap(DOWN); Tap(ENTER); });
            Check("「閉じる」で、何も貼らずに元のアプリへ戻る", "x", () => { Open(); Invoke("閉じる"); Sleep(500); Type("x"); });
            Check("もう一度Alt+Vを押しても閉じる", "", () => { Open(); Down(ALT); Tap('V'); Up(ALT); Sleep(500); if (PanelVisible()) throw new Exception("閉じない"); });
            Check("ほかのキーを押しても、消えたり変わったりしない", "来週の土曜日、10時に駅の改札で待っています。", () =>
            {
                Open(); int before = Stored().Count;
                Type("abcpex"); Tap(0x20); Tap(0x2E); Down(CTRL); Tap(0x2E); Tap('E'); Tap('P'); Tap('S'); Up(CTRL); Sleep(400);
                Click(Cursor.Position.X, Cursor.Position.Y, 8); Sleep(300);
                if (Stored().Count != before || Stored().Any(c => c.Pinned)) throw new Exception("変わった");
                Tap(ENTER);
            });
            int images = 0;
            Open(); Row(2); Ui(() => images = Clipboard.ContainsImage() ? 1 : 0);
            Report("写真も押して選べる", 1, images);

            Open(); ((SelectionItemPattern)Find("登録済み", ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); Sleep(400); Shot("easy-empty"); CloseAll();
            _coppe.Kill(); _coppe.WaitForExit();
            using (var store = new ClipStore(_data, DataKey.LoadOrCreate(_data, out _)))
            {
                store.SaveSnippet(new Clip { Kind = ClipKind.Text, Title = "自宅の住所", Text = "〒000-0000 ○○県○○市○○町1-2-3" });
                store.SaveSnippet(new Clip { Kind = ClipKind.Text, Title = "お礼の文", Text = "{{宛名}}さま　いつもありがとうございます。" });
                store.SaveSnippet(new Clip { Kind = ClipKind.Text, Text = "名前のない文\r\n2行目" });
            }
            StartCoppe();
            Check("登録したものを押して貼れる", "〒000-0000 ○○県○○市○○町1-2-3", () =>
            {
                Open(); Tap(TAB); Sleep(400); Shot("easy-snippets");
                string shown = PanelTexts();
                if (!shown.Contains("（宛名）さま") || shown.Contains("{{")) throw new Exception("穴の見え方: " + shown);
                Row(0);
            });
            Check("穴埋めのある文も使える", "花子さま　いつもありがとうございます。", () =>
            {
                Open(); Tap(TAB); Sleep(400); Row(1); Type("花子"); Sleep(300); Shot("easy-fill"); Tap(ENTER);
            });
            Report("キーが残らない", "", StuckKeys());

            // 登録、直す、消す
            void Select(string name) { ((SelectionItemPattern)Find(name, ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); Sleep(400); }
            Clip Saved(string title) => Stored().FirstOrDefault(c => c.IsSnippet && c.Title == title);
            Copy("090-0000-0000");
            Check("コピーしたものを、その場で登録できる", "090-0000-0000", () =>
            {
                Open(); Tap(TAB); Sleep(400); Invoke("＋ 登録する"); Sleep(700); Shot("easy-add");
                Type("花子の電話"); Invoke("さっきコピーしたものを入れる"); Sleep(300); Shot("easy-added");
                Invoke("登録する"); Sleep(600); Shot("easy-added-list");
                Row(3);
            });
            Report("名前と内容が残る", "090-0000-0000", Saved("花子の電話")?.Text);
            Open(); Tap(TAB); Sleep(400); Invoke("＋ 登録する"); Sleep(700);
            Type("花子の電話"); Invoke("さっきコピーしたものを入れる"); Sleep(300);
            Invoke("登録する"); Sleep(500); Shot("easy-same-name");
            Report("同じ名前があれば、「〜 2」を入れて確かめる", "花子の電話 2 True False",
                FieldValue("名前") + " " + PanelTexts().Contains("同じ名前があります。この名前で登録しますか？") + " " + (Saved("花子の電話 2") != null));
            Invoke("登録する"); Sleep(600);
            Report("もう一度押すと、その名前で登録する", "090-0000-0000 1", Saved("花子の電話 2")?.Text + " " + Stored().Count(c => c.IsSnippet && c.Title == "花子の電話"));
            CloseAll();
            Open(); Tap(TAB); Sleep(400); Invoke("＋ 登録する"); Sleep(700); Type("空のまま"); Invoke("登録する"); Sleep(300);
            Report("内容が空なら登録しない", "True True", Find("登録する", ControlType.Button) != null && PanelVisible() ? "True " + (Saved("空のまま") == null) : "閉じた");
            SetField("内容", new string('長', 100001)); Sleep(300);
            Invoke("登録する"); Sleep(500);
            Report("10万文字を超えると登録しない（登録すると直すことも消すこともできなくなるため）", "True True",
                (Find("登録する", ControlType.Button) != null && PanelVisible()) + " " + (Saved("空のまま") == null));
            SetField("内容", ""); Sleep(200);
            Tap(ESC); Sleep(400); Shot("easy-discard");
            Report("打った後にEscを押すと、確かめる", true, PanelTexts().Contains("変更を保存せずに戻りますか？"));
            Tap(ENTER); Sleep(400);
            Report("確かめでそのままEnterなら、続けて書ける", "True False", PanelTexts().Contains("よく使うものを登録") + " " + PanelTexts().Contains("変更を保存せずに戻りますか？"));
            Tap(ESC); Sleep(400); Invoke("保存せずに戻る"); Sleep(400);
            Report("「保存せずに戻る」で一覧に戻る", true, PanelTexts().Contains("貼りたいものを押してください"));
            CloseAll(); Open(); Tap(TAB); Sleep(400); Invoke("＋ 登録する"); Sleep(700); Tap(ESC); Sleep(400);
            Report("何も書いていなければ、Escですぐ一覧に戻る", true, PanelTexts().Contains("貼りたいものを押してください"));
            CloseAll();

            void FixRow(int n)
            {
                var buttons = AutomationElement.FromHandle(FindWindow(null, "coppe パネル")).FindAll(TreeScope.Descendants,
                    new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.NameProperty, "編集")));
                var place = buttons[n].Current.BoundingRectangle;
                Click((int)(place.Left + place.Width / 2), (int)(place.Top + place.Height / 2)); Sleep(700);
            }
            Check("「編集」を押しても貼り付かず、直せる", "", () =>
            {
                Open(); Tap(TAB); Sleep(400); FixRow(3); Shot("easy-fix");
                Tap(0x23); Type("番号"); Tap(ENTER); Tap(0x23); Down(CTRL); Tap(0x23); Up(CTRL); Type("（夜）"); Sleep(200);
                Invoke("保存する"); Sleep(600); CloseAll();
            });
            Report("直した内容が残る", "090-0000-0000（夜）", Saved("花子の電話番号")?.Text);
            int before2 = Stored().Count;
            Open(); Tap(TAB); Sleep(400); FixRow(3); Invoke("消す"); Sleep(400); Shot("easy-ask");
            Tap(ENTER); Sleep(400);
            Report("確認でそのままEnterを押しても消えない", before2 + " True", Stored().Count + " " + PanelTexts().Contains("登録したものを編集"));
            Invoke("消す"); Sleep(400); Invoke("本当に消す"); Sleep(500);
            Report("確認してから消える", (before2 - 1) + " True", Stored().Count + " " + (Saved("花子の電話番号") == null));
            CloseAll();

            // 設定
            Open(); Invoke("設定"); Sleep(500); Shot("easy-set");
            Select("もっと大きい"); Sleep(400); Shot("easy-set-large");
            Report("もっと大きくできる（低い画面では、高さは入る分だけ）", "675 True", PanelSize().Width + " " + (PanelSize().Height >= 560));
            Invoke("戻る"); Sleep(300); Shot("easy-large"); CloseAll();
            Check("大きくしたままでも貼れる", "090-0000-0000", () => { Open(); Row(0); });
            Open(); Tap(TAB); Sleep(400); Shot("easy-large-snippets"); CloseAll();
            Report("大きさが設定に残る", true, File.ReadAllText(Path.Combine(_data, "settings.ini")).Contains("EasyLarge=1"));
            Open(); Invoke("設定"); Sleep(400); Select("大きい"); Select("はい");
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                Report("起動時に始める", true, run.GetValue("coppe") != null);
            Select("いいえ");
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                Report("起動時に始めない", true, run.GetValue("coppe") == null);
            Invoke("くわしい設定");
            IntPtr more = WaitWindow("coppe の設定");
            Report("くわしい設定が開く", "True False", (more != IntPtr.Zero) + " " + PanelVisible());
            Press(more, "戻る"); Sleep(900); Shot("easy-set-back");
            Report("くわしい設定から戻ると、かんたんモードの設定に戻る", "True True", PanelVisible() + " " + PanelTexts().Contains("文字の大きさ"));
            Invoke("戻る"); Sleep(400);
            Report("もう一度戻ると、一覧に戻る", "True True", PanelVisible() + " " + PanelTexts().Contains("貼りたいものを押してください"));
            CloseAll();
            Check("くわしい設定から戻った後も、押せば元のアプリに貼れる", "来週の土曜日、10時に駅の改札で待っています。", () =>
            {
                Open(); Invoke("設定"); Sleep(400); Invoke("くわしい設定"); Press(WaitWindow("coppe の設定"), "戻る"); Sleep(900); Invoke("戻る"); Sleep(500); Row(FirstNew());
            });

            // 低い画面でも「閉じる」まで見える
            Ui(() => { _form.Location = new Point(40, 300); });
            Open(); Shot("easy-low"); CloseAll();
            Ui(() => { _form.Location = new Point(40, 30); });

            IntPtr window = SettingsFromTray();
            AutomationElement box = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
            ((TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            Press(window, "保存"); Sleep(800);
            Check("元に戻すと、離して貼り付けられる", "来週の土曜日、10時に駅の改札で待っています。", () => { Pick(FirstNew()); });
            HoldOpen(); Shot("easy-back"); Report("元の画面と大きさに戻る", "True " + new Size(440, 470), PanelTexts().Contains("離すと貼り付け") + " " + PanelSize()); Tap(ESC); Up(ALT);
        });
    }

    /// <summary>一覧の中で、「来週の」で始まる履歴が上から何番目か。</summary>
    private static int FirstNew() => Stored().Where(c => !c.IsSnippet).ToList().FindIndex(c => c.Text.StartsWith("来週の"));

    // ======== 文字の読み取り ========

    private const string RegionTitle = "coppe 読み取る所を囲む";

    /// <summary>from から to まで、左ボタンを押したまま動かす。</summary>
    private static void Drag(Point from, Point to)
    {
        SetCursorPos(from.X, from.Y); Sleep(60);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(60);
        for (int i = 1; i <= 8; i++) { SetCursorPos(from.X + (to.X - from.X) * i / 8, from.Y + (to.Y - from.Y) * i / 8); Sleep(20); }
    }

    private static void Drop() { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);

    private static int Readers() => Process.GetProcessesByName("coppe").Count(p => p.Id != _coppe.Id);

    /// <summary>クリップボードの文字が before から変わるのを待つ。</summary>
    private static string WaitText(string before, int ms = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            string now = null;
            try { now = Ui(() => Clipboard.GetText()); } catch (Exception) { }
            if (!string.IsNullOrEmpty(now) && now != before) { Console.WriteLine("      読み取りまで " + sw.ElapsedMilliseconds + "ms"); return now; }
            Sleep(30);
        }
        return before;
    }

    private static void CopyPicture(string text)
    {
        Ui(() =>
        {
            using (var b = new Bitmap(700, 120))
            using (Graphics g = Graphics.FromImage(b))
            using (var font = new Font("Yu Gothic UI", 20, GraphicsUnit.Pixel))
            {
                g.Clear(Color.White);
                g.DrawString(text, font, Brushes.Black, 30, 40);
                Clipboard.SetDataObject(b, true, 10, 50);
            }
        });
        Sleep(400);
    }

    private static void Read()
    {
        // 日本語の読み取りが入っていない検証機では、英語だけ確かめる
        bool japanese = Environment.GetEnvironmentVariable("COPPE_OCR_JA") == "1";
        string words = japanese ? "お知らせは画面から選べません" : "This message cannot be selected";
        StartCoppe();
        CloseAll();
        Copy("前からあるもの");
        Rectangle box = Ui(() => _box.RectangleToScreen(_box.ClientRectangle));
        Point from = new Point(box.Left + 1, box.Top + 1), to = new Point(box.Left + 420, box.Top + 44);

        Try("画面の文字", () =>
        {
            void OpenRegion()
            {
                CloseAll();
                HoldOpen(); Tap('S'); Sleep(100); Up(ALT);
                if (WaitWindow(RegionTitle) == IntPtr.Zero) throw new Exception("囲む画面が出ない");
                Sleep(500);
            }
            string Squeeze(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

            Focus(); Ui(() => { _box.Text = words + "\r\n\r\n\r\n"; _box.Select(_box.TextLength, 0); });   // 点滅するカーソルを文字から離す
            HoldOpen(); Shot("read-hint"); Tap('X'); Up(ALT); Sleep(300);
            OpenRegion(); Shot("read-open");
            Drag(from, to); Sleep(150); Shot("read-drag");
            Drop();
            string got = WaitText("前からあるもの");
            got = Squeeze(got) == "" ? "" : got;
            Console.WriteLine("      読み取り: " + got);
            // 読み間違いは1文字まで許す。端の文字が抜けていないこと
            string want = Squeeze(words), have = Squeeze(got);
            Report("囲んだ所の文字がクリップボードに入る", true, have.Length == want.Length && have.Zip(want, (a, b) => a == b ? 0 : 1).Sum() <= 1);
            Sleep(700); Shot("read-done");
            Report("囲んだ後は、一覧がもう一度出て、読み取ったものが選ばれている", "True True coppe パネル", PanelVisible() + " " + (VisibleRows().Count > 0 && PanelButtons().Contains("貼り付け")) + " " + Title());
            Report("読み取った文字が履歴の先頭に入る", got, Top());
            Report("読み取り用のプロセスが残らない", 0, Readers());
            void ReadAgain()
            {
                Ui(() => { _box.Text = words + "\r\n\r\n\r\n"; _box.Select(_box.TextLength, 0); }); Ui(() => Clipboard.SetDataObject("もう一度", true, 10, 50)); Sleep(400);
                OpenRegion(); Drag(from, to); Drop(); WaitText("もう一度"); WaitPanel(true); Sleep(600);
                Ui(() => _box.Text = "");
            }
            // Check は最初に元のアプリを前面に戻す（一覧は閉じる）ので、読み取りも中でやる
            Check("そのままEnterで、元のアプリに貼り付けられる", got, () => { ReadAgain(); Tap(ENTER); });
            Report("貼り付けた後は、元のアプリに戻る", "貼り付け先", Title());
            Check("すぐにCtrl+Vでも、元のアプリに貼り付けられる", got, () => { ReadAgain(); Down(CTRL); Tap('V'); Up(CTRL); });
            Check("ボタンでも、元のアプリに貼り付けられる", got, () => { ReadAgain(); Invoke("貼り付け"); });
            ReadAgain();
            Click(box.Right - 30, box.Top + 60); Sleep(700);
            Report("ほかの所を押せば閉じて、コピーしたものは残る", "False " + got, PanelVisible() + " " + Ui(() => Clipboard.GetText()));
            // 前からあるものと同じ文字を読んだときは、直しても前のものは消さない
            ReadAgain(); Invoke("編集"); Sleep(500); Type("~"); Invoke("保存"); Sleep(500);
            Report("前からあったものは、直しても消えない", got + "~ / " + got, string.Join(" / ", Stored().Take(2).Select(c => c.Text)));
            Down(CTRL); Tap(0x2E); Sleep(300); Tap(0x2E); Up(CTRL); Sleep(300); CloseAll();
            Report("2つとも消した", false, Stored().Any(c => c.Text.StartsWith(got)));
            ReadAgain();
            Invoke("編集"); Sleep(500);
            Report("読み間違いを、その場で直せる", got, ((ValuePattern)Find("内容", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).Current.Value);
            Shot("read-edit");
            Type("!"); Invoke("保存"); Sleep(500);
            var after = Stored().Select(c => c.Text).ToList();
            Report("読み取った直後に直すと、読み間違いの方は残らない", "True False", (after[0] == got + "!") + " " + after.Contains(got));
            Invoke("編集"); Sleep(500); Type("?"); Down(CTRL); Tap('S'); Up(CTRL); Sleep(500);
            after = Stored().Select(c => c.Text).ToList();
            Report("もう一度直しても、1件のまま", "True False", (after[0] == got + "!?") + " " + after.Contains(got + "!"));
            CloseAll();
            OpenTap(); Sleep(300); Invoke("編集"); Sleep(400); Type("."); Invoke("保存"); Sleep(500);
            after = Stored().Select(c => c.Text).ToList();
            Report("開き直した後の編集では、元のコピーも残る", got + "!?. / " + got + "!?", after[0] + " / " + after[1]);
            CloseAll();
            Ui(() => { _box.Text = words + "\r\n\r\n\r\n"; _box.Select(_box.TextLength, 0); });

            // coppe が一瞬もたついている間に、囲み終わってしまった場合
            foreach (int _ in new[] { 1, 2, 3 })
            {
                Ui(() => Clipboard.SetDataObject("もたつく前", true, 10, 50)); Sleep(400);
                OpenRegion();
                NtSuspendProcess(_coppe.Handle);
                try { Drag(from, to); Drop(); SetCursorPos(to.X + 60, to.Y + 60); Sleep(300); }
                finally { NtResumeProcess(_coppe.Handle); }
                string late = Squeeze(WaitText("もたつく前"));
                Console.WriteLine("      もたついた後: " + late);
                Report("もたついても、押した所から離した所までを読む", true, late.Length >= want.Length - 1 && late[0] == want[0] && late.Last() == want.Last());
                Sleep(500);
            }
            Ui(() => Clipboard.SetDataObject(got, true, 10, 50)); Sleep(400);

            Focus(); Ui(() => _box.Text = "");
            OpenRegion(); Tap(ESC); Sleep(1200);
            Report("Escでやめると、何も変わらない", got + " False 0 貼り付け先", Ui(() => Clipboard.GetText()) + " " + (FindWindow(null, RegionTitle) != IntPtr.Zero) + " " + Readers() + " " + Title());
            OpenRegion(); Drag(from, new Point(from.X + 2, from.Y + 2)); Drop(); Sleep(400);
            Report("押しただけなら、囲み直せるように待つ", true, FindWindow(null, RegionTitle) != IntPtr.Zero);
            Drag(to, from); Drop(); Sleep(2500);
            Report("文字のない所を囲んでも、クリップボードは変わらない", got + " 0", Ui(() => Clipboard.GetText()) + " " + Readers());
            Report("キーが残らない", "", StuckKeys());

            OpenTap(); Sleep(400); Shot("read-button"); Invoke("画面の文字をコピー");
            Report("ボタンからも囲む画面が出る", true, WaitWindow(RegionTitle) != IntPtr.Zero);
            Sleep(300); Tap(ESC); Sleep(500);
        });

        Try("画像の中の文字", () =>
        {
            string text = japanese ? "来週の懇親会は駅前の店です" : "Meeting room reserved Friday";
            string query = japanese ? "懇親会" : "reserved";
            CopyPicture(text); Copy("画像の後");
            Clip image = null;
            for (int i = 0; i < 100 && (image == null || image.Text.Length == 0); i++) { Sleep(200); image = Stored().FirstOrDefault(c => c.Kind == ClipKind.Image); }
            Console.WriteLine("      画像の文字: " + image?.Text);
            Report("コピーした画像の文字を、裏で読み取る", true, image != null && image.Text.Contains(query));
            OpenTap(); Ui(() => { }); SetSearch(query); Sleep(700); Shot("read-search");
            string texts = PanelTexts();
            Report("画像の中の文字で探せる", true, texts.Contains("画像") && texts.Contains(query) && !texts.Contains("画像の後"));
            CloseAll();

            if (japanese)
            {
                const string small = "じゃあ、ちょっとだけ3.4倍から4.6倍に、ゆっくり12.75まで";
                CopyPicture(small); Copy("小さい字の後");
                Clip fine = null;
                for (int i = 0; i < 100 && (fine == null || fine.Id == image.Id || fine.Text.Length == 0); i++) { Sleep(200); fine = Stored().FirstOrDefault(c => c.Kind == ClipKind.Image); }
                Report("小さい「ゃ」「っ」と小数点を正しく読む", small, fine?.Text.Replace(" ", ""));
            }

            // とても縦に長い画像（ページ全体を写したものなど）の、一番下
            Ui(() =>
            {
                using (var b = new Bitmap(900, 11000))
                using (Graphics g = Graphics.FromImage(b))
                using (var font = new Font("Yu Gothic UI", 20, GraphicsUnit.Pixel))
                {
                    g.Clear(Color.White);
                    for (int y = 40; y < 10900; y += 60) g.DrawString("line " + y, font, Brushes.Black, 30, y);
                    g.DrawString("Finally bottom", font, Brushes.Black, 300, 10900);
                    Clipboard.SetDataObject(b, true, 10, 50);
                }
            });
            Clip tall = null;
            for (int i = 0; i < 150 && (tall == null || tall.Text.Length == 0); i++) { Sleep(200); tall = Stored().FirstOrDefault(c => c.Height == 11000); }
            Report("縦に長い画像も、下まで読む", true, tall != null && tall.Text.Contains("bottom"));

            // 起動していない間に入っていた画像（前の版で記録したものなど）も読む
            CopyImage(); Sleep(300);
            CopyPicture(japanese ? "領収書の控え" : "Receipt copy"); Sleep(200);
            _coppe.Kill(); _coppe.WaitForExit(); Sleep(500);
            Report("coppeが急に終わっても、読み取り用のプロセスは残らない", 0, Process.GetProcessesByName("coppe").Length);
            StartCoppe(); Sleep(18000);
            List<Clip> images = Stored().Where(c => c.Kind == ClipKind.Image).ToList();
            Console.WriteLine("      画像 " + string.Join(" / ", images.Select(c => "「" + c.Text + "」")));
            Report("前からある画像も、起動した後に読む", (japanese ? 5 : 4) + " 0", images.Count + " " + images.Count(c => c.Text.Length == 0));
            Report("読み終わったら、読み取り用のプロセスは閉じる", 0, Readers());
            _coppe.Refresh();
            Console.WriteLine("      読み取りの後のメモリ 専有 " + _coppe.PrivateMemorySize64 / 1048576 + "MB");
            Report("読み取りの後も、常駐しているメモリは増えない", true, _coppe.PrivateMemorySize64 / 1048576 < 200);
        });
    }

    /// <summary>後から足す、高精度の読み取り。部品は、環境変数 COPPE_READ の場所にあるものを使う。</summary>
    private static void Fine()
    {
        string part = Environment.GetEnvironmentVariable("COPPE_READ"), inside = Path.Combine(_data, "coppe-read.onnx");
        bool japanese = Environment.GetEnvironmentVariable("COPPE_OCR_JA") == "1";
        string[] lines = japanese
            ? new[] { "じゃあ、ちょっとだけ待ってください。", "図3.4と表4.6を見比べると、約1.24倍です。", "キャッシュを削除して、もう一度お試しください。", "合計 12,980円（送料 660円）", "support@example.co.jp" }
            : new[] { "Please restart your computer now.", "Version 2.14.3 was released in March.", "Total 12,980 yen (tax 1,180 yen)", "support@example.co.jp" };
        string Squeeze(string t) => string.Concat((t ?? "").Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));

        Clip Picture(string[] rows, int size, int wait = 60)
        {
            var known = new HashSet<Guid>(Stored().Select(c => c.Id));
            Ui(() =>
            {
                using (var b = new Bitmap(760, rows.Length * size * 2 + 40))
                using (Graphics g = Graphics.FromImage(b))
                using (var font = new Font("Yu Gothic UI", size, GraphicsUnit.Pixel))
                {
                    g.Clear(Color.White);
                    for (int i = 0; i < rows.Length; i++) g.DrawString(rows[i], font, Brushes.Black, 20, 20 + i * size * 2);
                    Clipboard.SetDataObject(b, true, 10, 50);
                }
            });
            Clip clip = null;
            for (int i = 0; i < wait * 5 && (clip == null || clip.Text.Length == 0); i++) { Sleep(200); clip = Stored().FirstOrDefault(c => c.Kind == ClipKind.Image && !known.Contains(c.Id)); }
            return clip;
        }
        int Right(string[] rows, string text) => rows.Count(r => Squeeze(text).Contains(Squeeze(r)));

        StartCoppe();
        CloseAll();
        Copy("最初");
        Try("部品を入れる", () =>
        {
            Clip plain = Picture(lines, 14);
            Console.WriteLine("      標準: " + plain?.Text.Replace("\r\n", " | "));
            Console.WriteLine("      正しく読めた行 " + Right(lines, plain?.Text) + "/" + lines.Length);

            Focus();
            IntPtr settings = OpenSettingsWindow();
            Shot("fine-before");
            Report("初めは標準", true, WindowTexts(settings).Contains("標準"));
            string junk = Path.Combine(_data, "junk.onnx");
            File.WriteAllBytes(junk, new byte[2000000]);
            void Choose(string file)
            {
                Press(settings, "高精度の部品を追加"); WaitWindow("高精度の部品を選ぶ"); Sleep(2000);      // 遅いと、打った初めの文字が抜ける
                for (int i = 0; i < 2; i++) { Down(CTRL); Tap('A'); Up(CTRL); Sleep(200); Type(file); Sleep(1200); }     // 読み込み中に打った分は抜けるので、打ち直す
                Tap(ENTER);
            }
            Choose(junk);
            Report("関係のないファイルは断る", "True False", Told(settings, "部品を追加できませんでした").Contains("coppe の部品ではない") + " " + File.Exists(inside));
            // 途中で切れたファイル。終わりの出典だけは正しい
            byte[] whole = File.ReadAllBytes(part);
            File.WriteAllBytes(junk, whole.Skip(whole.Length - 5000000).ToArray());
            Choose(junk);
            Report("壊れた部品は入れない", "True False", Told(settings, "部品を追加できませんでした").Contains("動きませんでした") + " " + File.Exists(inside));
            Choose(part);
            for (int i = 0; i < 150 && !WindowTexts(settings).Contains("標準に戻す"); i++) Sleep(200);
            Shot("fine-after");
            Report("入れると高精度になる", "True True False", WindowTexts(settings).Contains("標準に戻す") + " " + File.Exists(inside) + " " + File.Exists(inside + ".tmp"));
            Press(settings, "戻る"); Sleep(500); CloseAll();
        });

        Try("高精度で読む", () =>
        {
            foreach (int size in new[] { 12, 15, 20 })
            {
                Clip fine = Picture(lines, size);
                Console.WriteLine("      高精度 " + size + ": " + fine?.Text.Replace("\r\n", " | "));
                Report("行をまちがえずに読む（" + size + "ドット）", true, Right(lines, fine?.Text) >= lines.Length - 1);
                if (size == 20) Report("行の分かれ方を保つ", lines.Length, fine?.Text.Split('\n').Length);
            }

            Focus(); Ui(() => { _box.Text = lines[0] + "\r\n\r\n\r\n"; _box.Select(_box.TextLength, 0); });
            Rectangle box = Ui(() => _box.RectangleToScreen(_box.ClientRectangle));
            string before = Ui(() => { Clipboard.SetDataObject("囲む前", true, 10, 50); return "囲む前"; }); Sleep(500);
            HoldOpen(); Tap('S'); Sleep(100); Up(ALT);
            if (WaitWindow(RegionTitle) == IntPtr.Zero) throw new Exception("囲む画面が出ない");
            Sleep(1500);
            Drag(new Point(box.Left + 1, box.Top + 1), new Point(box.Left + 420, box.Top + 44)); Drop();
            Stopwatch time = Stopwatch.StartNew();
            string got = WaitText(before, 40000);
            Console.WriteLine("      囲んでから " + time.ElapsedMilliseconds + "ms: " + got);
            Report("囲んだ所を高精度で読む", Squeeze(lines[0]), Squeeze(got));
            Sleep(800); Shot("fine-region"); CloseAll();

            string[] many = Enumerable.Range(0, 40).Select(i => lines[i % lines.Length]).ToArray();
            time.Restart();
            Clip page = Picture(many, 16, 90);
            Console.WriteLine("      40行 " + time.ElapsedMilliseconds + "ms、行数 " + page?.Text.Split('\n').Length);
            Report("文字の多い画像も最後まで読む", true, page != null && page.Text.Split('\n').Length >= 39);
            Clip empty = Picture(new[] { "" }, 20, 6);
            Report("文字のない画像でも止まらない", "", empty?.Text.Trim());
            Clip after = Picture(new[] { lines[1] }, 18);
            Report("その後も読める", true, Right(new[] { lines[1] }, after?.Text) == 1);
            Sleep(2500);
            Report("読み取り用のプロセスが残らない", 0, Readers());
            _coppe.Refresh();
            Report("常駐しているメモリは増えない", true, _coppe.PrivateMemorySize64 / 1048576 < 200);
        });

        Try("部品が壊れたとき", () =>
        {
            byte[] whole = File.ReadAllBytes(inside);
            File.WriteAllBytes(inside, whole.Take(3000000).ToArray());
            Clip clip = Picture(new[] { "Meeting room reserved Friday" }, 20);
            Report("標準の読み取りで続ける", true, clip != null && clip.Text.Contains("reserved"));
            File.WriteAllBytes(inside, whole);
        });

        Try("標準に戻す", () =>
        {
            IntPtr settings = OpenSettingsWindow();
            Press(settings, "標準に戻す"); Sleep(800); Tap(ENTER); Sleep(800);
            Report("部品が消えて、標準に戻る", "True False", WindowTexts(settings).Contains("高精度の部品を追加") + " " + File.Exists(inside));
            Press(settings, "戻る"); Sleep(500); CloseAll();
        });
    }

    /// <summary>一覧に見えている行を、上から順に。</summary>
    private static List<KeyValuePair<string, Rectangle>> VisibleRows()
    {
        // スクロールしている間は、読む直前に部品が片付けられて読めないことがある。読み直す
        for (int i = 0; ; i++)
        {
            try { return ReadRows(); }
            catch (Exception e) when (i < 5 && (e is ElementNotAvailableException || e is InvalidOperationException)) { Sleep(30); }
        }
    }

    private static List<KeyValuePair<string, Rectangle>> ReadRows()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var list = panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        System.Windows.Rect frame = list.Current.BoundingRectangle;
        // 1回の問い合わせでまとめて読む。1行ずつ読むと、スクロールしている間は、読んでいるうちに位置が進んだり行がなくなったりする
        var ask = new CacheRequest();
        ask.Add(AutomationElement.NameProperty);
        ask.Add(AutomationElement.BoundingRectangleProperty);
        AutomationElementCollection rows;
        using (ask.Activate()) rows = list.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        return rows.Cast<AutomationElement>().Select(e => new { e.Cached.Name, Box = e.Cached.BoundingRectangle })
            .Where(e => !e.Box.IsEmpty && e.Box.Bottom > frame.Top + 8 && e.Box.Top < frame.Bottom - 8)
            .OrderBy(e => e.Box.Top)
            .Select(e => new KeyValuePair<string, Rectangle>(e.Name, new Rectangle((int)e.Box.Left, (int)e.Box.Top, (int)e.Box.Width, (int)e.Box.Height))).ToList();
    }

    /// <summary>ピン留めの境目と、マウスでの付け外し、スクロールの量。</summary>
    /// <summary>
    /// パネルを何度開いても、欠けずに全部描かれる。
    /// 隠してまた出したときに、一部しか描かれず後ろの窓が透けることがあった（開いた回の約2.5%。Alt を押したままでは約0.7%）。
    /// たまにしか起きないので、何度も開いて確かめる。
    /// </summary>
    private static void PanelPainted()
    {
        CloseAll();
        Focus();
        OpenTap();
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        CloseAll(); Sleep(300);
        // パネルの左端の余白は、行を選んでいても、いつも地の色（白）。白くない所が、描かれていない所
        string Look()
        {
            var line = new StringBuilder();
            using (var b = new Bitmap(1, r.Bottom - r.Top))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Left + 4, r.Top, 0, 0, b.Size);
                for (int y = 60; y < b.Height - 50; y += 10) { Color c = b.GetPixel(0, y); line.Append(c.R + c.G + c.B > 750 ? '.' : '#'); }
            }
            return line.ToString();
        }
        string behind = Look();
        Report("（試験の用意）パネルの後ろは白くないので、欠けていれば分かる", true, behind.Count(c => c == '#') >= 15);

        int bad = 0;
        void Check(string when, int round)
        {
            string seen = Look();
            if (!seen.Contains('#')) return;
            Console.WriteLine("      欠け " + when + " " + round + "回目 " + seen);
            if (++bad <= 2) Shot("panel-partial");
        }
        for (int i = 1; i <= 100; i++)
        {
            Focus(); OpenTap();
            Check("短く押して開いた", i);
            CloseAll(); Sleep(100);
        }
        for (int i = 1; i <= 40; i++)
        {
            Focus();
            Down(ALT); Tap('V'); WaitPanel(true); Sleep(600);
            Check("押したまま", i);
            Tap('X'); Sleep(100); Up(ALT); Sleep(200);
            CloseAll();
        }
        Report("パネルを140回開いても、欠けずに全部描かれる", 0, bad);
    }

    private static void Pins()
    {
        string First() => VisibleRows()[0].Key;
        void Hover(Point p) { SetCursorPos(p.X - 20, p.Y + 3); Sleep(60); SetCursorPos(p.X - 8, p.Y); Sleep(60); SetCursorPos(p.X, p.Y); Sleep(250); }
        Point PinOf(string name) { Rectangle b = VisibleRows().First(r => r.Key == name).Value; return new Point(b.Left + 22, b.Bottom - 25); }
        void ClickPin(string name) { Point p = PinOf(name); Hover(p); Click(p.X, p.Y); Sleep(500); }
        void Wheel(int notches) { mouse_event(0x0800, 0, 0, unchecked((uint)(notches * 120)), UIntPtr.Zero); Sleep(350); }
        string Pinned() => string.Join(" ", Stored().Where(c => c.Pinned).Select(c => c.Text));

        StartCoppe();
        CloseAll();
        foreach (string t in new[] { "いち", "に", "さん", "よん", "ご" }) Copy(t);
        Try("パネルが欠けずに描かれる", PanelPainted);
        Try("少ない件数", () =>
        {
            Focus(); Ui(() => _box.Text = "");
            OpenTap(); Sleep(300);
            Report("ピン留めがなければ、境目の線もない", false, PanelButtons().Contains("件"));
            Hover(PinOf("さん")); Shot("pin-hover");
            ClickPin("さん");
            Report("左端を押すと、貼り付けずにピン留めする", "さん  True", Pinned() + " " + Ui(() => _box.Text) + " " + PanelVisible());
            Report("ピン留めしても、新しいコピーが一番上のまま", "ご よん に いち", string.Join(" ", VisibleRows().Select(r => r.Key)));
            Shot("pin-few");
            ClickPin("いち");
            CloseAll();
            OpenTap(); Sleep(400);
            Report("件数が少なくても、開いたときは新しいコピーが一番上", "ご", First());
            Report("境目に件数を出す", true, PanelButtons().Contains("ピン留め 2件"));
            Hover(PinOf("よん")); Wheel(3);
            Report("上にスクロールすると、ピン留めが出る", "さん いち", string.Join(" ", VisibleRows().Take(2).Select(r => r.Key)));
            Shot("pin-up");
            ClickPin("いち");
            Report("ピン留めの所を押すと、外れる", "さん", Pinned());
            CloseAll();
            Check("一番上の新しいコピーを、そのまま貼れる", "ご", () => { HoldOpen(); Shot("pin-hold"); Up(ALT); });
            Check("Bで、ピン留めしたものへ戻れる", "さん", () => { HoldOpen(); Tap('B'); Sleep(150); Up(ALT); });
        });

        Try("押しながらマウス", () =>
        {
            Focus(); Ui(() => _box.Text = "");
            HoldOpen();
            ClickPin("よん");
            Up(ALT); Sleep(700);
            Report("Altを押しながらピン留めしても、離して貼り付かない", "True  True", Pinned().Contains("よん") + " " + Ui(() => _box.Text) + " " + PanelVisible());
            ClickPin("ご");
            Report("一番新しいものも、その場でピン留めできる", true, Pinned().Contains("ご"));
            Shot("pin-newest");
            CloseAll();
        });

        for (int i = 1; i <= 40; i++) Copy("控え" + i.ToString("00"));
        Copy("https://example.com/access"); CopyImage(); Copy("最後の文");
        Try("多い件数とスクロール", () =>
        {
            Focus();
            OpenTap(); Sleep(400);
            Report("ピン留めが3件あっても、新しいコピーが一番上", "最後の文", First());
            Shot("pin-many");
            Rectangle a = VisibleRows().First(r => r.Key == "控え38").Value;
            Hover(new Point(a.Left + 200, a.Top + 20));
            Wheel(-1);
            int moved = a.Top - VisibleRows().First(r => r.Key == "控え38").Value.Top;
            Console.WriteLine("      ホイール1目盛りで " + moved + "ドット");
            Report("ホイール1目盛りで、1件分ぐらい動く", true, moved >= 35 && moved <= 70);
            Wheel(-6);
            string seen = string.Join(" ", VisibleRows().Select(r => r.Key + r.Value.Top));
            string name = VisibleRows()[3].Key;
            ClickPin(name);
            string[] now = VisibleRows().Select(r => r.Key + r.Value.Top).ToArray();
            Report("途中の行をピン留めしても、見ている所は動かない", true, Pinned().Contains(name) && now.Take(3).All(n => seen.Contains(n)) && !now.Any(n => n.StartsWith(name)));
            Shot("pin-middle");
            Wheel(60);
            Report("一番上までスクロールすると、ピン留めが並ぶ", 4, VisibleRows().Count(r => Pinned().Split(' ').Contains(r.Key)));
            Report("ピン留めとの境目が見える", true, PanelButtons().Contains("ピン留め 4件"));
            Shot("pin-top");
            CloseAll();
            OpenTap(); Sleep(300);
            Invoke("ピン留め 4件"); Sleep(400);
            Report("境目の線を押しても、ピン留めが出る", true, VisibleRows().Count(r => Pinned().Split(' ').Contains(r.Key)) >= 3);
            CloseAll();
            OpenTap(); Sleep(200); for (int i = 0; i < 12; i++) Tap(DOWN); Sleep(200); for (int i = 0; i < 12; i++) Tap(0x26); Sleep(300);
            Report("下へ選んで戻ると、新しいコピーが見える", true, VisibleRows().Any(r => r.Key == "最後の文"));
            CloseAll();
            OpenTap(); Tap(0x20); Sleep(700);
            Rectangle big = VisibleRows()[2].Value; string third = VisibleRows()[2].Key;
            Hover(new Point(big.Left + 200, big.Top + 20)); Wheel(-1);
            Console.WriteLine("      大きくしているとき " + (big.Top - VisibleRows().First(r => r.Key == third).Value.Top) + "ドット");
            Shot("pin-large");
            CloseAll();
        });

        Try("新しい配置", () =>
        {
            OpenTap(); Tap(TAB); Sleep(400);
            List<string> rows = VisibleRows().Select(r => r.Key).ToList();
            Report("「テキスト」には、文章だけが並ぶ", "最後の文 控え40", rows[0] + " " + rows[1]);
            Shot("tab-text"); CloseAll();
            OpenTap(); Sleep(300);
            double narrow = Find("検索", ControlType.Edit).Current.BoundingRectangle.Width;
            Type("控え3"); Sleep(500);
            double wide = Find("検索", ControlType.Edit).Current.BoundingRectangle.Width;
            Console.WriteLine("      検索欄の幅 " + narrow + " → " + wide);
            Report("打っている間は、検索欄が広がる", true, narrow < 230 && wide > 410);
            Shot("search-wide"); CloseAll();
            OpenTap(); Sleep(300); Invoke("大きく"); Sleep(500);
            Report("「大きく」のボタンで広がる", true, PanelSize().Width > 440);
            Invoke("元に戻す"); Sleep(400);
            Report("もう一度押すと戻る", 440, PanelSize().Width);
            Invoke("閉じる"); Sleep(400);
            Report("「閉じる」のボタンで閉じる", false, PanelVisible());
            HoldOpen(); Tap('V'); Tap('V'); Sleep(300); Shot("c-url");
            Report("URLを選ぶと「開く」が出る", true, PanelButtons().Contains("開く"));
            Invoke("次へ"); Sleep(200); Invoke("前へ"); Sleep(200);
            Tap('X'); Up(ALT); Sleep(300);
            HoldOpen(); Sleep(600); Shot("c-hold"); Tap(ESC); Up(ALT); Sleep(200);
        });
        Try("消してすぐなら、取り消せる", () =>
        {
            bool Has(string t) => Stored().Any(c => c.Text == t);
            CloseAll(); Copy("戻すもの"); Copy("一番上");
            OpenTap(); Tap(DOWN); Sleep(200);
            Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400); Shot("undo-bar");
            Report("消すと「削除しました」と「取り消す」が出る", "True True False", PanelTexts().Contains("削除しました") + " " + PanelButtons().Contains("取り消す") + " " + Has("戻すもの"));
            Down(CTRL); Tap('Z'); Up(CTRL); Sleep(400);
            Report("Ctrl+Zで元の場所に戻り、選ばれる。知らせは消える", "True 戻すもの False", Has("戻すもの") + " " + VisibleRowsSelected() + " " + PanelTexts().Contains("削除しました"));
            Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400); Invoke("取り消す"); Sleep(400);
            Report("ボタンでも取り消せる", true, Has("戻すもの"));
            Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400); Tap(ESC); Sleep(300);
            OpenTap(); Down(CTRL); Tap('Z'); Up(CTRL); Sleep(400);
            Report("閉じた後は、取り消せない", false, Has("戻すもの"));
            CloseAll();
            Copy("戻すもの"); Copy("一番上");
            Check("押したまま消して、Zで戻し、離すと戻したものが貼られる", "戻すもの", () =>
            {
                HoldOpen(); Tap('V'); Sleep(200); Tap(0x2E); Sleep(400);
                Report("押したままでも出る。キーはZ", "True True", PanelTexts().Contains("削除しました") + " " + PanelTexts().Split('|').Contains("Z"));
                Tap('Z'); Sleep(400); Up(ALT);
            });
            OpenTap(); Tap(DOWN); Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(2500);
            Shot("undo-bar-half");
            Report("2.5秒後は、まだ出ている", true, PanelTexts().Contains("削除しました"));
            Sleep(3000);
            Report("5秒で知らせは消えて、取り消せなくなる", "False False", PanelTexts().Contains("削除しました") + " " + PanelButtons().Contains("取り消す"));
            CloseAll();
            Copy("戻すもの"); Copy("一番上");
            OpenTap(); Tap(DOWN); Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400);
            Tap(0x26); Sleep(300);
            Report("別の行に移ると、知らせは消える", false, PanelTexts().Contains("削除しました"));
            Down(CTRL); Tap('Z'); Up(CTRL); Sleep(400);
            Report("移った後は、Ctrl+Zで戻らない", false, Stored().Any(c => c.Text == "戻すもの"));
            CloseAll();
            Copy("戻すもの"); Copy("一番上");
            OpenTap(); Tap(DOWN); Down(CTRL); Tap(0x2E); Up(CTRL); Sleep(400);
            Type("一"); Sleep(500);
            Report("検索の文字を打つと、知らせは消える", false, PanelTexts().Contains("削除しました"));

            CloseAll();
        });
    }


    /// <summary>マウスだけで使う。押すと選ぶだけで、貼り付けはボタンかダブルクリック。</summary>
    private static void MouseOnly()
    {
        const string two = "〒000-0000 ○○県○○市\r\n○○ビル 5階", many = "買い物メモ\r\n牛乳、卵\r\n電池";
        Point Of(string name) { Rectangle b = VisibleRows().First(r => r.Key == name).Value; return new Point(b.Left + 130, b.Bottom - 25); }
        void ClickRow(string name) { Point p = Of(name); Click(p.X, p.Y); Sleep(350); }
        void Twice(string name) { Point p = Of(name); Click(p.X, p.Y); Click(p.X, p.Y); }
        string Selected() => VisibleRowsSelected();
        void ClickButton(string name)
        {
            System.Windows.Rect b = Find(name, ControlType.Button).Current.BoundingRectangle;
            Click((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2)); Sleep(350);
        }

        StartCoppe();
        CloseAll();
        foreach (string t in new[] { "一番古い", two, many, "https://example.com/access", "一番新しい" }) Copy(t);
        CopyImage(); Copy("最後");
        Try("選んでから使う", () =>
        {
            Check("開いてすぐボタンを押せば、一番新しいコピーを貼れる", "最後", () => { OpenTap(); Sleep(300); Shot("mouse-open"); ClickButton("貼り付け"); });
            Check("行を押しただけでは、貼り付かない", "", () =>
            {
                OpenTap(); Sleep(300); ClickRow("一番新しい"); Sleep(500);
                Report("押した行が選ばれて、開いたまま", "一番新しい True", Selected() + " " + PanelVisible());
                ClickRow("https://example.com/access"); Shot("mouse-url");
                Report("別の行を押すと、選び直す", "https://example.com/access", Selected());
                CloseAll();
            });
            Check("選んで、ボタンで貼り付け", "一番新しい", () => { OpenTap(); Sleep(300); ClickRow("一番新しい"); ClickButton("貼り付け"); });
            Check("ダブルクリックで貼り付け", "一番新しい", () => { OpenTap(); Sleep(300); Twice("一番新しい"); });
            Check("複数行の文も、全部貼れる", many, () => { OpenTap(); Sleep(300); Twice("買い物メモ"); });
            Check("大きく表示しているときのダブルクリックも、押した行を貼る", "一番新しい", () => { OpenTap(); Tap(0x20); Sleep(600); Twice("一番新しい"); });
            Check("ゆっくり2回押すのは、ダブルクリックではない", "", () => { OpenTap(); Sleep(300); ClickRow("一番新しい"); Sleep(700); ClickRow("一番新しい"); Sleep(400); Report("開いたまま", true, PanelVisible()); CloseAll(); });
            Check("切り替えを押してすぐ行を押しても、貼り付かない", "", () =>
            {
                OpenTap(); Sleep(300);
                System.Windows.Rect b = Find("テキスト", ControlType.RadioButton).Current.BoundingRectangle;
                Click((int)(b.Left + 20), (int)(b.Top + 20)); Point p = Of("最後"); Click(p.X, p.Y); Sleep(500);
                Report("開いたまま（切り替え）", true, PanelVisible()); CloseAll();
            });
            Check("Altを押しながら行を押したら、離しても貼り付かない", "", () =>
            {
                HoldOpen(); ClickRow("一番新しい"); Up(ALT); Sleep(700);
                Report("選んだまま、開いている", "一番新しい True", Selected() + " " + PanelVisible());
                Shot("mouse-hold"); CloseAll();
            });
            Check("選んで、編集してから貼れる", "一番新しい！", () =>
            {
                OpenTap(); Sleep(300); ClickRow("一番新しい"); ClickButton("編集"); Sleep(400); Type("！"); Down(CTRL); Tap(ENTER); Up(CTRL);
            });
            OpenTap(); Sleep(300); ClickRow("一番新しい"); ClickButton("登録"); Sleep(400); Shot("mouse-register"); Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(600);
            Report("選んで、登録できる", true, Stored().Any(c => c.IsSnippet && c.Text == "一番新しい"));
            Shot("mouse-snippet"); CloseAll();
            OpenTap(); Sleep(300); ClickRow("買い物メモ"); Shot("mouse-lines"); CloseAll();
        });
        Try("乗せた行にボタンを出す", () =>
        {
            void Hover(Point p) { SetCursorPos(p.X - 20, p.Y + 3); Sleep(60); SetCursorPos(p.X - 8, p.Y); Sleep(60); SetCursorPos(p.X, p.Y); Sleep(250); }
            // 「貼り付け」が出ている行。2つ以上出ていたら全部並ぶ
            string Where()
            {
                AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
                var rows = VisibleRows();
                return string.Join("+", panel.FindAll(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "貼り付け"))).Cast<AutomationElement>().Select(b => b.Current.BoundingRectangle).Where(b => !b.IsEmpty)
                    .Select(b => rows.FirstOrDefault(r => r.Value.Contains((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2))).Key ?? "?"));
            }
            void Away() { GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r); SetCursorPos(r.Right + 60, r.Top + 10); Sleep(60); SetCursorPos(r.Right + 80, r.Top + 10); Sleep(300); }

            const string wide = "来週の打ち合わせですが、会場の都合で時間が変わりました。詳しくは添付の資料をご確認ください。よろしくお願いします。";
            foreach (string t in new[] { "五", "四", wide, "二", "一" }) Copy(t);
            OpenTap(); Away();
            Report("マウスが外なら、選んでいる行に1つだけ", "一 一", Where() + " " + Selected());
            foreach (string name in new[] { "二", wide, "四", "一", "五" })
            {
                Hover(Of(name));
                Report("乗せた行に1つだけ出て、選んだ行は変わらない（" + name.Substring(0, 1) + "）", name + " 一", Where() + " " + Selected());
                if (name == wide) Shot("hover-wide");
                if (name == "一") Shot("hover-selected");
            }
            Shot("hover");
            Away(); Report("外に出すと、選んでいる行へ戻る", "一", Where()); CloseAll();

            Check("乗せて、ボタンを1回押すだけで貼れる", "四", () => { OpenTap(); Sleep(300); Hover(Of("四")); ClickButton("貼り付け"); });
            Check("選んでいる行に乗せても、そのまま貼れる", "四", () => { OpenTap(); Sleep(300); Hover(Of("四")); ClickButton("貼り付け"); });
            Check("長い文も、全部貼れる", wide, () => { OpenTap(); Sleep(300); Hover(Of(wide)); ClickButton("貼り付け"); });
            Check("キーを使ったら選んでいる行に戻り、Enterでもその行を貼る", "二", () =>
            {
                OpenTap(); Sleep(300); Hover(Of("五")); Report("乗せた行に出る", "五", Where());
                Tap(DOWN); Sleep(300); Report("選んでいる行に戻る", Selected(), Where());
                Tap(0x26); Sleep(200); Tap(DOWN); Sleep(200); Report("2件目を選んでいる", "二", Selected()); Tap(ENTER);
            });
            Check("キーの後でも、マウスを動かせばまた出る", "五", () => { OpenTap(); Sleep(300); Tap(DOWN); Sleep(200); Hover(Of("五")); ClickButton("貼り付け"); });
            Check("Altを押している間は、乗せても「離すと貼り付け」のまま", "四", () =>
            {
                Copy("四"); HoldOpen(); Hover(Of("一")); Shot("hover-hold");
                Report("ボタンを出さない", "", Where()); Up(ALT);
            });
            Check("スクロールしても、マウスの下の行に出て、その行を貼る", "", () =>
            {
                OpenTap(); Sleep(300); Hover(Of("一"));
                for (int i = 0; i < 3; i++)
                {
                    mouse_event(0x0800, 0, 0, unchecked((uint)-120), UIntPtr.Zero); Sleep(700);
                    Point at = Cursor.Position;
                    Report("マウスの下の行と同じ（" + i + "）", VisibleRows().FirstOrDefault(r => r.Value.Contains(at.X, at.Y)).Key, Where());
                }
                Shot("hover-scrolled"); CloseAll();
            });
            Check("大きく表示しているときも、乗せた行を貼る", "二", () => { OpenTap(); Tap(0x20); Sleep(600); Hover(Of("二")); Report("乗せた行（大）", "二", Where()); Shot("hover-large"); ClickButton("貼り付け"); });

            OpenTap(); Sleep(300);
            double[] Tabs() => new[] { "すべて", "テキスト", "画像", "URL", "ファイル", "登録済み" }.Select(n => Find(n, ControlType.RadioButton).Current.BoundingRectangle.Left).ToArray();
            string before = string.Join(",", Tabs());
            foreach (string n in new[] { "テキスト", "登録済み", "すべて" })
            {
                System.Windows.Rect b = Find(n, ControlType.RadioButton).Current.BoundingRectangle;
                Click((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2)); Sleep(400);
                Report("切り替えても、タブの位置が動かない（" + n + "）", before, string.Join(",", Tabs()));
            }
            void Press(string name, string shot)
            {
                System.Windows.Rect b = Find(name, ControlType.Button).Current.BoundingRectangle;
                Hover(new Point((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2))); Shot(shot + "-over");
                mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(200); Shot(shot + "-down");
                Away(); mouse_event(4, 0, 0, 0, UIntPtr.Zero); Sleep(300);
                Report("押したまま外で離したら、何もしない（" + name + "）", true, PanelVisible() && PanelButtons().Contains("編集"));
            }
            Press("編集", "press-edit"); Press("貼り付け", "press-paste");
            ClickButton("その他"); Sleep(500); Shot("menu"); Tap(ESC); Sleep(300);
            ClickButton("編集"); Sleep(400); Tap(TAB); Shot("edit-buttons"); CloseAll();
        });
        Try("設定から戻る", () =>
        {
            AutomationElement EasyToggle(IntPtr window) => AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
            void Toggle(IntPtr window) => ((TogglePattern)EasyToggle(window).GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            bool IsEasy() => File.ReadAllText(Path.Combine(_data, "settings.ini")).Contains("Easy=1");
            string Where2() { GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r); return r.Left + "," + r.Top; }

            Copy("設定の前のコピー");
            foreach (string way in new[] { "戻る", "Esc", "保存" })
                Check("設定を「" + way + "」で出ると一覧に戻り、そのまま貼れる", "設定の前のコピー", () =>
                {
                    OpenTap(); Sleep(300); string at = Where2(); Invoke("設定");
                    IntPtr window = WaitWindow("coppe の設定"); Sleep(300); if (way == "戻る") Shot("settings-back");
                    GetWindowRect(window, out RECT sr); Rectangle wa = Screen.FromHandle(window).WorkingArea;
                    // 一覧の左上にそろえる。下が足りないときだけ、はみ出さない所まで上げる
                    int[] p = at.Split(',').Select(int.Parse).ToArray();
                    string want = p[0] + "," + Math.Max(wa.Top, Math.Min(p[1], wa.Bottom - (sr.Bottom - sr.Top)));
                    Report("設定は、一覧があった所に出る（" + way + "）", want + " True", sr.Left + "," + sr.Top + " " + (sr.Bottom <= wa.Bottom && sr.Right <= wa.Right));
                    if (way == "Esc") { SetForegroundWindow(window); Sleep(200); Tap(ESC); } else Press(window, way);
                    Sleep(900);
                    Report("設定が閉じて、同じ場所に一覧が出る（" + way + "）", "False True " + at, IsWindow(window) + " " + PanelVisible() + " " + Where2());
                    Tap(ENTER);
                });
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                // 文字カーソルを画面の下に置くと、一覧は下の端に出る。設定は一覧より背が高いので、そのままでははみ出す
                System.Drawing.Point home = Ui(() => _form.Location);
                Ui(() => _form.Location = new System.Drawing.Point(wa.Right - _form.Width, wa.Bottom - _form.Height)); Focus(); Sleep(300);
                OpenTap(); Sleep(300); Invoke("設定"); IntPtr low = WaitWindow("coppe の設定"); Sleep(600); Shot("settings-low");
                GetWindowRect(low, out RECT lr);
                Report("画面の端で開いても、設定ははみ出さない", true, lr.Bottom <= wa.Bottom && lr.Right <= wa.Right && lr.Top >= wa.Top);
                Press(low, "戻る"); Sleep(700); CloseAll();
                Ui(() => _form.Location = home); Sleep(300);
            }
            OpenTap(); Sleep(300); Invoke("設定"); IntPtr w = WaitWindow("coppe の設定");
            Toggle(w); Press(w, "戻る"); Sleep(800);
            Report("変えてから戻っても、保存しない", "True False", PanelVisible() + " " + IsEasy()); CloseAll();

            OpenTap(); Sleep(300); Invoke("設定"); w = WaitWindow("coppe の設定");
            PostMessage(w, 0x0112, (IntPtr)0xF060, IntPtr.Zero); Sleep(900);
            Report("右上の×では、全部閉じる", "False False", IsWindow(w) + " " + PanelVisible());

            w = SettingsFromTray(); string buttons = WindowTexts(w); Shot("settings-tray");
            {
                GetWindowRect(w, out RECT tr); Rectangle wa = Screen.FromHandle(w).WorkingArea;
                Report("常駐アイコンから開いた設定は、画面の真ん中", true, Math.Abs((tr.Left + tr.Right) / 2 - (wa.Left + wa.Right) / 2) < 4);
            }
            Press(w, "閉じる"); Sleep(800);
            Report("常駐アイコンから開いた設定は、閉じるだけ", "False False", IsWindow(w) + " " + PanelVisible());
            w = SettingsFromTray(); Press(w, "保存"); Sleep(800);
            Report("常駐アイコンから開いて保存しても、一覧は出ない", "False False", IsWindow(w) + " " + PanelVisible());

            OpenTap(); Sleep(300); Invoke("設定"); w = WaitWindow("coppe の設定");
            OpenTap(); Sleep(400); Report("設定を開いたままでも、キーで開ける", true, PanelVisible());
            SetForegroundWindow(w); Sleep(400); Press(w, "戻る"); Sleep(900);
            Report("その後に戻っても、一覧は1つ", "False True", IsWindow(w) + " " + PanelVisible()); CloseAll();

            Check("かんたんモードに切り替えて保存すると、その一覧が出て貼れる", "設定の前のコピー", () =>
            {
                OpenTap(); Sleep(300); Invoke("設定"); w = WaitWindow("coppe の設定"); Toggle(w); Press(w, "保存"); Sleep(1000); Shot("settings-to-easy");
                Report("かんたんモードの一覧", "True True", IsEasy() + " " + PanelTexts().Contains("貼りたいものを押してください")); Tap(ENTER);
            });
            Check("元に戻して保存すると、ふつうの一覧に戻る", "設定の前のコピー", () =>
            {
                OpenTap(); Sleep(400); Invoke("設定"); Sleep(400); Invoke("くわしい設定"); w = WaitWindow("coppe の設定"); Toggle(w); Press(w, "保存"); Sleep(1000); Shot("settings-from-easy");
                Report("ふつうの一覧", "False True", IsEasy() + " " + PanelButtons().Contains("編集")); Tap(ENTER);
            });
        });
        Try("開いた直後の案内", () =>
        {
            string early = null;
            for (int i = 0; i < 8 && early == null; i++)
            {
                Down(ALT); Tap('V'); Stopwatch time = Stopwatch.StartNew(); WaitPanel(true);
                string now = PanelButtons();
                if (time.ElapsedMilliseconds < 380) { early = now; if (i < 4) Shot("first"); }
                Up(ALT); Sleep(500); CloseAll();
            }
            Console.WriteLine("      開いた直後のボタン: " + early);
            Report("短く押したのか決まるまでは、ボタンもキーも出さない", "False False False",
                early?.Contains("貼り付け") + " " + early?.Contains("編集") + " " + early?.Contains("閉じる"));
            OpenTap();
            Report("短く押して離したら、ボタンが出る", "True True", PanelButtons().Contains("貼り付け") + " " + PanelButtons().Contains("編集")); CloseAll();
        });
        Try("編集と保存", () =>
        {
            bool CanSave() => Find("保存", ControlType.Button).Current.IsEnabled;
            string Texts(int count) => string.Join(" / ", Stored().Where(c => !c.IsSnippet).Take(count).Select(c => c.Text));
            double Left(string name) => Find(name, ControlType.Button).Current.BoundingRectangle.Left;

            Copy("https://example.com/map"); Copy("会議は10時から");
            OpenTap(); Sleep(300);
            double edit = Left("編集"), more = Left("その他");
            Report("ふつうの文には「開く」を出さない", false, PanelButtons().Contains("開く"));
            ClickRow("https://example.com/map"); Shot("edit-url");
            Report("URLには「開く」が出て、ほかのボタンは動かない", "True True True",
                PanelButtons().Contains("開く") + " " + (edit == Left("編集") && more == Left("その他")) + " " + (Left("開く") > more));
            CloseAll();
            HoldOpen(); Tap('V'); Sleep(300); Shot("edit-url-hold");
            Report("Altを押している間も、URLには「開く」が出る", "True False", PanelButtons().Contains("開く") + " " + PanelButtons().Contains("編集"));
            Tap('X'); Up(ALT); Sleep(300);

            Check("「戻る」で一覧に戻り、直した内容は残さない", "", () =>
            {
                HoldOpen(); Tap('E'); Sleep(400); Up(ALT); Sleep(300);
                Report("何も直していない間は、保存できない", false, CanSave()); Shot("edit-same");
                Type("です"); Sleep(200); Report("直したら、保存できる", true, CanSave()); Shot("edit-changed");
                ClickButton("戻る"); Sleep(300); Shot("edit-discard");
                Report("直した後の「戻る」は、確かめる", true, PanelTexts().Contains("変更を保存せずに戻りますか？"));
                Tap(ESC); Sleep(300);
                Report("Escなら、直した文のまま編集を続ける", "False 会議は10時からです", PanelTexts().Contains("変更を保存せずに戻りますか？") + " " + EditText());
                ClickButton("戻る"); Sleep(300); Tap(ENTER); Sleep(300);
                Report("確かめでそのままEnterを押しても、編集を続ける", "会議は10時からです", EditText());
                ClickButton("戻る"); Sleep(300); ClickButton("保存せずに戻る");
                Report("一覧に戻り、元の文が選ばれている", "True 会議は10時から 会議は10時から", PanelVisible() + " " + Selected() + " " + Top());
                Tap('E'); Sleep(100); CloseAll();
            });
            Check("Altを押したまま開いた編集をEscでやめて、そのまま選び直して貼れる", "https://example.com/map", () =>
            {
                HoldOpen(); Tap('E'); Sleep(400); Up(ALT); Sleep(300); Type("です"); Tap(ESC); Sleep(400); Tap(TAB); Tap(ENTER); Sleep(400); Tap(DOWN); Tap(ENTER);
            });
            Check("何も直していなければ、Escですぐ一覧に戻る", "https://example.com/map", () =>
            {
                HoldOpen(); Tap('E'); Sleep(400); Up(ALT); Sleep(300); Tap(ESC); Sleep(400); Tap(DOWN); Tap(ENTER);
            });
            Copy("会議は10時から");
            Check("保存だけすると、貼り付かない", "", () =>
            {
                OpenTap(); Sleep(300); Type("会議"); Sleep(400); Down(CTRL); Tap('E'); Up(CTRL); Sleep(400);
                Type("です"); ClickButton("保存"); Sleep(500); Shot("edit-saved");
                Report("保存したものが一番上で選ばれる", "True 会議は10時からです", PanelVisible() + " " + Selected());
                Report("元のコピーも残る", "会議は10時からです / 会議は10時から", Texts(2));
                CloseAll(); Sleep(300);
                Report("閉じた後も、Ctrl+Vで貼れる", "会議は10時からです", Ui(() => Clipboard.GetText()));
            });
            Check("Ctrl+Sで保存して、そのままEnterで貼れる", "会議は10時からですよ", () =>
            {
                OpenTap(); Sleep(300); Down(CTRL); Tap('E'); Up(CTRL); Sleep(400); Type("よ"); Down(CTRL); Tap('S'); Up(CTRL); Sleep(100); Tap(ENTER);
            });
            Check("何も直さずに貼り付けたら、増えない", "会議は10時からですよ", () =>
            {
                OpenTap(); Sleep(300); Down(CTRL); Tap('E'); Up(CTRL); Sleep(400); Down(CTRL); Tap('S'); Up(CTRL); Sleep(300);
                Report("直していなければ、Ctrl+Sを押しても編集のまま", true, Find("内容", ControlType.Edit) != null);
                Down(CTRL); Tap(ENTER); Up(CTRL);
            });
            Report("増えていない", "会議は10時からですよ / 会議は10時からです / 会議は10時から", Texts(3));
            Check("登録したものを編集して貼り付けても、登録した内容は変わらない", "一番新しい。", () =>
            {
                OpenTap(); Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Report("登録したものには「編集」だけを出す", "True False", PanelButtons().Contains("編集") + " " + PanelButtons().Contains("登録内容を変える"));
                ClickButton("編集"); Sleep(300); Shot("edit-registered");
                Report("「上書き保存」「新しく登録」「貼り付け」がある", "True True True",
                    PanelButtons().Split('|').Contains("上書き保存") + " " + PanelButtons().Split('|').Contains("新しく登録") + " " + PanelButtons().Split('|').Contains("貼り付け"));
                Type("。"); Down(CTRL); Tap(ENTER); Up(CTRL);
            });
            Report("登録したものは元のまま", true, Stored().Any(c => c.IsSnippet && c.Text == "一番新しい"));
            Check("登録したものを編集して保存すると、登録が変わり、そのままEnterで貼れる", "一番新しい！", () =>
            {
                OpenTap(); Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300); Down(CTRL); Tap('E'); Up(CTRL); Sleep(400);
                Type("！"); Down(CTRL); Tap('S'); Up(CTRL); Sleep(500); Shot("edit-registered-saved");
                Report("一覧に戻り、直したものが選ばれている", "True 一番新しい！", PanelVisible() + " " + Selected());
                Tap(ENTER);
            });
            Report("登録が書き換わり、増えない", "True False", Stored().Any(c => c.IsSnippet && c.Text == "一番新しい！") + " " + Stored().Any(c => c.IsSnippet && c.Text == "一番新しい"));
        });
    }

    private static string VisibleRowsSelected()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var row = panel.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(SelectionItemPattern.IsSelectedProperty, true)));
        return row == null ? "" : row.Current.Name;
    }

    private static string PanelButtons()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return string.Join("|", panel.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>()
            .Where(b => !b.Current.IsOffscreen).Select(b => b.Current.Name));
    }

    private static void SetSearch(string text)
    {
        var box = Find("検索", ControlType.Edit);
        ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);
    }

    /// <summary>選んでいる行の明るさを見張りながら act を行う。「はじめ 一番暗い 最後」を返す。</summary>
    private static string WatchFlash(Action act)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        AutomationElement row = panel.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>()
            .First(i => ((SelectionItemPattern)i.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        System.Windows.Rect r = row.Current.BoundingRectangle;
        var area = new Rectangle((int)r.Left + 14, (int)r.Top + 4, (int)r.Width - 28, (int)r.Height - 8);
        SetCursorPos(area.Right + 200, area.Top);       // マウスの色が混ざらないように
        Sleep(200);
        int calm = Shade(area), darkest = calm;
        Shot("flash-before");
        act();
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 1300) { darkest = Math.Min(darkest, Shade(area)); Sleep(10); }
        Sleep(300);
        Shot("flash-after");
        return calm + " " + darkest + " " + Shade(area);
    }

    /// <summary>
    /// はっきり暗くなって（20以上）、その後、濃いままで残っていない（はじめより暗くない）。
    /// 貼った後は、パネルが文字カーソルをよけて少し下へ動くので、見ている場所が行の境目にずれ、はじめより明るくなることがある。
    /// </summary>
    private static bool Flashed(string watch)
    {
        int[] v = watch.Split(' ').Select(int.Parse).ToArray();
        return v[0] - v[1] >= 20 && v[2] >= v[0] - 4;
    }

    /// <summary>画面のその場所の、平均の明るさ（0〜255）。</summary>
    private static int Shade(Rectangle area)
    {
        using (var b = new Bitmap(area.Width, area.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            long sum = 0, count = 0;
            for (int y = 0; y < b.Height; y += 3)
                for (int x = 0; x < b.Width; x += 3) { Color c = b.GetPixel(x, y); sum += c.R + c.G + c.B; count++; }
            return (int)(sum / (3 * count));
        }
    }

    private static void HoldOpen()
    {
        Down(ALT); Tap('V'); WaitPanel(true); Sleep(600);
    }

    /// <summary>X でやめる、C で続けて貼る。</summary>
    private static void Stay()
    {
        Try("続けて貼る", () =>
        {
            Copy("https://example.com/access"); Copy("いち"); Copy("に"); Copy("さん");
            Check("Xで何も貼らずに閉じる", "", () => { HoldOpen(); Tap('X'); Sleep(200); Up(ALT); });
            Check("Xで閉じた後、Altを押したままVでまた開ける", "に", () =>
            {
                HoldOpen(); Tap('X'); Sleep(300); Tap('V'); WaitPanel(true); Sleep(500); Tap('V'); Sleep(150); Up(ALT);
            });
            Check("行きすぎたら、Bで前へ戻れる", "に", () => { HoldOpen(); Tap('V'); Tap('V'); Tap('B'); Sleep(150); Up(ALT); });
            Check("一番上でBを押しても、そのまま", "さん", () => { HoldOpen(); Tap('B'); Tap('B'); Sleep(150); Up(ALT); });
            Check("Cで貼った後、Bで前のものを選んで貼れる", "に\r\nさん", () => { HoldOpen(); Tap('V'); Tap('C'); Sleep(600); Tap('B'); Sleep(150); Up(ALT); });
            Check("Cで貼って改行しながら、続けて貼れる", "さん\r\nに\r\nいち", () =>
            {
                HoldOpen(); Shot("stay-1");
                Tap('C'); Sleep(600); Shot("stay-2");
                Tap('V'); Sleep(150); Tap('C'); Sleep(600); Shot("stay-3");
                Tap('V'); Sleep(150); Up(ALT);
            });
            Report("続けて貼った後に、キーが残らない", "", StuckKeys());
            Check("Altを押したまま Shift+Enter でも、改行しながら続けて貼れる", "さん\r\nに", () =>
            {
                HoldOpen(); Down(SHIFT); Tap(ENTER); Up(SHIFT); Sleep(600);
                Tap('V'); Sleep(150); Up(ALT);
            });
            Report("（Shift+Enter の後）キーが残らない", "", StuckKeys());
            IntPtr panel = FindWindow(null, "coppe パネル");
            string staying = "";
            Check("開いたまま Shift+Enter で、改行しながら続けて貼れる", "さん\r\nに\r\nいち", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(ENTER); Up(SHIFT); Sleep(900);
                staying = PanelVisible() + " " + (GetForegroundWindow() == panel);
                Shot("stay-open-1");
                Tap(DOWN); Down(SHIFT); Tap(ENTER); Up(SHIFT); Sleep(900);
                Tap(DOWN); Tap(ENTER);
            });
            Report("貼った後もパネルは開いたままで、キーで続けられる", "True True", staying);
            Report("最後にEnterで貼ると閉じる", false, PanelVisible());
            Check("開いたまま検索して、Shift+Enterで貼った後も、検索の続きができる", "いち\r\nに", () =>
            {
                OpenTap(); Type("いち"); Sleep(500);
                Down(SHIFT); Tap(ENTER); Up(SHIFT); Sleep(900);
                Down(CTRL); Tap('A'); Up(CTRL); Type("に"); Sleep(500);
                Tap(ENTER);
            });
            Check("右クリックの「貼って改行」でも、続けて貼れる", "さん\r\nに", () =>
            {
                OpenTap(); Invoke("その他"); Sleep(600);
                InvokeMenu("貼って改行"); Sleep(900);
                staying = PanelVisible() + " " + (GetForegroundWindow() == panel);
                Tap(DOWN); Tap(ENTER);
            });
            Report("（メニューから）貼った後もパネルは開いたまま", "True True", staying);
            Report("（開いたまま）キーが残らない", "", StuckKeys());
            Check("Cの直後に離せば、二重に貼らない", "さん\r\n", () => { HoldOpen(); Tap('C'); Sleep(700); Up(ALT); Sleep(400); });
            // 開いたまま続けて貼ると、貼った行が一瞬だけ濃くなり、すぐ元に戻る
            string flash = "";
            Check("Cで貼ると、貼った行が一瞬濃くなる（貼るのは1回）", "さん\r\n", () =>
            {
                HoldOpen();
                flash = WatchFlash(() => Tap('C'));
                Up(ALT); Sleep(400);
            });
            Console.WriteLine("      行の明るさ（C）: " + flash);
            Report("（C で）行が濃くなり、元に戻る", true, Flashed(flash));
            Check("開いたまま Shift+Enter でも、貼った行が一瞬濃くなる", "さん\r\n", () =>
            {
                OpenTap(); Sleep(400);
                flash = WatchFlash(() => { Down(SHIFT); Tap(ENTER); Up(SHIFT); });
                CloseAll();
            });
            Console.WriteLine("      行の明るさ（Shift+Enter）: " + flash);
            Report("（Shift+Enter で）行が濃くなり、元に戻る", true, Flashed(flash));
            Check("手早く続けても、順番どおりに全部貼れる", "さん\r\nに\r\nいち\r\nhttps://example.com/access", () =>
            {
                HoldOpen();
                for (int i = 0; i < 3; i++) { Tap('C'); Sleep(40); Tap('V'); Sleep(40); }
                Up(ALT); Sleep(2500);
            });
            Check("Cで貼った後、Xでやめてまた開ける", "さん\r\nに", () =>
            {
                HoldOpen(); Tap('C'); Sleep(600); Tap('X'); Sleep(300);
                Tap('V'); WaitPanel(true); Sleep(500); Tap('V'); Sleep(150); Up(ALT);
            });
            int bad = 0;
            string stuck = "";
            var rng = new Random(3);
            for (int i = 0; i < 40; i++)
            {
                Focus(); Ui(() => _box.Text = "");
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(60);
                Tap('C'); Sleep(rng.Next(0, 260)); Up(ALT);
                Sleep(900);
                string text = Ui(() => _box.Text);
                if (text != "さん\r\n") { bad++; Console.WriteLine("      " + i + ": 「" + text + "」"); }
                stuck += StuckKeys();
                CloseAll();
            }
            Report("Cのすぐ後のいろいろな瞬間に離しても、1回だけ貼れてキーが残らない", "0 ", bad + " " + stuck);

            Ui(() => { _box.Text = ""; });
            HoldOpen(); for (int i = 0; i < 3; i++) Tap('V'); Sleep(300); Shot("stay-url"); Tap('P'); Sleep(300); Shot("stay-url-pinned"); Tap('P'); Sleep(200); Tap('X'); Up(ALT); Sleep(300);

            CopyImage(); Copy("画像の次");
            HoldOpen(); Tap('V'); Sleep(200); Tap('C'); Sleep(900);
            string image = Ui(() => Clipboard.ContainsImage()).ToString();
            Up(ALT); Sleep(400);
            Report("画像もCで貼れる（改行は付かない）", "True", image);
            Check("普通のB、C、Xは、閉じた後も打てる", "bcx", () => { Tap('B'); Tap('C'); Tap('X'); });
            Report("最後に、キーが残っていない", "", StuckKeys());
        });
    }

    private static void Backups()
    {
        string file = Path.Combine(Path.GetTempPath(), "coppe-e2e-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".coppe");
        string oldData = _data;
        List<Clip> before = null;
        Try("書き出し", () =>
        {
            // 文字と画像のピン留めも用意する
            CopyImage();
            OpenTap(); Down(CTRL); Tap('P'); Up(CTRL); Sleep(300); CloseAll();
            Copy("ピン留めの住所");
            OpenTap(); Down(CTRL); Tap('P'); Up(CTRL); Sleep(300); CloseAll();
            IntPtr settings = OpenSettingsWindow();
            Shot("settings");
            Press(settings, "書き出す");
            IntPtr window = WaitWindow("書き出す");
            SetPassword(window, "パスワード", "short"); Press(window, "書き出す");
            Report("短いパスワードは断る", true, WindowTexts(window).Contains("8文字以上にして"));
            SetPassword(window, "パスワード", "ひみつの言葉12"); SetPassword(window, "もう一度", "ひみつの言葉13"); Press(window, "書き出す");
            Report("打ち間違いに気づく", true, WindowTexts(window).Contains("2つのパスワードが違います"));
            Shot("export");
            SetPassword(window, "もう一度", "ひみつの言葉12"); Press(window, "書き出す");
            Sleep(2000);
            Shot("export-dialog");
            Down(CTRL); Tap('A'); Up(CTRL); Type(file); Sleep(300); Tap(ENTER);
            string message = DoneText(settings, "BackupDone");
            Shot("export-done");
            before = Stored();
            int expect = before.Count(c => c.IsSnippet || c.Pinned);
            Report("書き出せる", "True True", message.Contains(expect + "件を書き出しました") + " " + File.Exists(file));
            Console.WriteLine("      " + message + " " + (File.Exists(file) ? new FileInfo(file).Length : 0) + "バイト");
            Press(settings, "戻る"); Sleep(500); CloseAll();
        });

        Try("読み込み", () =>
        {
            _coppe.Kill(); _coppe.WaitForExit();
            _data = Path.Combine(Path.GetTempPath(), "coppe-e2e-new-" + Guid.NewGuid().ToString("N"));      // 別のPCのつもり
            Directory.CreateDirectory(_data);
            StartCoppe();
            CloseAll();
            Copy("新しいPCのコピー");
            IntPtr settings = OpenSettingsWindow();
            Press(settings, "読み込む");
            Sleep(2000);
            Type(file); Sleep(300); Tap(ENTER);
            IntPtr window = WaitWindow("読み込む");
            SetPassword(window, "パスワード", "ちがう言葉1234"); Press(window, "読み込む");
            for (int i = 0; i < 100 && !WindowTexts(window).Contains("パスワードが違います"); i++) Sleep(100);
            Report("パスワードが違えば読み込まない", "True 1", WindowTexts(window).Contains("パスワードが違います") + " " + Stored().Count);
            Shot("import");
            _coppe.Refresh();
            TimeSpan importCpu = _coppe.TotalProcessorTime;
            var importTime = Stopwatch.StartNew();
            SetPassword(window, "パスワード", "ひみつの言葉12"); Press(window, "読み込む");
            string importDone = DoneText(settings, "BackupDone");
            _coppe.Refresh();
            Console.WriteLine("      " + importDone + "\n      読み込みにかかった時間 " + (importTime.ElapsedMilliseconds - 300) + "ms、coppe が使った CPU " + (long)(_coppe.TotalProcessorTime - importCpu).TotalMilliseconds + "ms");
            Press(settings, "戻る"); Sleep(500); CloseAll();
            string Show(IEnumerable<Clip> clips) => string.Join(" / ", clips.Select(c => c.Kind + ":" + c.Title + ":" + c.Folder + ":" + c.Pinned + ":" + c.Text));
            Report("別のPCに、登録したものとピン留めがそろう", Show(before.Where(c => c.IsSnippet || c.Pinned)), Show(Stored().Where(c => c.IsSnippet || c.Pinned)));
            Report("もとからある履歴は残る", true, Stored().Any(c => c.Text == "新しいPCのコピー"));
            Check("読み込んだ画像も貼り付けに使える", "320x200", () =>
            {
                OpenTap(); Tap(TAB); Tap(TAB); Sleep(500); Tap(ENTER); Sleep(900);
                return Ui(() => Clipboard.GetImage() is Image i ? i.Width + "x" + i.Height : "なし");
            });
            Check("読み込んだ登録したものを、すぐ使える", "高橋さま　お世話になっております。", () =>
            {
                OpenTap(); Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300); Shot("imported");
                Tap(ENTER); Sleep(500); Type("高橋"); Tap(ENTER);
            });
        });
        Try("履歴をすべて消す", () =>
        {
            Copy("消える履歴1"); Copy("消える履歴2");
            int kept = Stored().Count(c => c.IsSnippet || c.Pinned);
            int history = Stored().Count(c => !c.IsSnippet && !c.Pinned);
            IntPtr settings = OpenSettingsWindow();
            Press(settings, "履歴をすべて消す"); Shot("clear-ask");
            Report("確かめが出る", true, WindowTexts(settings).Contains("コピーの履歴をすべて消しますか？"));
            Tap(ENTER); Sleep(500);
            Report("そのままEnterでは消えない", history, Stored().Count(c => !c.IsSnippet && !c.Pinned));
            Press(settings, "履歴をすべて消す"); Tap(ESC); Sleep(500);
            Report("Escでは確かめだけが閉じて、設定は開いたまま", "False True", WindowTexts(settings).Contains("コピーの履歴をすべて消しますか？") + " " + IsWindowVisible(settings));
            Press(settings, "履歴をすべて消す"); Press(settings, "すべて消す");
            string done = DoneText(settings, "ClearDone"); Shot("clear-done");
            Report("履歴だけが消えて、その場に知らせが出る", history + "件を消しました 0 " + kept,
                done + " " + Stored().Count(c => !c.IsSnippet && !c.Pinned) + " " + Stored().Count(c => c.IsSnippet || c.Pinned));
            Press(settings, "戻る"); Sleep(500); CloseAll();
        });
        Try("直している間に履歴を消す", () =>
        {
            Copy("直す間に消える");
            Focus();
            OpenTap(); Sleep(300);
            Down(CTRL); Tap('E'); Up(CTRL); Sleep(600);
            IntPtr settings = SettingsFromTray();
            Press(settings, "履歴をすべて消す"); Press(settings, "すべて消す"); Sleep(500);
            PostMessage(settings, 0x0010, IntPtr.Zero, IntPtr.Zero); Sleep(500);       // 常駐アイコンから開いた設定を閉じる
            Invoke("戻る"); Sleep(600);
            Shot("clear-while-editing");
            Report("直している画面から戻ると、消した履歴は一覧に出ない", false, PanelTexts().Contains("直す間に消える"));
            CloseAll();
        });
        try { File.Delete(file); } catch (IOException) { }
        string log = Path.Combine(oldData, "error.log");
        if (File.Exists(log)) { _failed++; Console.WriteLine("FAIL  エラーが記録されている\n" + File.ReadAllText(log)); }
    }

    // ======== 日本語入力 ========

    private static void Ime()
    {
        StartCoppe();
        Copy("みかんの箱"); Copy("会議室の予約"); Copy("りんごの箱");
        void Word(string romaji) { foreach (char c in romaji.ToUpper()) { Tap(c); Sleep(60); } }
        Try("日本語入力", () =>
        {
            Ui(() => _box.Text = "");
            Focus();
            Tap(0x16); Sleep(800);      // IMEオン
            Word("kaigi"); Sleep(700);
            Shot("ime-form");
            Tap(ENTER); Sleep(400);
            string typed = Ui(() => _box.Text);
            Console.WriteLine("      日本語入力で打てた文字: " + typed);
            if (typed.All(c => c < 128)) { Console.WriteLine("      この環境では日本語入力が動かないので飛ばす"); _failed++; return; }
            Ui(() => _box.Text = "");

            Check("日本語入力がオンのまま、押して離して貼れる", "会議室の予約", () => Pick(1));
            Check("貼った後も、日本語入力がオンのまま", true, () =>
            {
                Ui(() => _box.Text = ""); Word("ka"); Sleep(400); Tap(ENTER); Sleep(300);
                return Ui(() => _box.Text).StartsWith("か");
            });
            Check("変換して検索し、Enterで決めて、もう一度Enterで貼れる", "会議室の予約", () =>
            {
                OpenTap();      // 日本語入力は自分では切り替えない。引き継がれるはず
                Sleep(800);     // 起動して最初の1回だけは、日本語入力の準備が終わるまで少しかかる
                Word("kaigi"); Sleep(600);
                Shot("ime-composing");
                for (int i = 0; i < 6 && !SearchText().Contains("会議"); i++) { Tap(0x20); Sleep(500); }
                Shot("ime-converting");
                Console.WriteLine("      検索欄: " + SearchText());
                Tap(ENTER); Sleep(600);
                Shot("ime-decided");
                Report("変換を決めるEnterでは貼り付かない", true, PanelVisible());
                Tap(ENTER);
            });
            Check("ひらがなのままでも、カタカナや違う表記を探せる", "みかんの箱", () =>
            {
                OpenTap();
                Word("mikann"); Sleep(500); Tap(ENTER); Sleep(500);
                Tap(ENTER);
            });
            Check("変換中のEscは変換の取り消しだけで、パネルは閉じない", true, () =>
            {
                OpenTap();
                Word("ringo"); Sleep(500); Tap(ESC); Sleep(500);
                bool open = PanelVisible();
                for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(300); }
                return open && !PanelVisible();
            });
            Check("変換の途中で検索中に、マウスで選んでも貼れる", "会議室の予約", () =>
            {
                OpenTap();
                Word("k"); Sleep(300); Tap(0x08); Sleep(300);
                GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
                Click(r.Left + 120, r.Top + 130 + 53); Click(r.Left + 120, r.Top + 130 + 53);
            });
            Check("変換の途中で貼ると、書きかけを確定してから貼る", "かいぎ会議室の予約", () =>
            {
                Word("kaigi"); Sleep(700);
                Pick(1); Sleep(600);
                Shot("ime-mid");
            });
            Check("変換の途中で検索を開いても、書きかけが消えない", "かいぎみかんの箱", () =>
            {
                Ui(() => _box.Select(0, 0));    // WinForms の入力欄は、これがないと戻ったときに全選択する
                Word("kaigi"); Sleep(700);
                OpenTap();
                Shot("ime-mid-open");
                Word("mikann"); Sleep(500); Tap(ENTER); Sleep(500); Tap(ENTER); Sleep(500);
            });
            Check("日本語入力のままでもSpaceで大きく表示でき、そのまま検索できる", "みかんの箱", () =>
            {
                OpenTap();
                int width = PanelSize().Width;
                Tap(0x20); Sleep(700);
                Shot("ime-large");
                string result = (PanelSize().Width > width * 1.3 ? "広がった" : "広がらない") + "「" + SearchText() + "」";
                Tap(0x20); Sleep(700);
                Report("日本語入力のままのSpaceで広がり、もう一度で戻る", "広がった「」 True", result + " " + (PanelSize().Width == width));
                Word("mikann"); Sleep(500); Tap(ENTER); Sleep(500); Tap(ENTER); Sleep(500);
            });
            Check("日本語入力がオンのまま、Cで続けて貼れる", "りんごの箱\r\nみかんの箱", () =>
            {
                Copy("みかんの箱"); Copy("りんごの箱");
                HoldOpen(); Tap('C'); Sleep(800); Tap('V'); Sleep(150); Up(ALT); Sleep(600);
            });
            Check("日本語を変換しながら穴埋めできる", "かいぎさま", () =>
            {
                OpenTap();
                Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(300);
                Invoke("追加"); Sleep(500);
                ((ValuePattern)Find("内容", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue("{{宛名}}さま");
                Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(500);
                Tap(ENTER); Sleep(600);
                Word("kaigi"); Sleep(500); Tap(ENTER); Sleep(400);
                Shot("ime-fill");
                Tap(ENTER); Sleep(500);
            });
            Check("編集でも日本語をそのまま打てる", "かいぎさまかい", () =>
            {
                Down(ALT); Tap('V'); WaitPanel(true); Sleep(400); Tap('E'); Sleep(400); Up(ALT); Sleep(400);
                Word("kai"); Sleep(400); Tap(ENTER); Sleep(300);
                Down(CTRL); Tap(ENTER); Up(CTRL);
            });

            foreach (int speed in new[] { 30, 60, 90, 130, 200, 300 })
                Check("打つ速さ " + speed + "ms でも、検索中の変換が途中で切れない", true, () =>
                {
                    OpenTap();
                    foreach (char c in "KAIGISHITU") { Down(c); Sleep(10); Up(c); Sleep(speed - 10); }
                    Sleep(600); Tap(0x20); Sleep(500);
                    string text = SearchText();
                    for (int i = 0; i < 6 && PanelVisible(); i++) { Tap(ESC); Sleep(200); }
                    if (text != "会議室") Console.WriteLine("      検索欄: " + text);
                    return text == "会議室";
                });

            string dir = Path.Combine(_data, "edge"); Directory.CreateDirectory(dir);
            string page = Path.Combine(dir, "ime.html");
            File.WriteAllText(page, "<!doctype html><meta charset=utf-8><title>coppe-ime</title><body style='margin:80px'><textarea autofocus style='width:400px;height:160px;font-size:16px' oninput=\"document.title='coppe-ime['+this.value+']'\"></textarea>");
            Copy("会議室の予約"); Copy("合間");
            Process.Start(new ProcessStartInfo(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                "--no-first-run --user-data-dir=\"" + dir + "\" --window-position=60,20 --window-size=800,600 --app=\"" + new Uri(page).AbsoluteUri + "\"") { UseShellExecute = false });
            for (int i = 0; i < 60 && !Title().Contains("coppe-ime"); i++) Sleep(500);
            Sleep(3000);
            Tap(0x16); Sleep(600);
            Word("kaigi"); Sleep(900);
            Pick(1); Sleep(1500);
            for (int i = 0; i < 40 && !Title().Contains("予約"); i++) Sleep(150);     // 検証機が遅いことがある
            Shot("ime-edge");
            Report("ブラウザで変換の途中に貼っても、書きかけを確定してから貼る", "coppe-ime[かいぎ会議室の予約]", Title());
            OpenTap();
            Word("kaigi"); Sleep(500);
            Report("ブラウザで日本語入力中に開いても、検索欄に引き継ぐ", "かいぎ", SearchText());
            for (int i = 0; i < 5 && PanelVisible(); i++) { Tap(ESC); Sleep(300); }
            Sleep(500);
            Tap(ENTER); Sleep(300);     // 残っていれば確定
            Down(CTRL); Tap(0x23); Up(CTRL); Sleep(200);
            Word("ka"); Sleep(500); Tap(ENTER); Sleep(500);
            Report("ブラウザでも、貼った後に日本語入力がオンのまま", true, Title().EndsWith("か]") || Title().Contains("か\n") || Title().Contains("予約か"));
            Console.WriteLine("      " + Title());
            Focus();

            Ui(() => _box.Text = "");
            Tap(0x1A); Sleep(500);      // IMEオフ
            Check("オフのときは、検索もオフで始まる", true, () =>
            {
                OpenTap(); Word("abc"); Sleep(400);
                string text = SearchText();
                Tap(ESC); Tap(ESC); Sleep(300);
                return text == "abc";
            });
        });
        Report("修飾キーが残らない", "", StuckKeys());
    }

    /// <summary>パネルの中に、その名前のボタンがあるか（待たずに見る）。</summary>
    private static AutomationElement PanelButton(string name)
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        return panel.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, name)));
    }

    private static void SearchClearAndAll()
    {
        CloseAll();
        Copy("見積りのメモ");
        CopyImage();
        Focus();
        OpenTap(); Sleep(300);
        Report("（何も打っていないときは）× が出ない", true, PanelButton("検索を消す") == null);
        Type("見積り"); Sleep(500);
        Report("文字を打つと、検索欄に × が出る", true, PanelButton("検索を消す") != null);
        Shot("search-clear");
        Invoke("検索を消す"); Sleep(400);
        Report("× を押すと、検索が消える", "", SearchText());
        Report("（消した後は）× が隠れる", true, PanelButton("検索を消す") == null);
        Type("見積"); Sleep(400);
        Report("× の後、そのまま続けて打てる", "見積", SearchText());
        CloseAll();

        // 画像のタブでは見つからないが、「すべて」にはある
        OpenTap(); Sleep(300);
        Tap(TAB); Tap(TAB); Sleep(400);
        Type("見積り"); Sleep(600);
        Shot("search-elsewhere");
        Report("ほかのタブで見つからなければ、「すべて」で見るボタンが出る（件数つき）", true, PanelButton("「すべて」で見る（1件）") != null);
        Invoke("「すべて」で見る（1件）"); Sleep(600);
        AutomationElement all = Find("すべて", ControlType.RadioButton);
        Report("押すと「すべて」に移り、同じ言葉のまま探す", "True 見積り", ((SelectionItemPattern)all.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected + " " + SearchText());
        Report("（「すべて」では）見つかったものが出る", true, ShownNames().Contains("見積りのメモ"));
        Type("ぽぽぽ"); Sleep(500);
        Report("「すべて」で見つからないときは、ボタンは出ない", false, PanelTexts().Contains("「すべて」で見る"));
        CloseAll();
    }

    private static void SaveImageFile()
    {
        CloseAll();
        string folder = Path.Combine(Path.GetTempPath(), "coppe-save-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(folder);
        CopyImage();
        Copy("保存の試しの文");

        // 文字の行には出ない
        Focus();
        OpenTap(); Sleep(300);
        Invoke("その他"); Sleep(500);
        Report("文字の行のメニューには「画像として保存…」がない", false, MenuNames().Contains("画像として保存…"));
        Tap(ESC); Sleep(200);
        CloseAll();

        IntPtr Ask()
        {
            Focus();
            OpenTap(); Sleep(300);
            Tap(TAB); Tap(TAB); Sleep(500);      // 画像のタブ
            Invoke("その他"); Sleep(500);
            AutomationElement item = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, "画像として保存…"), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
                ?? throw new Exception("メニューに「画像として保存…」がない");
            System.Windows.Rect r = item.Current.BoundingRectangle;
            Click((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));     // 保存の画面は待つので、押すのはマウスで
            return WaitWindow("画像を保存する場所を選ぶ");
        }

        // やめると、何も作らず、パネルに戻る
        Ask();
        Shot("save-dialog");
        // 保存の画面を開いている間に Alt+V を押しても、パネルは閉じず、保存の画面が前に出る
        Down(ALT); Tap('V'); Sleep(100); Up(ALT); Sleep(600);
        IntPtr saveDialog = FindWindow(null, "画像を保存する場所を選ぶ");
        Report("保存の画面を開いている間に Alt+V を押しても、パネルは閉じない", "True True True",
            PanelVisible() + " " + (saveDialog != IntPtr.Zero) + " " + (GetForegroundWindow() == saveDialog));
        Tap(ESC); Sleep(800);
        // Alt を離すと、画面によってはキーの案内に移るだけのことがある。そのときはもう一度
        if (FindWindow(null, "画像を保存する場所を選ぶ") != IntPtr.Zero) { Tap(ESC); Sleep(800); }
        Report("保存の画面でやめると、パネルは開いたまま", true, PanelVisible());
        CloseAll();

        // 場所と名前を入れて保存する
        string file = Path.Combine(folder, "保存した画像.png");
        Ask();
        Down(CTRL); Tap('A'); Up(CTRL);
        Type(file); Sleep(200); Tap(ENTER);
        for (int i = 0; i < 50 && !File.Exists(file); i++) Sleep(100);
        Sleep(500);
        string size = "なし";
        if (File.Exists(file)) using (var b = new Bitmap(file)) size = b.Width + "x" + b.Height;
        Report("画像として保存すると、PNG のファイルができる", "320x200", size);
        Report("（保存した後も）パネルは開いたまま", true, PanelVisible());
        // 一時フォルダは短い名前（RUNNER~1）と長い名前のどちらでも書かれうるので、中のファイルで確かめる
        string remembered = File.ReadAllLines(Path.Combine(_data, "settings.ini")).FirstOrDefault(l => l.StartsWith("ImageFolder="))?.Substring(12) ?? "";
        Report("保存したフォルダを覚えておく", true, remembered.Length > 0 && File.Exists(Path.Combine(remembered, "保存した画像.png")));
        CloseAll();
    }

    /// <summary>今開いている右クリックのメニューの項目。</summary>
    private static string[] MenuNames()
    {
        return AutomationElement.RootElement.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem))
            .Cast<AutomationElement>().Select(m => m.Current.Name).ToArray();
    }

    private static string SearchText()
    {
        return ((ValuePattern)Find("検索", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
    }

    // ======== パスワード管理アプリ ========

    private static void Password()
    {
        foreach (bool byMark in new[] { true, false })
        {
            // 1回目は除外アプリの一覧を空にして、アプリが付ける目印だけで防げるかを見る
            WriteSettings(byMark ? "ExcludedApps=" : "");
            Restart();
            Copy("普通のコピー");
            string how = byMark ? "（目印だけ）" : "（標準の設定）";
            string db = Environment.GetEnvironmentVariable("COPPE_KDBX");
            Vault("KeePass" + how, @"C:\Program Files\KeePass Password Safe 2\KeePass.exe", "\"" + db + "\" -pw:master", "KeePass", false);
            Vault("KeePassXC" + how, @"C:\Program Files\KeePassXC\KeePassXC.exe", "--pw-stdin \"" + db + "\"", "KeePassXC", true);
        }
    }

    private static void Vault(string name, string exe, string args, string title, bool stdin)
    {
        if (!File.Exists(exe)) { Console.WriteLine("      " + name + " がない"); _failed++; return; }
        Try(name, () =>
        {
            Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardInput = stdin });
            if (stdin) { p.StandardInput.WriteLine("master"); p.StandardInput.Close(); }
            for (int i = 0; i < 40 && !Title().Contains(title); i++) Sleep(500);
            Sleep(4000);
            Shot("vault-" + title);
            string clip = "";
            // 一覧の最初の項目を選んでパスワードをコピーする
            for (int i = 0; i < 6 && clip != "himitsu-Passw0rd"; i++)
            {
                if (i > 0) Tap(TAB);
                Tap(0x24); Tap(DOWN); Tap(0x24); Sleep(200);
                Down(CTRL); Tap('C'); Up(CTRL); Sleep(900);
                clip = Ui(() => Clipboard.GetText());
            }
            Shot("vault-copied-" + title);
            Report(name + " でパスワードをコピーできた（試験の前提）", "himitsu-Passw0rd", clip);
            Report(name + " のパスワードが履歴に残らない", false, Stored().Any(c => c.Text.Contains("himitsu")));
            p.Kill(); p.WaitForExit();
            Sleep(500);
            Focus();
        });
    }

    [StructLayout(LayoutKind.Sequential)] private struct NOTIFYICONIDENTIFIER { public int cbSize; public IntPtr hWnd; public int uID; public Guid guid; }
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);

    /// <summary>右クリックのメニュー（別の窓に出る）の項目を押す。</summary>
    private static void InvokeMenu(string name)
    {
        AutomationElement item = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
            ?? throw new Exception("メニューに「" + name + "」がない");
        ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
}
