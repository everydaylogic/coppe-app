using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;
using Coppe.Core;
using Coppe.Windows;
using Microsoft.Win32;

// 登録済みの並べ替え：行のどこでもつかめて、つかんだ行が浮き、ほかの行がよける。
internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool AskParameters(uint action, int param, out int value, uint flags);

    /// <summary>Windows の設定の「アニメーション効果」。</summary>
    private static void Animations(bool on) { SystemParametersInfo(0x1043, 0, (IntPtr)(on ? 1 : 0), 2); Sleep(400); }

    private const int LiftRows = 30;

    private static string RowName(int n) => "行" + n.ToString("00");

    /// <summary>登録した順の番号。先頭から count 件。</summary>
    private static string LiftOrder(int count) => string.Join(",", Stored().Where(c => c.IsSnippet).Take(count).Select(c => c.Title.Substring(1)));

    /// <summary>行の、アイコンとボタンの間（文字の所）。</summary>
    private static Point TextOf(string name)
    {
        System.Windows.Rect r = RowRect(name);
        return new Point((int)(r.Left + r.Width * 0.35), (int)(r.Top + r.Height / 2));
    }

    private static void OpenLift()
    {
        CloseAll();
        Focus();
        OpenTap();
        Down(SHIFT); Tap(TAB); Up(SHIFT); Sleep(500);
    }

    /// <summary>
    /// 見えている行が、すき間も重なりもなく並んでいて、どの行にも中身が描かれているか。
    /// 並べ替えで付けたずれや透明が、使い回された部品に残っていると、ここで分かる。
    /// </summary>
    private static string Neat()
    {
        var rows = VisibleRows();
        for (int i = 1; i < rows.Count; i++)
            if (Math.Abs(rows[i].Value.Top - rows[i - 1].Value.Bottom) > 1)
                return rows[i - 1].Key + " の下端 " + rows[i - 1].Value.Bottom + " と " + rows[i].Key + " の上端 " + rows[i].Value.Top;
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        using (var b = new Bitmap(screen.Width, screen.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
            foreach (KeyValuePair<string, Rectangle> row in rows.Skip(1).Take(rows.Count - 2))
            {
                int y0 = row.Value.Top + 8, y1 = row.Value.Bottom - 8, dark = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = row.Value.Left + 60; x < row.Value.Left + row.Value.Width / 2; x++)
                        if (b.GetPixel(x, y).GetBrightness() < 0.45) dark++;
                if (dark < 10) return row.Key + " の文字が見えない（濃い点 " + dark + "）";
            }
        }
        return "そろっている";
    }

    /// <summary>
    /// 一覧の左のアイコンの並びを、画面を1枚写して確かめる。行の高さごとに並んでいて、1行分の空きが1か所までなら空の文字。
    /// スクロールしている間は、行の位置を1つずつ問い合わせると、読んでいるうちに進んでしまうので、こちらを使う。
    /// </summary>
    private static string IconGaps(System.Windows.Rect list, double height)
    {
        int top = (int)list.Top, end = (int)(list.Bottom - height - 24), x = (int)list.Left + 24, open = 0;      // 下の端には、つかんだ行と影がある
        var starts = new List<int>();
        using (var b = new Bitmap(1, end - top))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(x, top, 0, 0, b.Size);
            for (int y = 3; y < b.Height; y++)      // 一番上で切れているアイコンは数えない
                if (b.GetPixel(0, y).ToArgb() != b.GetPixel(0, y - 1).ToArgb() && b.GetPixel(0, y - 1).GetBrightness() > 0.99) starts.Add(y);
        }
        for (int i = 1; i < starts.Count; i++)
        {
            double gap = starts[i] - starts[i - 1];
            if (Math.Abs(gap - height) <= 1) continue;
            if (Math.Abs(gap - height * 2) <= 1 && open++ == 0) continue;
            return "[" + string.Join(" ", starts) + "]";
        }
        return starts.Count < 2 ? "行が見えない [" + string.Join(" ", starts) + "]" : "";
    }

    /// <summary>動かしている間の行の並び。つかんだ行を除いて、上から。間が空いている所は _ にする。</summary>
    private static string Around(string lifted, double height)
    {
        string line = "";
        int bottom = int.MinValue;
        foreach (KeyValuePair<string, Rectangle> row in VisibleRows().Where(r => r.Key != lifted))
        {
            if (bottom != int.MinValue && Math.Abs(row.Value.Top - bottom) > 2) line += Math.Abs(row.Value.Top - bottom - height) <= 2 ? "_ " : "?" + (row.Value.Top - bottom) + "? ";
            line += row.Key.Substring(1) + " ";
            bottom = row.Value.Bottom;
        }
        return line.Trim();
    }

    private static void Lift()
    {
        AskParameters(0x1042, 0, out int animated, 0);
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors"))
            Console.WriteLine("      アニメーション " + animated + "、ポインターの大きさ " + (key?.GetValue("CursorBaseSize") ?? "なし") + "、矢印 [" + (key?.GetValue("Arrow") ?? "なし") + "]、配色 [" + (key?.GetValue("") ?? "なし") + "]");
        StartCoppe();
        CloseAll();
        _coppe.Kill(); _coppe.WaitForExit();
        using (var store = new ClipStore(_data, DataKey.LoadOrCreate(_data, out _)))
            for (int i = 1; i <= LiftRows; i++) store.SaveSnippet(new Clip { Kind = ClipKind.Text, Title = RowName(i), Text = "中身" + i.ToString("00") });
        StartCoppe();
        Animations(true);

        Try("行をつかんで動かす", LiftBasics);
        Try("選ぶ・貼り付けるとの区別", LiftOrClick);
        Try("やめる", LiftCancel);
        Try("端でのスクロールと、行の部品の使い回し", LiftScroll);
        Try("大きく表示したまま動かす", LiftLarge);
        Try("アニメーションを切っているとき", LiftStill);
        Try("ポインターを変えている人のカーソル", LiftPointer);
        Try("動かしている間の速さ", LiftSpeed);
        Try("暗い画面と、拡大した画面での見た目", LiftLook);
        CloseAll();
        string log = System.IO.Path.Combine(_data, "error.log");
        Report("（並べ替えの間に）エラーの記録がない", "", System.IO.File.Exists(log) ? System.IO.File.ReadAllText(log) : "");
    }

    private static void LiftBasics()
    {
        OpenLift();
        Report("（はじめは）行がそろっている", "そろっている", Neat());
        Report("行に乗せただけなら、ふつうの矢印", "矢印", Hover(TextOf("行01")));
        System.Windows.Rect one = RowRect("行01"), two = RowRect("行02"), four = RowRect("行04"), five = RowRect("行05");
        Point from = TextOf("行01");
        SetCursorPos(from.X, from.Y); Sleep(60);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(80);
        Report("押しただけでは、まだ矢印", "矢印", CursorName());
        for (int i = 1; i <= 10; i++) { SetCursorPos(from.X, from.Y + (int)((four.Top - one.Top + 6) * i / 10)); Sleep(15); }
        Shot("lift-moving");        // よけている途中
        Sleep(500);
        Shot("lift-held");
        Report("動かしている間は、握った手", true, CursorName().StartsWith("ほか"));
        Report("行01 を行04 の所まで持っていくと、02〜04 が1つ分上へよけて、その下が空く", "02 03 04 _ 05", string.Join(" ", Around("行01", one.Height).Split(' ').Take(5)));
        Report("（よけた行は）元の行の位置にぴったり入る", "0 0", Math.Round(RowRect("行02").Top - one.Top) + " " + Math.Round(RowRect("行05").Top - five.Top));
        Drop(); Sleep(60);
        Shot("lift-landing");
        Sleep(500);
        Report("離した所に入る", "02,03,04,01,05", LiftOrder(5));
        Report("離した後は、行がそろっている", "そろっている", Neat());
        Report("動かした行を選んだまま", "行01", SelectedRow());
        Report("離すと、矢印に戻る", "矢印", CursorName());
        Report("（動かした後も）パネルは開いたまま", true, PanelVisible());
        Shot("lift-done");

        // 上へ。少し戻して、入れ替わりが戻ることも見る
        Point at = TextOf("行01");
        Drag(at, new Point(at.X, (int)(two.Top + two.Height / 2) - 4)); Sleep(400);
        Report("上へ持っていくと、間の行が下へよける", "02 _ 03 04 05", string.Join(" ", Around("行01", one.Height).Split(' ').Take(5)));
        SetCursorPos(at.X, at.Y); Sleep(400);
        Report("元の所へ戻すと、ほかの行も戻る", "02 03 04 _ 05", string.Join(" ", Around("行01", one.Height).Split(' ').Take(5)));
        SetCursorPos(at.X, (int)one.Top + 4); Sleep(400);
        Drop(); Sleep(500);
        Report("一番上へ動かせる", "01,02,03,04,05", LiftOrder(5));
        Report("（上へ動かした後）行がそろっている", "そろっている", Neat());

        // 速く振って、滑っている途中に次をつかむ
        for (int i = 0; i < 6; i++)
        {
            Point p = TextOf(VisibleRows()[1].Key);
            SetCursorPos(p.X, p.Y); Sleep(20); mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(20);
            SetCursorPos(p.X, p.Y + (int)one.Height); Sleep(20); SetCursorPos(p.X, p.Y + (int)one.Height * 2); Sleep(20); Drop(); Sleep(30);
        }
        Sleep(500);
        Report("続けて素早く動かしても、行がそろっている", "そろっている", Neat());
        Report("（素早く動かしても）なくならない", LiftRows, Stored().Count(c => c.IsSnippet));
        // 元の並びに戻しておく
        ResetLift();
    }

    private static string Hover(Point at) { SetCursorPos(at.X - 30, at.Y); Sleep(80); SetCursorPos(at.X, at.Y); Sleep(300); return CursorName(); }

    private static void ResetLift()
    {
        CloseAll();
        _coppe.Kill(); _coppe.WaitForExit();
        using (var store = new ClipStore(_data, DataKey.LoadOrCreate(_data, out _)))
        {
            foreach (Clip old in store.Snippets.ToList()) store.Delete(old);
            for (int i = 1; i <= LiftRows; i++) store.SaveSnippet(new Clip { Kind = ClipKind.Text, Title = RowName(i), Text = "中身" + i.ToString("00") + (i == 3 ? "\r\n2行目\r\n3行目\r\n4行目" : "") });
        }
        StartCoppe();
        OpenLift();
    }

    private static void LiftOrClick()
    {
        OpenLift();
        Point at = TextOf("行03");
        SetCursorPos(at.X, at.Y); Sleep(60); mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(60);
        SetCursorPos(at.X + 3, at.Y + 5); Sleep(150);
        Report("5px ぶれただけでは、つかんだことにしない", "矢印", CursorName());
        Drop(); Sleep(400);
        Report("（5px ぶれて離すと）選ぶだけ", "行03 01,02,03,04,05", SelectedRow() + " " + LiftOrder(5));
        Sleep(600);
        Check("行のダブルクリックは、今までどおり貼り付ける", "中身02", () => { OpenLift(); Point p = TextOf("行02"); Click(p.X, p.Y); Click(p.X, p.Y); });

        // ダブルクリックの2回目を押したまま動かしたら、貼らずに並べ替える
        Check("2回目を押したまま動かすと、貼り付けない", "", () =>
        {
            OpenLift();
            Point p = TextOf("行02");
            double h = RowRect("行02").Height;
            Click(p.X, p.Y);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero); Sleep(40);
            for (int i = 1; i <= 6; i++) { SetCursorPos(p.X, p.Y + (int)(h * i / 6)); Sleep(20); }
            Sleep(200); Drop(); Sleep(500);
        });
        Report("（2回目で動かした分は）並びが変わる", "01,03,02,04,05", LiftOrder(5));
        CloseAll();

        // 行の中のボタンは、押したまま動かしてもつかまない
        OpenLift();
        Point row = TextOf("行04");
        Click(row.X, row.Y); Sleep(700);
        System.Windows.Rect button = Find("その他", ControlType.Button).Current.BoundingRectangle;
        Drag(new Point((int)(button.Left + button.Width / 2), (int)(button.Top + button.Height / 2)), new Point(row.X, (int)RowRect("行01").Top + 5)); Sleep(300);
        Report("ボタンからは、つかまない", "矢印", CursorName());
        Drop(); Sleep(400);
        Report("（ボタンから動かしても）並びは変わらない", "01,03,02,04,05", LiftOrder(5));
        ResetLift();
    }

    private static void LiftCancel()
    {
        OpenLift();
        Point at = TextOf("行02");
        double h = RowRect("行02").Height;
        Drag(at, new Point(at.X, at.Y + (int)(h * 2))); Sleep(300);
        int count = Stored().Count;
        Tap(0x2E); Tap(TAB); Tap('E'); Tap(DOWN); Sleep(300);        // Delete、Tab、文字、↓
        Report("動かしている間は、ほかのキーは効かない", "握った手 " + count, (CursorName().StartsWith("ほか") ? "握った手" : CursorName()) + " " + Stored().Count);
        Tap(ESC); Sleep(400);
        Report("Esc で、行が元の場所に戻る", "そろっている 01 02 03 04", Neat() + " " + string.Join(" ", ShownNames().Take(4).Select(n => n.Substring(1))));
        Report("（Esc の後）矢印に戻り、パネルは開いたまま", "矢印 True", CursorName() + " " + PanelVisible());
        Drop(); Sleep(300);
        Report("（Esc の後に離しても）並びは変わらない", "01,02,03,04,05", LiftOrder(5));

        GetWindowRect(FindWindow(null, "coppe パネル"), out RECT panel);
        Drag(at, new Point(at.X, at.Y + (int)(h * 2))); Sleep(300);
        SetCursorPos(panel.Right + 80, at.Y + (int)(h * 2)); Sleep(400);
        Report("一覧の外へ出すと、ほかの行は元の場所へ戻る", "01 _ 03 04", string.Join(" ", Around("行02", h).Split(' ').Take(4)));
        Shot("lift-outside");
        Drop(); Sleep(500);
        Report("外で離すと、動かさない", "01,02,03,04,05 そろっている True", LiftOrder(5) + " " + Neat() + " " + PanelVisible());

        // 動かしている間に、ほかでコピーされて一覧が作り直されても、残らない
        Drag(at, new Point(at.X, at.Y + (int)(h * 2))); Sleep(300);
        Ui(() => Clipboard.SetText("動かしている間のコピー")); Sleep(900);
        Drop(); Sleep(400);
        Report("動かしている間に新しいコピーが入っても、行がそろっている", "そろっている 矢印", Neat() + " " + CursorName());

        // つかんだまま Alt+V で閉じる
        OpenLift();
        at = TextOf("行02");
        Drag(at, new Point(at.X, at.Y + (int)(h * 2))); Sleep(200);
        Down(ALT); Tap('V'); Up(ALT); Sleep(700);
        Drop(); Sleep(300);
        Report("（つかんだまま Alt+V で）閉じる", false, PanelVisible());
        OpenLift();
        Report("つかんだまま閉じても、次に開くと行がそろっている", "そろっている 01,02,03,04,05", Neat() + " " + LiftOrder(5));
        CloseAll();
    }

    private static void LiftScroll()
    {
        OpenLift();
        double h = RowRect("行01").Height;
        var list = AutomationElement.FromHandle(FindWindow(null, "coppe パネル")).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List)).Current.BoundingRectangle;
        Point at = TextOf("行01");
        Drag(at, new Point(at.X, (int)list.Bottom - 6));
        // スクロールしている最中：空いている所は1か所だけで、行の順番も崩れない
        string broken = "";
        for (int i = 0; i < 12; i++)
        {
            Sleep(250);
            string now = IconGaps(list, h);
            if (now != "") broken += now + " / ";
        }
        Report("スクロールしている間も、行がずれたり重なったりしない", "", broken);
        Sleep(6000);
        Shot("lift-scrolled");
        Drop(); Sleep(600);
        Report("下の端で待つと、一番下まで運べる", "01", Stored().Where(c => c.IsSnippet).Last().Title.Substring(1));
        Report("（端でのスクロールの後）行がそろっている", "そろっている", Neat());

        // ホイールで上まで戻して、使い回された部品に何も残っていないかを見る
        broken = "";
        for (int i = 0; i < 30; i++) { mouse_event(0x0800, 0, 0, 120, UIntPtr.Zero); Sleep(80); if (i % 5 == 4) { string n = Neat(); if (n != "そろっている") broken += n + " / "; } }
        Report("その後ホイールで送っても、行がそろっている", "", broken);

        // つかんだまま、ホイールで送る
        string held = VisibleRows()[2].Key;
        at = TextOf(held);
        Drag(at, new Point(at.X, at.Y + (int)h)); Sleep(300);
        for (int i = 0; i < 12; i++) { mouse_event(0x0800, 0, 0, unchecked((uint)-120), UIntPtr.Zero); Sleep(60); }
        Sleep(400);
        string wheel = Around(held, h);
        Report("つかんだままホイールで送っても、ずれない", false, wheel.Contains("?") || wheel.Split(' ').Count(x => x == "_") > 1);
        Shot("lift-wheel");
        Console.WriteLine("      ホイールで送った後の並び: " + wheel);
        // 空いている所の、すぐ上の行の後ろに入るはず
        string[] seen = wheel.Split(' ');
        int gap = Array.IndexOf(seen, "_");
        Drop(); Sleep(600);
        List<string> order = Stored().Where(c => c.IsSnippet).Select(c => c.Title.Substring(1)).ToList();
        Report("（ホイールの後）空いていた所に入る", gap > 0 ? seen[gap - 1] : "空きがない", order[order.IndexOf(held.Substring(1)) - 1]);
        Report("（ホイールの後）行がそろっている", "そろっている", Neat());
        ResetLift();
    }

    private static void LiftLarge()
    {
        OpenLift();
        Tap(0x20); Sleep(700);
        // 03 は4行あって背が高い。これをつかんで一番上へ
        System.Windows.Rect one = RowRect("行01"), three = RowRect("行03");
        Console.WriteLine("      大きく表示のときの高さ 01=" + one.Height + " 03=" + three.Height);
        Point at = TextOf("行03");
        Drag(at, new Point(at.X, (int)one.Top + 5)); Sleep(500);
        Shot("lift-large");
        Drop(); Sleep(600);
        Report("大きく表示したままでも、動かせる", "03,01,02,04,05 そろっている", LiftOrder(5) + " " + Neat());
        // 低い行で、高い行を越える
        at = TextOf("行01");
        Drag(at, new Point(at.X, (int)RowRect("行03").Top + 5)); Sleep(400);
        Drop(); Sleep(600);
        Report("高さの違う行も越えられる", "01,03,02,04,05 そろっている", LiftOrder(5) + " " + Neat());
        Tap(0x20); Sleep(600);
        Report("（大きく表示をやめても）行がそろっている", "そろっている", Neat());
        ResetLift();
    }

    private static void LiftStill()
    {
        Animations(false);
        try
        {
            OpenLift();
            double h = RowRect("行01").Height;
            Point at = TextOf("行01");
            Drag(at, new Point(at.X, at.Y + (int)(h * 2))); Sleep(30);
            Report("アニメーションを切っていると、すぐによける", "02 03 _ 04", string.Join(" ", Around("行01", h).Split(' ').Take(4)));
            Drop(); Sleep(400);
            Report("（切っていても）動かせる", "02,03,01,04,05 そろっている", LiftOrder(5) + " " + Neat());
        }
        finally { Animations(true); }
        ResetLift();
    }

    private static void LiftPointer()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors"))
        {
            object size = key.GetValue("CursorBaseSize"), arrow = key.GetValue("Arrow", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string Held()
            {
                OpenLift();
                Point at = TextOf("行02");
                Drag(at, new Point(at.X, at.Y + 40)); Sleep(250);
                string name = CursorName();
                Tap(ESC); Sleep(200); Drop(); Sleep(200);
                return name.StartsWith("ほか") ? "握った手" : name;
            }
            try
            {
                Report("（標準のポインターなら）握った手", "握った手", Held());
                key.SetValue("CursorBaseSize", 64, RegistryValueKind.DWord);
                Report("ポインターを大きくしている人には、ふつうの矢印", "矢印", Held());
                key.SetValue("CursorBaseSize", 32, RegistryValueKind.DWord);
                key.SetValue("Arrow", @"C:\Users\x\AppData\Local\Microsoft\Windows\Cursors\arrow_eoa.cur");
                Report("ポインターの色を変えている人には、ふつうの矢印", "矢印", Held());
            }
            finally
            {
                if (size == null) key.DeleteValue("CursorBaseSize", false); else key.SetValue("CursorBaseSize", size, RegistryValueKind.DWord);
                if (arrow == null) key.DeleteValue("Arrow", false); else key.SetValue("Arrow", arrow, RegistryValueKind.ExpandString);
            }
        }
    }

    private static void LiftSpeed()
    {
        OpenLift();
        TimeSpan Cpu() { _coppe.Refresh(); return _coppe.TotalProcessorTime; }
        double h = RowRect("行01").Height;
        Point at = TextOf("行01");
        SetCursorPos(at.X, at.Y); Sleep(500);
        TimeSpan still = Cpu(); Sleep(2000);
        Console.WriteLine("      並べ替え: 開いているだけの2秒に使った CPU " + (long)(Cpu() - still).TotalMilliseconds + "ms");
        Drag(at, new Point(at.X, at.Y + 20)); Sleep(300);
        const int steps = 240;
        long worst = 0;
        TimeSpan start = Cpu();
        var time = Stopwatch.StartNew();
        for (int i = 0; i < steps; i++)
        {
            // 6行分を、行ったり来たり
            double wave = (1 - Math.Cos(i * Math.PI * 2 / 80)) / 2;
            SetCursorPos(at.X, at.Y + (int)(h * 6 * wave));
            if (i % 8 == 0) worst = Math.Max(worst, Responds());
            Sleep(16);
        }
        double cpu = (Cpu() - start).TotalMilliseconds;
        Console.WriteLine("      並べ替え: " + time.ElapsedMilliseconds + "ms の間に " + steps + "回動かして、coppe が使った CPU " + (long)cpu + "ms（1回 " + (cpu / steps).ToString("0.0") + "ms）、応答 最悪 " + worst + "ms");
        // つかんだまま止めている間は、何もしない（よける動きが終わるのを待ってから測る）
        SetCursorPos(at.X, at.Y + (int)(h * 2));
        Sleep(500);
        start = Cpu(); Sleep(2000);
        Console.WriteLine("      並べ替え: つかんだまま止めている2秒に使った CPU " + (long)(Cpu() - start).TotalMilliseconds + "ms");
        Tap(ESC); Sleep(200); Drop(); Sleep(300);
        Report("動かしている間も、応答が遅れない", true, worst < 300);
        Report("（速さを測った後）行がそろっている", "そろっている", Neat());
    }

    private static void LiftLook()
    {
        void Held(string shot)
        {
            OpenLift();
            double h = RowRect("行02").Height;
            Point at = TextOf("行02");
            Drag(at, new Point(at.X, at.Y + (int)(h * 1.7))); Sleep(400);
            Shot(shot);
            Report("（" + shot + "）ほかの行がよける", "01 03 04 _", string.Join(" ", Around("行02", h).Split(' ').Take(4)));
            Tap(ESC); Sleep(300); Drop(); Sleep(300);
            CloseAll();
        }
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
        try { Light(0); Held("lift-dark"); }
        finally { Light(before); }

        if (!SystemParametersInfo(0x009F, 2, IntPtr.Zero, 1)) { Console.WriteLine("      拡大率を変えられないので飛ばす"); return; }
        try { Sleep(2500); Held("lift-150"); }
        finally { SystemParametersInfo(0x009F, 0, IntPtr.Zero, 1); Sleep(2500); }
    }
}
