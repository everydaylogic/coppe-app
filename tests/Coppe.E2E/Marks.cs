using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Coppe.Core;
using Coppe.Windows;
using Microsoft.Win32;

// 画像を直す：四角と矢印を描く、切り抜く、その間だけパネルを広げる。
internal static partial class Program
{
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool AskWorkArea(uint action, int param, out RECT value, uint flags);

    private const int CROSS = 32515, SIZE_WE = 32644, SIZE_NWSE = 32642;

    /// <summary>
    /// 色で位置が分かる画像。緑が横、青が縦の位置（0〜255）。赤はいつも 200。
    /// 切り抜いたり回したりした後に、どこの点なのかを読める。
    /// </summary>
    private static string PlacePicture(string name, int width, int height)
    {
        string path = Path.Combine(_data, name);
        using (var b = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        {
            BitmapData d = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            var row = new byte[d.Stride];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++) { row[x * 3] = (byte)(255 * y / (height - 1)); row[x * 3 + 1] = (byte)(255 * x / (width - 1)); row[x * 3 + 2] = 200; }
                Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, d.Stride);
            }
            b.UnlockBits(d);
            b.Save(path, ImageFormat.Png);
        }
        return path;
    }

    private static void CopyPlaces(string path)
    {
        Ui(() => { using (var b = new Bitmap(path)) Clipboard.SetImage(b); });
        Sleep(1500);
    }

    /// <summary>直している途中なら保存せずに戻り、パネルを閉じる。</summary>
    private static void LeaveAll()
    {
        if (PanelVisible())
        {
            Tap(ESC); Sleep(400);
            if (PanelVisible() && TryFind("保存せずに戻る", ControlType.Button, 200) != null) { Invoke("保存せずに戻る"); Sleep(400); }
        }
        CloseAll();
    }

    private static void OpenPictureEdit()
    {
        LeaveAll();
        Focus();
        OpenTap(); Sleep(300);
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(900);
    }

    private static Rectangle PanelBox()
    {
        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT r);
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static AutomationElement ImageArea()
    {
        AutomationElement panel = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        for (int i = 0; i < 20; i++, Thread.Sleep(100))
            if (panel.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "ImageView")) is AutomationElement found) return found;
        throw new Exception("画像を直す所が見つからない");
    }

    /// <summary>描いた数など。「四角 1、矢印 0」のような文字。</summary>
    private static string MarkCount() => ImageArea().Current.HelpText;

    /// <summary>画像の点（回した後の、切り抜く前の座標）が、画面のどこに見えているか。</summary>
    private static Point OnImage(double x, double y, int width, int height, double dpi = 1)
    {
        System.Windows.Rect area = ImageArea().Current.BoundingRectangle;
        double pad = 6 * dpi, scale = Math.Min(dpi, Math.Min((area.Width - pad * 2) / width, (area.Height - pad * 2) / height));
        return new Point((int)Math.Round(area.Left + area.Width / 2 + (x - width / 2.0) * scale), (int)Math.Round(area.Top + area.Height / 2 + (y - height / 2.0) * scale));
    }

    /// <summary>画像の下のボタンや欄を、上の段から、左から順に。段の区切りは /。重なっていたり、パネルからはみ出していたりしたら、そう書く。</summary>
    private static string ImageRows(Rectangle panel)
    {
        // 後ろに隠れている一覧にも「登録」などがあるので、名前ではなく、部品の名前で選ぶ
        string[] parts = { "ToolBoxButton", "ToolArrowButton", "ToolCropButton", "InkRed", "InkBlack", "InkWhite", "WholeButton", "ImageUndo", "ImageRedo", "TurnLeft", "TurnRight",
            "ScaleSlider", "WidthBox", "HeightBox", "EditNew", "EditSave", "EditOk" };
        AutomationElement root = AutomationElement.FromHandle(FindWindow(null, "coppe パネル"));
        var found = new List<KeyValuePair<string, System.Windows.Rect>>();
        foreach (ControlType type in new[] { ControlType.RadioButton, ControlType.Button, ControlType.Slider, ControlType.Edit })
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
                if (parts.Contains(e.Current.AutomationId) && !e.Current.IsOffscreen && !e.Current.BoundingRectangle.IsEmpty)
                    found.Add(new KeyValuePair<string, System.Windows.Rect>(e.Current.Name, e.Current.BoundingRectangle));
        string line = "";
        System.Windows.Rect last = System.Windows.Rect.Empty;
        foreach (var f in found.OrderBy(f => Math.Round((f.Value.Top + f.Value.Height / 2) / 14)).ThenBy(f => f.Value.Left))
        {
            bool same = !last.IsEmpty && f.Value.Top < last.Bottom - 6;
            line += (line == "" ? "" : same ? " " : " / ") + f.Key;
            if (same && f.Value.Left < last.Right - 1) line += "（重なる）";
            if (f.Value.Left < panel.Left + 10 || f.Value.Right > panel.Right - 10 || f.Value.Bottom > panel.Bottom) line += "（はみ出す）";
            last = f.Value;
        }
        return line;
    }

    private static void DragOn(double x1, double y1, double x2, double y2, int width, int height)
    {
        Drag(OnImage(x1, y1, width, height), OnImage(x2, y2, width, height));
        Sleep(120); Drop(); Sleep(250);
    }

    private static void PickTool(string name)
    {
        ((SelectionItemPattern)Find(name, ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); Sleep(200);
    }

    private static bool Picked(string name) => ((SelectionItemPattern)Find(name, ControlType.RadioButton).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected;

    /// <summary>貼った画像を調べる。</summary>
    private static string Pasted(Func<Bitmap, string> look) => Ui(() =>
    {
        if (!(Clipboard.GetImage() is Image i)) return "画像がない";
        using (var b = new Bitmap(i)) return b.Width + "x" + b.Height + " " + look(b);
    });

    private static string ColorAt(Bitmap b, double x, double y)
    {
        Color c = b.GetPixel((int)Math.Max(0, Math.Min(b.Width - 1, x)), (int)Math.Max(0, Math.Min(b.Height - 1, y)));
        bool Near(int r, int g, int bl) => Math.Abs(c.R - r) < 14 && Math.Abs(c.G - g) < 14 && Math.Abs(c.B - bl) < 14;
        return Near(0xE5, 0x28, 0x1F) ? "赤" : Near(0x11, 0x11, 0x11) ? "黒" : Near(255, 255, 255) ? "白" : Math.Abs(c.R - 200) < 8 ? "地" : "ほか" + c.R + "," + c.G + "," + c.B;
    }

    /// <summary>そこに線があるか。引いた所は、画面の点に合わせて1〜2px ずれるので、すぐ隣まで見る。</summary>
    private static string LineAt(Bitmap b, int x, int y) =>
        Enumerable.Range(-1, 3).Any(dx => Enumerable.Range(-1, 3).Any(dy => ColorAt(b, x + dx, y + dy) == "赤")) ? "赤" : "線がない";

    private static string CursorKind()
    {
        uint mine = GetCurrentThreadId(), panel = GetWindowThreadProcessId(FindWindow(null, "coppe パネル"), IntPtr.Zero);
        if (!AttachThreadInput(mine, panel, true)) return "つなげない";
        IntPtr now = GetCursor();
        AttachThreadInput(mine, panel, false);
        foreach (var known in new[] { (32512, "矢印"), (CROSS, "十字"), (SIZE_WE, "左右"), (SIZE_NWSE, "斜め"), (32645, "上下"), (32643, "逆の斜め"), (32646, "十字の矢印") })
            if (now == LoadCursorOf(IntPtr.Zero, (IntPtr)known.Item1)) return known.Item2;
        return "握った手";
    }

    private static string HoverKind(Point at) { SetCursorPos(at.X - 40, at.Y - 40); Sleep(80); SetCursorPos(at.X, at.Y); Sleep(250); return CursorKind(); }

    private static void Marks()
    {
        StartCoppe();
        LeaveAll();
        Try("広げて、戻す", MarksPanel);
        Try("四角と矢印を描く", MarksDraw);
        Try("選んで直す", MarksPick);
        Try("切り抜く", MarksCrop);
        Try("回しても、付いてくる", MarksTurn);
        Try("取り消す・やり直す", MarksUndo);
        Try("戻るとき", MarksLeave);
        Try("描いている間の速さ", MarksSpeed);
        Try("暗い画面、大きい文字、拡大した画面", MarksLook);
        LeaveAll();
        string log = Path.Combine(_data, "error.log");
        Report("（画像を直している間に）エラーの記録がない", "", File.Exists(log) ? File.ReadAllText(log) : "");
    }

    private static void MarksPanel()
    {
        CopyPlaces(PlacePicture("広い画像.png", 1920, 1080));
        LeaveAll(); Focus(); OpenTap(); Sleep(500);
        Rectangle list = PanelBox();
        Shot("marks-list");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(900);
        Rectangle wide = PanelBox();
        Rectangle screen = Screen.PrimaryScreen.WorkingArea;
        Shot("marks-open");
        Report("画像を直す間だけ、700×590 に広がる", "440x470 700x590", list.Width + "x" + list.Height + " " + wide.Width + "x" + wide.Height);
        int x = Math.Max(screen.Left, Math.Min(list.Left + 220 - 350, screen.Right - 700)), y = Math.Max(screen.Top, Math.Min(list.Top + 235 - 295, screen.Bottom - 590));
        Report("今のパネルの真ん中を中心に広がり、画面からはみ出さない", x + "," + y, wide.Left + "," + wide.Top);
        Report("開いたときは、四角と赤", "True True", Picked("四角") + " " + Picked("赤"));
        Report("道具の段と、画像全体の段に分かれて、重ならずに並ぶ", "四角 矢印 切り抜く 赤 黒 白 取り消す やり直す / 左に回す 右に回す 大きさ 幅 高さ / 登録 保存 貼り付け", ImageRows(wide));
        PickTool("切り抜く");
        Report("（切り抜くのとき）", "四角 矢印 切り抜く 切り抜きを外す 取り消す やり直す / 左に回す 右に回す 大きさ 幅 高さ / 登録 保存 貼り付け", ImageRows(wide));
        PickTool("四角");
        Report("元の大きさは、右上に出る", true, PanelTexts().Contains("元の大きさ 1920 × 1080"));
        Report("大きな画像が、横いっぱいに見える", true, ImageArea().Current.BoundingRectangle.Width >= 660);
        Tap(ESC); Sleep(600);
        Report("何もせず戻ると、確かめずに、元の場所と大きさに戻る", list.ToString() + " False", PanelBox() + " " + (TryFind("保存せずに戻る", ControlType.Button, 200) != null));

        // 直している間に動かしたら、その場所で縮む
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(900);
        wide = PanelBox();
        var bar = new Point(wide.Left + 500, wide.Top + 24);
        int dx = wide.Left > 60 ? -50 : 50;
        Drag(bar, new Point(bar.X + dx, bar.Y + 20)); Drop(); Sleep(400);
        Rectangle moved = PanelBox();
        Tap(ESC); Sleep(600);
        Rectangle back = PanelBox();
        Report("直している間に動かしたら、その場所のまま縮む", "True 440x470 True", (moved.Left != wide.Left) + " " + back.Width + "x" + back.Height + " "
            + (Math.Abs(back.Left + 220 - moved.Left - 350) <= 2 && Math.Abs(back.Top + 235 - moved.Top - 295) <= 2));
        LeaveAll();

        // 直している途中で貼って閉じても、次はいつもの大きさ
        OpenPictureEdit();
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1500);
        Focus(); OpenTap(); Sleep(400);
        Report("直してから貼った後も、次はいつもの大きさで開く", "440x470", PanelBox().Width + "x" + PanelBox().Height);
        LeaveAll();

        // 「登録」に進むと、名前の画面はいつもの大きさ
        OpenPictureEdit();
        Down(CTRL); Down(SHIFT); Tap('S'); Up(SHIFT); Up(CTRL); Sleep(1200);
        Report("登録の画面に進むと、いつもの大きさに戻る", "440x470 True", PanelBox().Width + "x" + PanelBox().Height + " " + PanelTexts().Contains("登録する"));
        Shot("marks-register");
        LeaveAll();

        // 文の編集は、今までどおり
        Copy("文の編集の大きさ");
        OpenPictureEdit();
        Report("文の編集では、広げない", "440x470", PanelBox().Width + "x" + PanelBox().Height);
        LeaveAll();
    }

    private static void MarksDraw()
    {
        const int W = 1200, H = 700;
        CopyPlaces(PlacePicture("描く画像.png", W, H));
        OpenPictureEdit();
        Report("画像の上は、十字のカーソル", "十字", HoverKind(OnImage(600, 350, W, H)));
        // 5px のドラッグは、描かない
        Point p = OnImage(600, 350, W, H);
        SetCursorPos(p.X, p.Y); Sleep(60); mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(50); SetCursorPos(p.X + 5, p.Y + 4); Sleep(60); Drop(); Sleep(200);
        Report("短いドラッグでは、描かない", "四角 0、矢印 0", MarkCount());
        DragOn(200, 150, 500, 350, W, H);
        Report("引くと、四角が描ける", "四角 1、矢印 0", MarkCount());
        PickTool("矢印");
        PickTool("黒");
        DragOn(700, 200, 950, 500, W, H);
        PickTool("四角"); PickTool("白");
        DragOn(1000, 600, 800, 560, W, H);      // 右下から左上へ引いても
        Report("矢印と、逆向きに引いた四角も描ける", "四角 2、矢印 1", MarkCount());
        SetCursorPos(5, 5); Sleep(200);
        Shot("marks-drawn");
        // 描きかけを Esc でやめる
        Drag(OnImage(100, 500, W, H), OnImage(300, 650, W, H)); Sleep(150);
        Report("（描いている途中は、1つ増えている）", "四角 3、矢印 1", MarkCount());
        Tap(ESC); Sleep(250);
        Report("描いている途中に Esc で、その1つだけやめる", "四角 2、矢印 1 True", MarkCount() + " " + PanelVisible());
        Drop(); Sleep(200);
        Report("（Esc の後に離しても）増えない", "四角 2、矢印 1", MarkCount());
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1800);
        Report("貼ると、描いたとおりに焼き付いている", "1200x700 四角の線:赤 四角の中:地 矢の先:黒 矢の先の外:地 根元:黒 白い四角:白 そのふち:黒",
            Pasted(b => "四角の線:" + ColorAt(b, 350, 150) + " 四角の中:" + ColorAt(b, 350, 250) + " 矢の先:" + ColorAt(b, 706, 207) + " 矢の先の外:" + ColorAt(b, 692, 190)
                + " 根元:" + ColorAt(b, 944, 493) + " 白い四角:" + ColorAt(b, 900, 560) + " そのふち:" + (Enumerable.Range(552, 7).Any(y => b.GetPixel(900, y).R < 110) ? "黒" : "なし")));
        // 1200×700 では、編集画面の 2px が仕上がりの 3.7px になる。端の薄い所を除いた、はっきり赤い所を数える
        Report("線は太すぎない", "1200x700 True", Pasted(b =>
        {
            int red = Enumerable.Range(140, 21).Count(y => ColorAt(b, 350, y) == "赤");
            Console.WriteLine("      線の太さ " + red);
            return (red == 2 || red == 3).ToString();
        }));
        Report("元の画像は、一覧に残っていて、描かれていない", true, Stored().Count(c => c.Kind == ClipKind.Image && c.Width == W && c.Height == H) >= 2);

        // 半分に縮めて貼る。線も一緒に細くなり、位置は合ったまま
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(200, 150, 500, 350, W, H);
        ((RangeValuePattern)Find("大きさ", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(50); Sleep(300);
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1500);
        Report("縮めても、四角の位置が合っている", "600x350 赤 赤 地", Pasted(b => LineAt(b, 175, 75) + " " + LineAt(b, 100, 120) + " " + ColorAt(b, 175, 120)));
    }

    private static void MarksPick()
    {
        const int W = 1200, H = 700;
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(300, 200, 600, 400, W, H);
        PickTool("矢印");
        DragOn(800, 200, 1000, 400, W, H);
        Point line = OnImage(450, 200, W, H);
        Report("描いたものに乗せると、矢印のカーソル", "矢印", HoverKind(line));
        Click(line.X, line.Y); Sleep(300);
        Shot("marks-picked");
        PickTool("黒");
        Report("選んで色を変えても、数は変わらない", "四角 1、矢印 1", MarkCount());
        Drag(line, OnImage(450, 300, W, H)); Sleep(150);
        Report("動かしている間は、握った手", "握った手", CursorKind());
        Drop(); Sleep(250);
        // 右下の角を引いて広げる
        Report("角の丸の上は、斜めのカーソル", "斜め", HoverKind(OnImage(600, 500, W, H)));
        DragOn(600, 500, 700, 600, W, H);
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1500);
        Report("選んだ四角だけ、色と場所と大きさが変わる", "1200x700 上:黒 右:黒 元の所:地 矢印:赤",
            Pasted(b => "上:" + ColorAt(b, 450, 300) + " 右:" + ColorAt(b, 700, 450) + " 元の所:" + ColorAt(b, 450, 200) + " 矢印:" + ColorAt(b, 900, 300)));

        // 消す。× と Delete。画像の端でも × が押せる
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(1000, 2, 1199, 200, W, H);       // 右上の端
        Point top = OnImage(1100, 1, W, H);
        Click(top.X, top.Y); Sleep(300);
        Shot("marks-edge");
        System.Windows.Rect area = ImageArea().Current.BoundingRectangle;
        Point corner = OnImage(1199, 2, W, H);
        int cx = (int)Math.Min(corner.X + 10, area.Right - 12), cy = (int)Math.Max(corner.Y - 10, area.Top + 12);
        Click(cx, cy); Sleep(300);
        Report("画像の端に描いたものも、× で消せる", "四角 0、矢印 0", MarkCount());
        DragOn(300, 200, 600, 400, W, H);
        SetField("幅", "900"); Find("幅", ControlType.Edit).SetFocus(); Sleep(200);
        Click(line.X, line.Y); Sleep(700);
        Tap(0x2E); Sleep(300);
        Report("選んで Delete で消せる（幅の欄は変わらない）", "四角 0、矢印 0 900", MarkCount() + " " + FieldValue("幅"));
        // 選んだまま、空いている所を引くと、新しく描ける
        DragOn(300, 200, 600, 400, W, H);
        Click(line.X, line.Y); Sleep(700);
        DragOn(700, 450, 900, 600, W, H);
        Report("選んでいても、空いている所を引けば新しく描ける", "四角 2、矢印 0", MarkCount());
        LeaveAll();
    }

    private static void MarksCrop()
    {
        const int W = 1200, H = 700;
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(400, 250, 700, 450, W, H);
        Point line = OnImage(550, 250, W, H);
        Click(line.X, line.Y); Sleep(300);
        PickTool("切り抜く");
        Report("切り抜くを選ぶと、色の代わりに「切り抜きを外す」が出る（まだ押せない）", "True False False",
            (TryFind("赤", ControlType.RadioButton, 200) == null) + " " + (TryFind("切り抜きを外す", ControlType.Button, 500) == null) + " " + Find("切り抜きを外す", ControlType.Button).Current.IsEnabled);
        DragOn(300, 200, 306, 205, W, H);
        Report("小さすぎる枠は、無視する", "四角 1、矢印 0", MarkCount());
        DragOn(300, 200, 900, 500, W, H);
        Report("引くと、幅と高さが切り抜いた大きさになる", "四角 1、矢印 0、切り抜きあり True True",
            MarkCount() + " " + (Math.Abs(int.Parse(FieldValue("幅")) - 600) <= 3) + " " + (Math.Abs(int.Parse(FieldValue("高さ")) - 300) <= 3));
        SetCursorPos(5, 5); Sleep(200);
        Shot("marks-crop");
        Report("辺の上は左右、角は斜め、中は矢印、外は十字のカーソル", "左右 斜め 矢印 十字",
            HoverKind(OnImage(300, 350, W, H)) + " " + HoverKind(OnImage(300, 200, W, H)) + " " + HoverKind(OnImage(800, 330, W, H)) + " " + HoverKind(OnImage(100, 100, W, H)));
        // 左の辺を引く。50% に縮めてからでも、割合はそのまま
        ((RangeValuePattern)Find("大きさ", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(50); Sleep(300);
        DragOn(300, 350, 200, 380, W, H);
        Report("縮めた後に辺を引くと、割合を保って幅が変わり、高さはそのまま", "True True True",
            (Math.Abs(int.Parse(FieldValue("幅")) - 350) <= 3) + " " + (Math.Abs(int.Parse(FieldValue("高さ")) - 150) <= 2) + " " + PanelTexts().Contains("50%"));
        // 動かしている途中の Esc は、その動きだけやめる
        string before = FieldValue("幅");
        Drag(OnImage(900, 350, W, H), OnImage(1100, 350, W, H)); Sleep(150);
        string during = FieldValue("幅");
        Tap(ESC); Sleep(250); Drop(); Sleep(200);
        Report("枠を動かしている途中の Esc は、動かす前の枠に戻す", "True True 切り抜きあり", (during != before) + " " + (FieldValue("幅") == before) + " " + MarkCount().Split('、').Last());
        // 中をつかむと、枠ごと動く
        DragOn(550, 350, 650, 400, W, H);
        Report("中をつかんで動かしても、大きさは同じ", before, FieldValue("幅"));
        ((RangeValuePattern)Find("大きさ", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(100); Sleep(300);
        PickTool("四角");
        SetCursorPos(5, 5); Sleep(200);
        Shot("marks-crop-box");
        Report("四角に切り替えても、切り抜きは残る", true, MarkCount().EndsWith("切り抜きあり"));
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1800);
        // 枠は (300,250)〜(1000,550)。中の四角 (400,250)〜(700,450) は、左上から (100,0)
        Report("貼ると、枠の中だけになる（四角も切れて付いてくる）", "True 左上が300,250:True 左の線:赤 右の線:赤",
            Ui(() =>
            {
                if (!(Clipboard.GetImage() is Image i)) return "画像がない";
                using (var b = new Bitmap(i))
                {
                    Color c = b.GetPixel(4, 4);
                    return (Math.Abs(b.Width - 700) <= 4 && Math.Abs(b.Height - 300) <= 3) + " 左上が300,250:" + (Math.Abs(c.G - 255 * 304 / 1200) <= 3 && Math.Abs(c.B - 255 * 254 / 700) <= 3)
                        + " 左の線:" + ColorAt(b, 100, 100) + " 右の線:" + ColorAt(b, 400, 100);
                }
            }));

        // 外を引けば引き直し、「切り抜きを外す」では描いたものを消さない
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(400, 250, 700, 450, W, H);
        PickTool("切り抜く");
        DragOn(300, 200, 500, 300, W, H);
        DragOn(700, 400, 1100, 600, W, H);
        Report("暗い所を引くと、枠を引き直せる", true, Math.Abs(int.Parse(FieldValue("幅")) - 400) <= 3);
        Invoke("切り抜きを外す"); Sleep(300);
        Report("切り抜きを外しても、描いたものは残る", "四角 1、矢印 0 1200 False", MarkCount() + " " + FieldValue("幅") + " " + Find("切り抜きを外す", ControlType.Button).Current.IsEnabled);
        LeaveAll();
    }

    private static void MarksTurn()
    {
        const int W = 1200, H = 700;
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(200, 150, 500, 350, W, H);
        PickTool("切り抜く");
        DragOn(100, 100, 800, 600, W, H);
        string size = FieldValue("幅") + "x" + FieldValue("高さ");
        for (int i = 0; i < 8; i++) { Invoke("右に回す"); Sleep(150); }
        Report("8回まわして元の向きに戻ると、大きさも元どおり", size, FieldValue("幅") + "x" + FieldValue("高さ"));
        Invoke("右に回す"); Sleep(400);
        SetCursorPos(5, 5); Sleep(200);
        Shot("marks-turned");
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1800);
        // 右に回すと、枠の中の (x, y) は (500 - y, x) に来る。四角の上の線 (250,50) は (450,250)、左の線 (100,150) は (350,100)
        Report("右に回して貼ると、四角も一緒に回っている", "True 赤 赤 地", Ui(() =>
        {
            if (!(Clipboard.GetImage() is Image i)) return "画像がない";
            using (var b = new Bitmap(i)) return (Math.Abs(b.Width - 500) <= 3 && Math.Abs(b.Height - 700) <= 3) + " " + ColorAt(b, b.Width - 50, 250) + " " + ColorAt(b, b.Width - 150, 100) + " " + ColorAt(b, b.Width - 150, 250);
        }));
    }

    private static void MarksUndo()
    {
        const int W = 1200, H = 700;
        void Ctrl(int key) { Down(CTRL); Tap(key); Up(CTRL); Sleep(300); }
        string State() => MarkCount() + " " + FieldValue("幅") + "x" + FieldValue("高さ") + (Find("取り消す", ControlType.Button).Current.IsEnabled ? " 戻せる" : " 戻せない") + (Find("やり直す", ControlType.Button).Current.IsEnabled ? " やり直せる" : "");
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        Report("開いたときは、取り消すが押せない", "四角 0、矢印 0 1200x700 戻せない", State());
        Point empty = OnImage(1000, 600, W, H);
        Click(empty.X, empty.Y); Sleep(300);
        DragOn(300, 200, 600, 400, W, H);
        Point line = OnImage(450, 200, W, H);
        DragOn(450, 200, 450, 300, W, H);       // 線をつかんで下へ動かす
        Tap(0x2E); Sleep(300);                  // 消す
        PickTool("切り抜く");
        DragOn(200, 100, 800, 600, W, H);
        Invoke("右に回す"); Sleep(300);
        // スライダーのつまみを引く。途中で何度も変わっても、戻すのは1回
        System.Windows.Rect slider = Find("大きさ", ControlType.Slider).Current.BoundingRectangle;
        Drag(new Point((int)slider.Right - 6, (int)(slider.Top + slider.Height / 2)), new Point((int)(slider.Left + slider.Width / 2), (int)(slider.Top + slider.Height / 2))); Sleep(200); Drop(); Sleep(300);
        string shrunk = FieldValue("幅");
        Report("（いろいろ変えた）", "四角 0、矢印 0、切り抜きあり True", MarkCount() + " " + (int.Parse(shrunk) < 400));
        SetCursorPos(5, 5); Sleep(200);
        Shot("marks-undo");
        Click((int)Find("四角", ControlType.RadioButton).Current.BoundingRectangle.Left + 20, (int)Find("四角", ControlType.RadioButton).Current.BoundingRectangle.Top + 12); Sleep(300);
        Ctrl('Z');
        string a = State();
        Ctrl('Z');
        string b = State();
        Ctrl('Z');
        Report("Ctrl+Z で、縮める、回す、切り抜く、の順に1つずつ戻る", "500x600 600x500 1200x700", string.Join(" ", new[] { a, b, State() }.Select(t => t.Split(' ').First(x => x.Contains("x")))));
        Report("（切り抜きを戻すと）切り抜いていない", "四角 0、矢印 0 1200x700 戻せる やり直せる", State());
        Invoke("取り消す"); Sleep(300);
        Report("ボタンでも戻せて、消した四角が戻る", "四角 1、矢印 0 1200x700 戻せる やり直せる", State());
        Ctrl('Z'); Ctrl('Z');
        Report("動かした分、描いた分も戻る", "四角 0、矢印 0 1200x700 戻せない やり直せる", State());
        Report("（全部戻したら）保存は押せない", false, Find("保存", ControlType.Button).Current.IsEnabled);
        Ctrl('Z');
        Ctrl('Y');
        // マウスだけでも。ボタンを押してやり直し、取り消し、またやり直す
        void Press(string name) { System.Windows.Rect b = Find(name, ControlType.Button).Current.BoundingRectangle; Click((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2)); Sleep(700); }
        Press("やり直す");
        string redone = State();
        Press("取り消す"); Press("取り消す");
        string undone = State();
        Press("やり直す"); Press("やり直す");
        Report("Ctrl+Y でも、ボタンでもやり直せる", "四角 1、矢印 0 1200x700 戻せる やり直せる|四角 0、矢印 0 1200x700 戻せない やり直せる|四角 1、矢印 0 1200x700 戻せる やり直せる", redone + "|" + undone + "|" + State());
        Shot("marks-redo");
        // 動かした後の場所に描かれているか、貼って見る
        Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1500);
        Report("やり直したものを貼ると、動かした後の場所にある", "1200x700 赤 地", Pasted(p => ColorAt(p, 450, 300) + " " + ColorAt(p, 450, 200)));

        // 幅の欄に打っている間の Ctrl+Z は、その欄のもの。描いたものは消えない
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(300, 200, 600, 400, W, H);
        System.Windows.Rect width = Find("幅", ControlType.Edit).Current.BoundingRectangle;
        Click((int)(width.Left + 30), (int)(width.Top + width.Height / 2)); Sleep(300);
        Ctrl('A'); Tap('6'); Tap('0'); Tap('0'); Sleep(300);
        Report("（幅を打つ）", "四角 1、矢印 0 600x350 戻せる", State());
        Ctrl('Z');
        Report("幅の欄の Ctrl+Z では、描いたものは消えない", "四角 1、矢印 0", MarkCount());
        Ctrl('A'); Tap('6'); Tap('0'); Tap('0'); Sleep(300);
        Invoke("取り消す"); Sleep(300);
        Report("打った数字は、ボタンでまとめて1回で戻る", "四角 1、矢印 0 1200x700 戻せる やり直せる", State());
        LeaveAll();
    }

    private static void MarksLeave()
    {
        const int W = 1200, H = 700;
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        OpenPictureEdit();
        DragOn(200, 150, 500, 350, W, H);
        Report("描くと、保存が押せる", true, Find("保存", ControlType.Button).Current.IsEnabled);
        Tap(ESC); Sleep(500);
        Report("描いてから戻ろうとすると、確かめる", true, TryFind("保存せずに戻る", ControlType.Button, 1500) != null);
        Tap(ESC); Sleep(500);
        Report("（編集を続けると）描いたものは残っている", "四角 1、矢印 0", MarkCount());
        Point line = OnImage(350, 150, W, H);
        Click(line.X, line.Y); Sleep(300); Tap(0x2E); Sleep(300);
        PickTool("切り抜く");
        DragOn(300, 200, 900, 500, W, H);
        Invoke("切り抜きを外す"); Sleep(300);
        Report("描いて消し、切り抜いて外したら、保存は押せない", false, Find("保存", ControlType.Button).Current.IsEnabled);
        Tap(ESC); Sleep(600);
        Report("（元どおりなら）確かめずに戻る", "False 440", (TryFind("保存せずに戻る", ControlType.Button, 300) != null) + " " + PanelBox().Width);
        LeaveAll();

        // 登録した画像に描いて、上書きする
        OpenPictureEdit();
        Down(CTRL); Down(SHIFT); Tap('S'); Up(SHIFT); Up(CTRL); Sleep(1200);
        SetField("名前", "描く登録"); Down(CTRL); Tap('S'); Up(CTRL); Sleep(900);
        LeaveAll(); Focus();
        OpenSnippetTitled("描く登録");
        Down(CTRL); Tap('E'); Up(CTRL); Sleep(900);
        Report("登録した画像も、広げて直せる", 700, PanelBox().Width);
        DragOn(200, 150, 500, 350, W, H);
        Shot("marks-snippet");
        Report("描いて上書きすると元に戻せないことを知らせる", true, PanelTexts().Contains("上書きすると、元の画像には戻せません。"));
        Down(CTRL); Tap('S'); Up(CTRL); Sleep(1500);
        Report("上書きした後は、いつもの大きさに戻る", "440 1", PanelBox().Width + " " + Stored().Count(c => c.IsSnippet && c.Title == "描く登録"));
        Tap(ENTER); Sleep(1000);
        Report("上書きした登録を貼ると、描いたものが入っている", "1200x700 赤", Pasted(b => ColorAt(b, 350, 150)));
    }

    private static void MarksSpeed()
    {
        CopyPlaces(PlacePicture("4Kの画像.png", 3840, 2160));
        OpenPictureEdit();
        TimeSpan Cpu() { _coppe.Refresh(); return _coppe.TotalProcessorTime; }
        void Run(string what, Point from)
        {
            Drag(from, new Point(from.X + 60, from.Y + 40)); Sleep(300);
            long worst = 0;
            TimeSpan start = Cpu();
            const int steps = 150;
            for (int i = 0; i < steps; i++)
            {
                SetCursorPos(from.X + 60 + (int)(180 * Math.Sin(i / 12.0) + 180), from.Y + 40 + (int)(90 * Math.Cos(i / 9.0) + 90));
                if (i % 8 == 0) worst = Math.Max(worst, Responds());
                Sleep(16);
            }
            double cpu = (Cpu() - start).TotalMilliseconds;
            Drop(); Sleep(300);
            Console.WriteLine("      " + what + ": 1回動かすごとに CPU " + (cpu / steps).ToString("0.0") + "ms、応答 最悪 " + worst + "ms");
            Report(what + "の間も、応答が遅れない", true, worst < 300);
        }
        Point at = OnImage(600, 400, 3840, 2160);
        Run("4Kの画像に四角を描く", at);
        PickTool("切り抜く");
        Run("4Kの画像を切り抜く", at);
        var sw = Stopwatch.StartNew();
        Down(CTRL); Tap(ENTER); Up(CTRL);
        while (PanelVisible() && sw.ElapsedMilliseconds < 8000) Thread.Sleep(5);
        Console.WriteLine("      4Kの画像を、描いて切り抜いて貼るまで " + sw.ElapsedMilliseconds + "ms");
        // パネルが閉じた後で、画像がクリップボードに置かれる。何秒かかるかは検証機によるので、置かれるまで待つ
        bool cut = false;
        while (!(cut = Ui(() => Clipboard.GetImage() is Image i && i.Width > 200 && i.Width < 3840)) && sw.ElapsedMilliseconds < 5000) Sleep(100);
        Console.WriteLine("      クリップボードに置かれるまで " + sw.ElapsedMilliseconds + "ms");
        Report("4Kの画像も、切り抜いて貼れる", true, cut);
    }

    private static void SetBigText(bool on)
    {
        LeaveAll();
        _coppe.Kill(); _coppe.WaitForExit();
        string path = Path.Combine(_data, "settings.ini");
        var lines = (File.Exists(path) ? File.ReadAllLines(path) : new string[0]).Where(l => !l.StartsWith("BigText=")).ToList();
        lines.Add("BigText=" + (on ? "1" : "0"));
        File.WriteAllLines(path, lines);
        StartCoppe();
        LeaveAll();
    }

    private static void MarksLook()
    {
        const int W = 1200, H = 700;
        CopyPlaces(Path.Combine(_data, "描く画像.png"));
        const string personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        void Light(object value)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(personalize))
                if (value == null) key.DeleteValue("AppsUseLightTheme", false); else key.SetValue("AppsUseLightTheme", value, RegistryValueKind.DWord);
            SendMessageTimeoutText((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 2, 3000, out _);
            Sleep(800);
        }
        object before;
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(personalize)) before = key.GetValue("AppsUseLightTheme");
        try
        {
            Light(0);
            OpenPictureEdit();
            DragOn(200, 150, 500, 350, W, H);
            Point line = OnImage(350, 150, W, H);
            Click(line.X, line.Y); Sleep(300);
            Shot("marks-dark");
            LeaveAll();
        }
        finally { Light(before); }

        // 文字の大きさ「大きい」。画面ごと 1.2 倍になっても、マウスの位置と描く場所が合っているか
        SetBigText(true);
        try
        {
            CopyPlaces(Path.Combine(_data, "描く画像.png"));
            OpenPictureEdit();
            Shot("marks-bigtext");
            string rows = ImageRows(PanelBox());
            Report("文字を大きくしていても、ボタンが重ならない", false, rows.Contains("（"));
            Report("文字を大きくしていると、広げたパネルも大きい（画面の 95% まで）", true, PanelBox().Width > 800 && PanelBox().Bottom <= Screen.PrimaryScreen.WorkingArea.Bottom);
            System.Windows.Rect area = ImageArea().Current.BoundingRectangle;
            // 1.2 倍なので、余白も画像も 1.2 倍で見えている
            double scale = Math.Min(1.2, Math.Min((area.Width - 14.4) / W, (area.Height - 14.4) / H));
            Point On(double x, double y) => new Point((int)(area.Left + area.Width / 2 + (x - W / 2.0) * scale), (int)(area.Top + area.Height / 2 + (y - H / 2.0) * scale));
            Drag(On(200, 150), On(500, 350)); Sleep(150); Drop(); Sleep(300);
            Down(CTRL); Tap(ENTER); Up(CTRL); Sleep(1500);
            Report("（文字を大きくしていても）引いた所に描ける", "1200x700 赤 赤 地", Pasted(b => LineAt(b, 350, 150) + " " + LineAt(b, 500, 250) + " " + ColorAt(b, 350, 250)));
        }
        finally { SetBigText(false); }
        CopyPlaces(Path.Combine(_data, "描く画像.png"));

        if (!SystemParametersInfo(0x009F, 2, IntPtr.Zero, 1)) { Console.WriteLine("      拡大率を変えられないので飛ばす"); return; }
        try
        {
            Sleep(2500);
            OpenPictureEdit();
            // この試験のプログラムには拡大前の座標が渡されるので、測る間だけ、実際の画面の点で受け取る
            IntPtr usual = SetThreadDpiAwarenessContext((IntPtr)(-4));
            try
            {
                AskWorkArea(0x0030, 0, out RECT area, 0);
                using (var b = new Bitmap(area.Right, area.Bottom))
                {
                    using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(Point.Empty, Point.Empty, b.Size);
                    SaveShot("marks-scaled", b);
                }
                Rectangle wide = PanelBox();
                System.Windows.Rect ok = Find("貼り付け", ControlType.Button).Current.BoundingRectangle, image = ImageArea().Current.BoundingRectangle;
                Console.WriteLine("      拡大した画面 " + (area.Right - area.Left) + "x" + (area.Bottom - area.Top) + "、パネル " + wide + "、画像の所 " + image);
                Report("入らない画面では、画面の中に収まり、下のボタンが切れず、画像も見える", "収まる 95%まで ボタン 画像",
                    (wide.Left >= area.Left && wide.Top >= area.Top && wide.Right <= area.Right && wide.Bottom <= area.Bottom ? "収まる" : "はみ出す")
                    + (wide.Height <= (area.Bottom - area.Top) * 95 / 100 + 1 ? " 95%まで" : " 大きい") + (ok.Bottom <= wide.Bottom && ok.Right <= wide.Right ? " ボタン" : " ボタンが切れる") + (image.Height > 100 ? " 画像" : " 画像が小さい"));
                string rows = ImageRows(wide);
                Report("（収めても）ボタンが重ならない", false, rows.Contains("（"));
            }
            finally { SetThreadDpiAwarenessContext(usual); }
            Tap(ESC); Sleep(500);
            LeaveAll();
        }
        finally { SystemParametersInfo(0x009F, 0, IntPtr.Zero, 1); Sleep(2500); }
    }
}
