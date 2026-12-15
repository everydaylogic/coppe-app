using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Koppe.Core;

// 部品を増やさないため、テスト用ライブラリを使わず public static のメソッドを順に実行する。
internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        int failed = 0;
        foreach (MethodInfo test in typeof(Tests).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            string dir = Path.Combine(Path.GetTempPath(), "koppe-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                test.Invoke(null, new object[] { dir });
                Console.WriteLine("ok    " + test.Name);
            }
            catch (TargetInvocationException e)
            {
                failed++;
                Console.WriteLine("FAIL  " + test.Name + "\n" + e.InnerException);
            }
            finally { Directory.Delete(dir, true); }
        }
        Console.WriteLine(failed == 0 ? "すべて成功" : failed + " 件失敗");
        return failed == 0 ? 0 : 1;
    }
}

internal static class Tests
{
    private static readonly byte[] Key = RecordCrypto.NewKey();
    private static readonly DateTime T0 = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static void Equal<T>(T expected, T actual)
    {
        if (!Equals(expected, actual)) throw new Exception("期待: " + expected + " / 実際: " + actual);
    }

    private static void True(bool value, string what)
    {
        if (!value) throw new Exception("成り立たない: " + what);
    }

    private static string Texts(ClipStore s, ClipFilter f = ClipFilter.All, string q = "", string folder = null)
    {
        return string.Join(",", s.Find(f, q, folder).Select(c => c.Text));
    }

    public static void 再起動しても履歴が新しい順で残る(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "a", T0);
            s.AddText(ClipKind.Text, "b", T0.AddMinutes(1));
            s.AddText(ClipKind.Text, "c", T0.AddMinutes(2));
        }
        using (var s = new ClipStore(dir, Key)) Equal("c,b,a", Texts(s));
    }

    public static void 同じ内容は1件にまとまり先頭へ来る(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            Clip a = s.AddText(ClipKind.Text, "a", T0);
            s.AddText(ClipKind.Text, "b", T0.AddMinutes(1));
            True(ReferenceEquals(a, s.AddText(ClipKind.Text, "a", T0.AddMinutes(2))), "同じ1件");
            Equal("a,b", Texts(s));
        }
        using (var s = new ClipStore(dir, Key)) Equal("a,b", Texts(s));
    }

    public static void ピン留めは先頭に出て期限が来ても消えない(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.SetPinned(s.AddText(ClipKind.Text, "old-pin", T0), true);
            s.AddText(ClipKind.Text, "old", T0.AddMinutes(1));
            s.AddText(ClipKind.Text, "new", T0.AddDays(20));
            s.SaveSnippet(new Clip { Text = "定型", CopiedUtc = T0 });
            Equal("old-pin,new,old", Texts(s));
            Equal(1, s.Purge(30, T0.AddDays(31)));
        }
        using (var s = new ClipStore(dir, Key))
        {
            Equal("old-pin,new", Texts(s));
            Equal(1, s.Snippets.Count);
        }
    }

    public static void 保存日数0なら消さない(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "a", T0);
            Equal(0, s.Purge(0, T0.AddYears(5)));
        }
    }

    public static void 全消去はピンと定型文を残しファイルも縮む(string dir)
    {
        string path = Path.Combine(dir, "history.dat");
        using (var s = new ClipStore(dir, Key))
        {
            s.SetPinned(s.AddText(ClipKind.Text, "pin", T0), true);
            for (int i = 0; i < 50; i++) s.AddText(ClipKind.Text, "x" + i, T0.AddMinutes(i));
            long before = new FileInfo(path).Length;
            Equal(50, s.ClearHistory());
            True(new FileInfo(path).Length < before / 10, "ファイルが縮む");
            s.AddText(ClipKind.Text, "after", T0.AddDays(1));
        }
        using (var s = new ClipStore(dir, Key)) Equal("pin,after", Texts(s));
    }

    public static void 削除は再起動後も効く(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            Clip a = s.AddText(ClipKind.Text, "a", T0);
            s.AddText(ClipKind.Text, "b", T0);
            s.Delete(a);
            Equal("b", Texts(s));
        }
        using (var s = new ClipStore(dir, Key)) Equal("b", Texts(s));
    }

    public static void 書き直しが何度起きても内容が変わらない(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            for (int i = 0; i < 1000; i++) s.AddText(ClipKind.Text, "n" + i % 7, T0.AddSeconds(i));
            Equal(7, s.Clips.Count);
        }
        True(new FileInfo(Path.Combine(dir, "history.dat")).Length < 60000, "追記が溜まり続けない");
        using (var s = new ClipStore(dir, Key)) Equal("n5,n4,n3,n2,n1,n0,n6", Texts(s));
    }

    public static void 文字は平文でディスクに残らない(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "himitsu-no-moji", T0);
            s.AddImage("h", 1, 1, s.EncryptImage(Encoding.UTF8.GetBytes("himitsu-no-moji")), s.EncryptImage(new byte[] { 1 }), T0);
        }
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            True(!Encoding.ASCII.GetString(File.ReadAllBytes(f)).Contains("himitsu"), f);
    }

    public static void 末尾が欠けても残りは読めて元ファイルを退避する(string dir)
    {
        string path = Path.Combine(dir, "history.dat");
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "a", T0);
            s.AddText(ClipKind.Text, "b", T0.AddMinutes(1));
        }
        using (var fs = new FileStream(path, FileMode.Open)) fs.SetLength(fs.Length - 5);
        using (var s = new ClipStore(dir, Key))
        {
            Equal("a", Texts(s));
            True(File.Exists(s.BrokenFileBackup), "退避ファイル");
            s.AddText(ClipKind.Text, "c", T0.AddMinutes(2));
        }
        using (var s = new ClipStore(dir, Key))
        {
            Equal("c,a", Texts(s));
            Equal(null, s.BrokenFileBackup);
        }
    }

    public static void 途中の1件が壊れても他は読める(string dir)
    {
        string path = Path.Combine(dir, "history.dat");
        long firstLength;
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "a", T0);
            firstLength = new FileInfo(path).Length;
            s.AddText(ClipKind.Text, "b", T0.AddMinutes(1));
            s.AddText(ClipKind.Text, "c", T0.AddMinutes(2));
        }
        byte[] data = File.ReadAllBytes(path);
        data[firstLength + 40] ^= 0xFF;
        File.WriteAllBytes(path, data);
        using (var s = new ClipStore(dir, Key)) Equal("c,a", Texts(s));
    }

    public static void 検索は表記ゆれを吸収する(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "サーバーの設定", T0);
            s.AddText(ClipKind.Text, "ＡＢＣ Windows", T0.AddMinutes(1));
            Equal("サーバーの設定", Texts(s, q: "さーばー"));
            Equal("サーバーの設定", Texts(s, q: "設定　サーバー"));
            Equal("ＡＢＣ Windows", Texts(s, q: "abc WINDOWS"));
            Equal("", Texts(s, q: "abc 設定"));
            Equal("サーバーの設定", Texts(s, q: "ｻｰ"));
        }
    }

    public static void 種類で絞り込める(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "t", T0);
            s.AddText(ClipKind.Url, "https://example.com", T0.AddMinutes(1));
            s.AddText(ClipKind.Files, @"C:\a.txt", T0.AddMinutes(2));
            s.AddImage("h", 2, 3, s.EncryptImage(new byte[] { 1 }), s.EncryptImage(new byte[] { 2 }), T0.AddMinutes(3));
            s.SaveSnippet(new Clip { Text = "定型文", Folder = "メール" });
            Equal(4, s.Find(ClipFilter.All, "").Count);
            Equal("https://example.com", Texts(s, ClipFilter.Url));
            Equal(@"C:\a.txt", Texts(s, ClipFilter.Files));
            Equal(ClipKind.Image, s.Find(ClipFilter.Image, "").Single().Kind);
            Equal("定型文", Texts(s, ClipFilter.Snippets));
            Equal("定型文", Texts(s, q: "メール"));
            Equal("", Texts(s, ClipFilter.Snippets, "", "別"));
        }
    }

    public static void 画像は元に戻せて消すとファイルも消える(string dir)
    {
        string images = Path.Combine(dir, "images");
        byte[] png = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        using (var s = new ClipStore(dir, Key))
        {
            Clip c = s.AddImage("h", 10, 20, s.EncryptImage(png), s.EncryptImage(new byte[] { 9 }), T0);
            True(s.ReadImage(c).SequenceEqual(png), "画像が一致");
            Clip snippet = s.ToSnippet(c);
            s.SaveSnippet(snippet);
            s.Delete(c);
            Equal(2, Directory.GetFiles(images).Length);
            True(s.ReadImage(snippet).SequenceEqual(png), "定型文の画像が一致");
        }
        File.WriteAllText(Path.Combine(images, "orphan.img"), "x");
        using (var s = new ClipStore(dir, Key)) Equal(2, Directory.GetFiles(images).Length);
    }

    public static void 画像は上限を超えると古い順に消える(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            byte[] e = s.EncryptImage(new byte[] { 1 });
            Clip first = s.AddImage("first", 1, 1, e, e, T0);
            s.SetPinned(first, true);
            for (int i = 0; i < ClipStore.MaxImages + 3; i++) s.AddImage("h" + i, 1, 1, e, e, T0.AddSeconds(i + 1));
            Equal(ClipStore.MaxImages + 1, s.Clips.Count);
            True(s.Clips.Contains(first), "ピン留めは残る");
            True(s.Clips.All(c => c.Hash != "h0" && c.Hash != "h2"), "古いものが消える");
        }
    }

    public static void 定型文を上書きできる(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            var c = new Clip { Text = "前", Folder = "B" };
            s.SaveSnippet(c);
            s.SaveSnippet(new Clip { Text = "他", Folder = "A" });
            c.Text = "後";
            s.SaveSnippet(c);
        }
        using (var s = new ClipStore(dir, Key))
        {
            Equal("後,他", Texts(s, ClipFilter.Snippets));
            Equal("A,B", string.Join(",", s.Folders));
        }
    }

    public static void 一覧用の短縮(string dir)
    {
        Equal("a b|c", string.Join("|", ClipText.PreviewLines("\r\n  a \t b  \r\n\r\nc\r\nd", 2)));
        Equal(120, ClipText.PreviewLines(new string('x', 500000) + "\nnext", 1)[0].Length);
        Equal("next", ClipText.PreviewLines(new string('x', 500) + "\nnext", 2)[1]);
        Equal(0, ClipText.PreviewLines(" \n ", 2).Count);
    }

    public static void 処理に時間のかかる画像もコピーした順に並ぶ(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "前", T0);
            s.AddText(ClipKind.Text, "後", T0.AddSeconds(2));
            byte[] e = s.EncryptImage(new byte[] { 1 });
            s.AddImage("h", 1, 1, e, e, T0.AddSeconds(1));
            Equal("後,,前", Texts(s));
        }
        using (var s = new ClipStore(dir, Key)) Equal("後,,前", Texts(s));
    }

    public static void 全消去で壊れたときの控えも消える(string dir)
    {
        string path = Path.Combine(dir, "history.dat");
        using (var s = new ClipStore(dir, Key)) s.AddText(ClipKind.Text, "a", T0);
        using (var fs = new FileStream(path, FileMode.Append)) fs.WriteByte(1);
        using (var s = new ClipStore(dir, Key))
        {
            True(File.Exists(s.BrokenFileBackup), "控え");
            s.ClearHistory();
            Equal(0, Directory.GetFiles(dir, "*.broken-*").Length);
        }
    }

    public static void 定型文の登録をやめたら画像の控えも消える(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            byte[] e = s.EncryptImage(new byte[] { 1 });
            Clip c = s.AddImage("h", 1, 1, e, e, T0);
            s.DiscardSnippet(s.ToSnippet(c));
            s.DiscardSnippet(c);    // 履歴にあるものは消さない
            Equal(2, Directory.GetFiles(Path.Combine(dir, "images")).Length);
        }
    }

    public static void 見つかった所の抜き出し(string dir)
    {
        string T(string s) => ClipText.Terms(s)[0];
        Equal("三行目にサーバーがある", ClipText.Excerpt("一\r\n二\r\n三行目にサーバーがある\r\n四", T("さーばー")));
        string far = ClipText.Excerpt(new string('あ', 300) + "目印" + new string('い', 300), T("目印"));
        True(far.StartsWith("…") && far.IndexOf("目印") < 20, far);
        Equal("", ClipText.Excerpt("なし", T("目印")));
        Equal("0-2,3-6", string.Join(",", ClipText.Matches("ABxabcd", new[] { "ab", "bc", "abc" }).Select(m => m.Key + "-" + m.Value)));
        Equal(0, ClipText.Matches("abc", new string[0]).Count);
    }

    public static void でたらめな操作を続けても手本と同じになる(string dir)
    {
        for (int seed = 0; seed < 30; seed++)
        {
            string d = Path.Combine(dir, "s" + seed);
            var rng = new Random(seed);
            var model = new List<KeyValuePair<string, bool>>();     // 新しい順の、内容とピン留め
            var s = new ClipStore(d, Key);
            DateTime now = T0;
            for (int i = 0; i < 400; i++)
            {
                now = now.AddMinutes(1);
                int at = model.Count == 0 ? -1 : rng.Next(model.Count);
                switch (rng.Next(12))
                {
                    case 0: if (at >= 0) { s.Delete(s.Clips[at]); model.RemoveAt(at); } break;
                    case 1:
                        if (at < 0) break;
                        s.SetPinned(s.Clips[at], !model[at].Value);
                        model[at] = new KeyValuePair<string, bool>(model[at].Key, !model[at].Value);
                        break;
                    case 2: s.Dispose(); s = new ClipStore(d, Key); break;
                    case 3: if (rng.Next(15) == 0) { s.ClearHistory(); model.RemoveAll(m => !m.Value); } break;
                    default:
                        string t = "t" + rng.Next(40);
                        int old = model.FindIndex(m => m.Key == t);
                        bool pin = old >= 0 && model[old].Value;
                        if (old >= 0) model.RemoveAt(old);
                        model.Insert(0, new KeyValuePair<string, bool>(t, pin));
                        s.AddText(ClipKind.Text, t, now);
                        break;
                }
                string want = string.Join(",", model.Select(m => m.Key + m.Value)), got = string.Join(",", s.Clips.Select(c => c.Text + c.Pinned));
                if (want != got) throw new Exception("種 " + seed + " 手順 " + i + "\n" + want + "\n" + got);
            }
            s.Dispose();
            Equal(0, Directory.GetFiles(d, "*.broken-*").Length);
        }
    }

    public static void どこが壊れていても起動でき壊れた所より前は残る(string dir)
    {
        string path = Path.Combine(dir, "a", "history.dat");
        var ends = new List<long>();
        using (var s = new ClipStore(Path.Combine(dir, "a"), Key))
            for (int i = 0; i < 20; i++) { s.AddText(ClipKind.Text, "c" + i, T0.AddMinutes(i)); ends.Add(new FileInfo(path).Length); }
        byte[] good = File.ReadAllBytes(path);
        var rng = new Random(1);
        for (int n = 0; n < 300; n++)
        {
            string d = Path.Combine(dir, "b" + n);
            Directory.CreateDirectory(d);
            byte[] bad = (byte[])good.Clone();
            int at = rng.Next(bad.Length);
            if (n % 3 == 0) Array.Resize(ref bad, at);
            else for (int i = at; i < Math.Min(bad.Length, at + rng.Next(1, 40)); i++) bad[i] = (byte)rng.Next(256);
            File.WriteAllBytes(Path.Combine(d, "history.dat"), bad);
            using (var s = new ClipStore(d, Key))
            {
                var texts = new HashSet<string>(s.Clips.Select(c => c.Text));
                for (int i = 0; i < 20; i++) if (ends[i] <= at) True(texts.Contains("c" + i), "壊れた所より前が残る " + n);
                s.AddText(ClipKind.Text, "後", T0.AddDays(1));
            }
            using (var s = new ClipStore(d, Key)) Equal("後", s.Clips[0].Text);
            Directory.Delete(d, true);
        }
    }

    /// <summary>KOPPE_SMALL_DISK に、数百KBしかない置き場所を渡したときだけ試す。</summary>
    public static void ディスクがいっぱいになっても保存済みの履歴は無事(string dir)
    {
        string disk = Environment.GetEnvironmentVariable("KOPPE_SMALL_DISK");
        if (disk == null) return;
        string d = Path.Combine(disk, "full");
        int saved = 0, failed = 0;
        using (var s = new ClipStore(d, Key))
        {
            for (int i = 0; i < 400; i++)
            {
                try { s.AddText(ClipKind.Text, i + new string('x', 3000), T0.AddMinutes(i)); if (failed == 0) saved++; }
                catch (IOException) { failed++; }
            }
            True(failed > 0, "いっぱいになった");
        }
        using (var s = new ClipStore(d, Key))
        {
            Equal(null, s.BrokenFileBackup);
            True(s.Clips.Count >= saved, "保存できた分が残る " + s.Clips.Count + "/" + saved);
        }
        Console.WriteLine("      保存 " + saved + " 失敗 " + failed);
    }

    public static void 一覧用の短縮は絵文字を半分に切らない(string dir)
    {
        string line = ClipText.PreviewLines(new string('x', 119) + "🍞🍞", 1)[0];
        True(!char.IsHighSurrogate(line[line.Length - 1]), "末尾が半分");
    }

    public static void URLの判定(string dir)
    {
        True(ClipText.IsUrl(" https://example.com/a?b=c "), "URL");
        True(!ClipText.IsUrl("https://example.com を見て"), "文章");
        True(!ClipText.IsUrl("file:///C:/a.exe"), "file");
        True(!ClipText.IsUrl("javascript:alert(1)"), "javascript");
    }

    public static void 設定の保存と読み込み(string dir)
    {
        string path = Path.Combine(dir, "settings.ini");
        Settings s = Settings.Load(path);
        Equal("Alt+V", s.HotkeyText);
        Equal(30, s.RetentionDays);
        True(s.IsExcluded("1Password-BrowserSupport"), "前方一致");
        True(s.IsExcluded("keepass"), "大文字小文字");
        True(!s.IsExcluded("notepad"), "対象外");
        s.Modifiers = Settings.ModCtrl | Settings.ModShift;
        s.Key = 'B';
        s.RetentionDays = 7;
        Equal(PanelPosition.Auto, s.Position);
        s.Position = PanelPosition.Center;
        s.ExcludedApps = Settings.ParseApps(new[] { " foo.exe ", "", "FOO", "メモ帳" });
        s.Save(path);
        s.Save(path);
        s = Settings.Load(path);
        Equal("Ctrl+Shift+B", s.HotkeyText);
        Equal(7, s.RetentionDays);
        Equal(PanelPosition.Center, s.Position);
        Equal("foo,メモ帳", string.Join(",", s.ExcludedApps));
        File.WriteAllText(path, "Modifiers=0\nKey=あ\nRetentionDays=-3\nPosition=9\nゴミ");
        s = Settings.Load(path);
        Equal(PanelPosition.Auto, s.Position);
        Equal("Alt+V", s.HotkeyText);
        Equal(30, s.RetentionDays);
    }

    private static string At(Box b) => b.Left + "," + b.Top + " " + b.Width + "x" + b.Height;

    public static void パネルを出す場所(string dir)
    {
        var screen = new Box(0, 0, 1920, 1040);
        Equal("300,126 440x470", At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1)));      // すぐ下
        Equal("300,424 440x470", At(Placement.Place(new Box(300, 900, 301, 920), Anchor.Caret, screen, 1)));      // 下に入らなければ上
        Equal("1480,126 440x470", At(Placement.Place(new Box(1900, 100, 1901, 120), Anchor.Caret, screen, 1)));   // 右端で止まる
        Equal("740,285 440x470", At(Placement.Place(screen, Anchor.Center, screen, 1)));
        Equal("500,306 440x470", At(Placement.Place(new Box(500, 300, 500, 300), Anchor.Mouse, screen, 1)));
        Equal("300,129 660x705", At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1.5)));
        // 左や上にある2枚目の画面
        var second = new Box(-1280, -200, 0, 824);
        Equal("-860,77 440x470", At(Placement.Place(second, Anchor.Center, second, 1)));
        // 低い画面では、書いている行を隠さない高さまで縮める
        Equal("300,366 440x354", At(Placement.Place(new Box(300, 340, 301, 360), Anchor.Caret, new Box(0, 0, 1280, 720), 1)));
    }

    public static void パネルは必ず画面に収まる(string dir)
    {
        var rng = new Random(5);
        for (int i = 0; i < 200000; i++)
        {
            int left = rng.Next(-3000, 3000), top = rng.Next(-2000, 2000);
            var area = new Box(left, top, left + rng.Next(300, 4000), top + rng.Next(300, 2400));
            int x = rng.Next(area.Left, area.Right), y = rng.Next(area.Top, area.Bottom);
            var kind = (Anchor)rng.Next(3);
            var at = new Box(x, y, x + rng.Next(0, 3), y + (kind == Anchor.Caret ? rng.Next(8, 60) : 0));
            double scale = new[] { 1, 1.25, 1.5, 1.75, 2, 3 }[rng.Next(6)];
            Box b = Placement.Place(at, kind, area, scale);
            string where = kind + " " + At(at) + " 画面 " + At(area) + " 拡大 " + scale + " → " + At(b);
            True(b.Left >= area.Left && b.Top >= area.Top && b.Right <= area.Right && b.Bottom <= area.Bottom, "はみ出した " + where);
            True(b.Width > 0 && b.Height > 0, "大きさがない " + where);
            bool room = Math.Max(area.Bottom - at.Bottom, at.Top - area.Top) >= (Placement.MinHeight + 6) * scale;
            if (kind == Anchor.Caret && room) True(b.Top >= at.Bottom || b.Bottom <= at.Top, "書いている行を隠した " + where);
        }
    }

    public static void 一万件でも検索が速い(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            string body = string.Concat(Enumerable.Repeat("お世話になっております。確認をお願いします。", 25));
            for (int i = 0; i < 10000; i++) s.AddText(ClipKind.Text, i + body, T0.AddSeconds(i));
        }
        var sw = Stopwatch.StartNew();
        using (var s = new ClipStore(dir, Key))
        {
            Console.WriteLine("      1万件の読み込み " + sw.ElapsedMilliseconds + "ms");
            sw.Restart();
            Equal(0, s.Find(ClipFilter.All, "見つからない").Count);
            Console.WriteLine("      1万件の検索 " + sw.ElapsedMilliseconds + "ms");
            True(sw.ElapsedMilliseconds < 500, "検索が遅い");
        }
    }
}
