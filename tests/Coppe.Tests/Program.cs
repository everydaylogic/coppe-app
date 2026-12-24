using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Coppe.Core;

// 部品を増やさないため、テスト用ライブラリを使わず public static のメソッドを順に実行する。
internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        int failed = 0;
        foreach (MethodInfo test in typeof(Tests).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            string dir = Path.Combine(Path.GetTempPath(), "coppe-test-" + Guid.NewGuid().ToString("N"));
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

    public static void 直した文字に入れ替えると元は消えてピンは引き継ぐ(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "正しい", T0);
            Clip wrong = s.AddText(ClipKind.Text, "まちがい", T0.AddMinutes(1));
            True(s.HasText(ClipKind.Text, "まちがい") && !s.HasText(ClipKind.Text, "ない") && !s.HasText(ClipKind.Url, "まちがい"), "あるものだけ見つかる");
            s.SetPinned(wrong, true);
            Clip right = s.ReplaceText(wrong, ClipKind.Text, "なおした", T0.AddMinutes(2));
            True(right.Pinned, "ピンを引き継ぐ");
            Equal("なおした,正しい", Texts(s));
            // 前からあったものと同じになったら、それを先頭へ移すだけ
            s.ReplaceText(right, ClipKind.Text, "正しい", T0.AddMinutes(3));
            Equal("正しい", Texts(s));
            True(ReferenceEquals(s.Clips[0], s.ReplaceText(s.Clips[0], ClipKind.Text, "正しい", T0.AddMinutes(4))), "同じ内容なら消さない");
        }
        using (var s = new ClipStore(dir, Key)) Equal("正しい", Texts(s));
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

    private static readonly DateTime Noon = new DateTime(2026, 12, 24, 3, 0, 0, DateTimeKind.Utc);

    private static Copied CopiedText(string text, int second, int round = 0) =>
        new Copied { Kind = ClipKind.Text, Text = text, AtUtc = Noon.AddSeconds(second), Round = round };

    private static Copied CopiedImage(string hash, int second, int size = 10) =>
        new Copied { Kind = ClipKind.Image, Hash = hash, Width = 3, Height = 2, Png = new byte[size], Thumb = new byte[1], AtUtc = Noon.AddSeconds(second) };

    /// <summary>入れて、残った数、入った数、あきらめた数を返す。</summary>
    private static string SaveAll(CopyInbox inbox, ClipStore s, double second, bool last = false)
    {
        int saved = 0, failed = 0;
        int left = inbox.Save(s, Noon.AddSeconds(second), last, (item, clip) => saved++, e => failed++);
        return left + " " + saved + " " + failed;
    }

    public static void ためたコピーはコピーした順に入る(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            var inbox = new CopyInbox(1000);
            foreach (string t in new[] { "a", "b", "c" }) inbox.Add(CopiedText(t, t[0]));
            Equal("0 3 0", SaveAll(inbox, s, 200));
            Equal("0 0 0", SaveAll(inbox, s, 200));
            Equal("c,b,a", Texts(s));
            // 準備に時間がかかった画像も、コピーした順の所に入る
            inbox.Add(CopiedImage("絵", 'b'));
            SaveAll(inbox, s, 200);
            Equal(1, s.Clips.ToList().FindIndex(c => c.Kind == ClipKind.Image));
        }
    }

    public static void 消す前のコピーは消した後に入らない(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            var inbox = new CopyInbox(1000);
            s.Clearing += inbox.Forget;
            Copied reading = CopiedText("読んでいる途中", 1, inbox.Round);
            inbox.Add(CopiedText("待っている", 2, inbox.Round));
            s.ClearHistory();
            inbox.Add(reading);
            inbox.Add(CopiedText("消した後", 3, inbox.Round));
            Equal("0 1 0", SaveAll(inbox, s, 4));
            Equal("消した後", Texts(s));
        }
    }

    public static void ためすぎたら古いものから捨てる(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            var inbox = new CopyInbox(100);
            for (int i = 0; i < 3; i++) Equal(0, inbox.Add(CopiedText(new string((char)('a' + i), 16), i)));   // 32バイトずつ
            Equal(1, inbox.Add(CopiedText(new string('d', 16), 3)));
            Equal("0 3 0", SaveAll(inbox, s, 4));
            Equal("dddddddddddddddd,cccccccccccccccc,bbbbbbbbbbbbbbbb", Texts(s));
            // 1件で上限を超えるものは、捨てない
            Equal(0, inbox.Add(CopiedImage("大", 5, 500)));
            Equal("0 1 0", SaveAll(inbox, s, 6));
        }
    }

    public static void 保存に失敗したコピーはやり直して残る(string dir)
    {
        string images = Path.Combine(dir, "images"), away = images + "2";
        using (var s = new ClipStore(dir, Key))
        {
            var inbox = new CopyInbox(1000);
            Directory.Move(images, away);
            inbox.Add(CopiedImage("絵", 0));
            inbox.Add(CopiedText("後の文字", 1));
            Equal("1 1 0", SaveAll(inbox, s, 10));      // 画像だけが残り、文字は待たずに入る
            Equal("1 0 0", SaveAll(inbox, s, 12.9));
            Directory.Move(away, images);
            Equal("0 1 0", SaveAll(inbox, s, 12.95));
            Equal(ClipKind.Image, s.Clips[1].Kind);

            // 3秒たってもだめなら、あきらめて知らせる。終わるときは待たない
            Directory.Move(images, away);
            inbox.Add(CopiedImage("だめ", 20));
            Equal("1 0 0", SaveAll(inbox, s, 20));
            Equal("0 0 1", SaveAll(inbox, s, 23));
            inbox.Add(CopiedImage("終わり", 30));
            Equal("0 0 1", SaveAll(inbox, s, 30, true));
            Directory.Move(away, images);
        }
        using (var s = new ClipStore(dir, Key)) Equal(2, s.Clips.Count);
    }

    public static void 保存の失敗ややり直しで前からあるものを失わない(string dir)
    {
        string images = Path.Combine(dir, "images"), away = images + "2";
        using (var s = new ClipStore(dir, Key))
        {
            Clip pinned = s.AddImageFile("C:\\写真.png", 3, 2, new byte[1], Noon);
            s.SetPinned(pinned, true);
            Directory.Move(images, away);
            bool threw = false;
            try { s.AddImageFile("C:\\写真.png", 3, 2, new byte[1], Noon.AddSeconds(5)); }
            catch (IOException) { threw = true; }
            True(threw, "書けないのに失敗しない");
            Equal(pinned, s.Clips.Single());
            Directory.Move(away, images);

            // 後のコピーが先に入っていたら、前のコピーのやり直しで古い所へ戻さない
            s.AddText(ClipKind.Text, "同じ", Noon.AddSeconds(30));
            s.AddText(ClipKind.Text, "間", Noon.AddSeconds(20));
            s.AddText(ClipKind.Text, "同じ", Noon.AddSeconds(10));
            Equal("同じ", s.Clips[0].Text);
        }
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
            Equal("t", Texts(s, ClipFilter.Text));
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

    public static void 画像ファイルはサムネイルだけ持ち画像とファイルの両方に出る(string dir)
    {
        string images = Path.Combine(dir, "images");
        Func<ClipStore, byte, byte[]> thumb = (st, b) => st.EncryptImage(new byte[] { b, b, b });
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Files, @"C:\a.txt", T0);
            Clip photo = s.AddImageFile(@"C:\写真.png", 1280, 720, thumb(s, 1), T0.AddMinutes(1));
            s.AddText(ClipKind.Files, "C:\\x.png\nC:\\y.png", T0.AddMinutes(2));     // 2つ以上は、ふつうのファイル
            True(photo.IsImageFile && photo.HasThumb, "画像ファイルのしるし");
            Equal(ClipKind.Files, photo.Kind);
            Equal(@"C:\写真.png", Texts(s, ClipFilter.Image));
            Equal("C:\\x.png\nC:\\y.png," + @"C:\写真.png,C:\a.txt", Texts(s, ClipFilter.Files));
            True(s.ReadThumb(photo).SequenceEqual(new byte[] { 1, 1, 1 }), "サムネイルが読める");
            Equal(1, Directory.GetFiles(images).Length);        // 中身は持たない。サムネイルだけ
            Equal("写真", Texts(s, ClipFilter.Image, "写真").Length > 0 ? "写真" : "");

            // 同じファイルをもう一度コピーしたら、1件のまま先頭へ。中身が変わっていたら、サムネイルと大きさも新しくする
            Clip again = s.AddImageFile(@"C:\写真.png", 640, 480, thumb(s, 2), T0.AddMinutes(3));
            True(ReferenceEquals(photo, again), "同じ1件");
            Equal("640x480", photo.Width + "x" + photo.Height);
            True(s.ReadThumb(photo).SequenceEqual(new byte[] { 2, 2, 2 }), "サムネイルが新しくなる");
            Equal(3, s.Clips.Count);

            // 消して戻すと、サムネイルも戻る
            ClipStore.Removed gone = s.DeleteForUndo(photo);
            Equal(0, Directory.GetFiles(images).Length);
            s.Restore(gone);
            True(s.ReadThumb(photo).SequenceEqual(new byte[] { 2, 2, 2 }), "戻すとサムネイルも戻る");
        }
        // 再起動しても残り、要らないファイルの片付けで消されない
        File.WriteAllText(Path.Combine(images, "orphan.thumb"), "x");
        using (var s = new ClipStore(dir, Key))
        {
            Clip photo = s.Clips.Single(c => c.IsImageFile);
            True(s.ReadThumb(photo).SequenceEqual(new byte[] { 2, 2, 2 }), "再起動してもサムネイルが読める");
            Equal(1, Directory.GetFiles(images).Length);
            // 期限で消えたら、サムネイルも消える
            s.Purge(1, T0.AddDays(5));
            Equal(0, Directory.GetFiles(images).Length);
        }
    }

    public static void 画像ファイルのサムネイルがなければふつうのファイルとして読み込む(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            var source = new Clip { Kind = ClipKind.Files, Text = @"D:\写真.jpg", Hash = "h", Width = 300, Height = 200, CopiedUtc = T0, Pinned = true };
            True(s.Import(source, null, null), "読み込める");
            Clip c = s.Clips.Single();
            True(!c.IsImageFile, "サムネイルがないので、ふつうのファイル");
            Equal("", Texts(s, ClipFilter.Image));
            var other = new Clip { Kind = ClipKind.Files, Text = @"D:\絵.png", Hash = "h2", Width = 30, Height = 20, CopiedUtc = T0, Pinned = true };
            True(s.Import(other, null, s.EncryptImage(new byte[] { 7 })), "サムネイル付きも読み込める");
            Equal(@"D:\絵.png", Texts(s, ClipFilter.Image));
        }
    }

    public static void 画像ファイルかどうかは名前で見る(string dir)
    {
        foreach (string yes in new[] { @"C:\a.png", @"C:\a.PNG", @"C:\写真.jpg", @"C:\b.jpeg", @"C:\c.gif", @"C:\d.bmp", @"C:\e.WebP" })
            True(Clip.LooksLikeImageFile(yes), yes);
        foreach (string no in new[] { @"C:\a.txt", @"C:\png", @"C:\フォルダ", @"C:\a.png.txt", "", null })
            True(!Clip.LooksLikeImageFile(no), no ?? "null");
        True(!new Clip { Kind = ClipKind.Files, Text = "x" }.IsImageFile, "大きさがなければ画像ファイルではない");
        True(!new Clip { Kind = ClipKind.Image, Width = 3, Height = 3 }.IsImageFile, "画像は画像ファイルではない");
    }

    public static void 差し込みを貼るときの中身に置き換える(string dir)
    {
        var day = new DateTime(2026, 12, 20, 9, 5, 0);     // 日曜日
        Equal("12月20日 / 12月20日（日） / 2026年12月20日 / 2026/12/20 / 令和8年12月20日",
            string.Join(" / ", Inserts.DayFormats.Select(f => Inserts.Day(day, f))));
        Equal("12月20日", Inserts.Fill("{今日}", day, "", out _));
        Equal("12月20日（日）", Inserts.Fill("{今日:月日(曜)}", day, "", out _));     // 半角のかっこでも
        Equal("9:05", Inserts.Fill("{時刻}", day, "", out _));
        Equal("見て https://example.com/a を", Inserts.Fill("見て {コピー中} を", day, "https://example.com/a", out _));
        Equal("見て  を", Inserts.Fill("見て {コピー中} を", day, null, out _));        // コピーしていなければ空
        // 日本語入力のまま打った全角でも
        Equal("12/20 は 2026/12/20", Inserts.Fill("12/20 は ｛今日：年/月/日｝", day, "", out _));
        // 知らない書き方や、二重のかっこ（穴埋め）は、そのまま
        Equal("{今日:曜日} {{今日}} {時刻:秒} {明日} {コピー中:x}", Inserts.Fill("{今日:曜日} {{今日}} {時刻:秒} {明日} {コピー中:x}", day, "c", out _));
        True(!Inserts.Has("{今日:曜日} {{今日}} {x}") && !Inserts.Has("") && !Inserts.Has(null), "差し込みがない");
        True(Inserts.Has("a {カーソル} b") && Inserts.Has("｛時刻｝"), "差し込みがある");
        Equal("{今日:年/月/日}", Inserts.Token(Inserts.Today, "年/月/日"));
        Equal("{カーソル}", Inserts.Token(Inserts.Cursor));
    }

    public static void 差し込みのカーソルは戻すキーの回数を数える(string dir)
    {
        var now = new DateTime(2026, 1, 5);
        Equal("こんにちは、さん", Inserts.Fill("こんにちは、{カーソル}さん", now, "", out int back));
        Equal(2, back);
        // 改行は1回、絵文字は1回、2つ目のカーソルは消す
        Equal("前\r\n後😀{x}", Inserts.Fill("前{カーソル}\r\n後{カーソル}😀{x}", now, "", out back));
        Equal(6, back);     // 改行・後・😀・{・x・}
        Inserts.Fill("末尾{カーソル}", now, "", out back);
        Equal(0, back);
        Inserts.Fill("カーソルなし", now, "", out back);
        Equal(0, back);
        // 差し込んだ中身の分も数える
        Inserts.Fill("{カーソル}{コピー中}", now, "abc", out back);
        Equal(3, back);
        Equal(2, Inserts.KeyPresses("a\nb".Substring(1)));
    }

    public static void 和暦は元年と改元の日を正しく書く(string dir)
    {
        Equal("令和元年", Inserts.Era(new DateTime(2019, 5, 1)));
        Equal("平成31年", Inserts.Era(new DateTime(2019, 4, 30)));
        Equal("令和8年", Inserts.Era(new DateTime(2026, 12, 20)));
        Equal("平成元年", Inserts.Era(new DateTime(1989, 1, 8)));
        Equal("昭和64年", Inserts.Era(new DateTime(1989, 1, 7)));
    }

    public static void 直した画像を登録したり置き換えたりできる(string dir)
    {
        Guid id, copyId;
        using (var s = new ClipStore(dir, Key))
        {
            Clip made = s.NewImageSnippet("h1", 40, 30, s.EncryptImage(new byte[] { 1 }), s.EncryptImage(new byte[] { 2 }));
            made.Title = "地図";
            s.SaveSnippet(made);
            id = made.Id;
            True(made.IsSnippet && s.Snippets.Contains(made), "登録された");
            Equal("40x30", made.Width + "x" + made.Height);
            True(s.ReadImage(made).SequenceEqual(new byte[] { 1 }) && s.ReadThumb(made).SequenceEqual(new byte[] { 2 }), "画像が読める");
            // 新しく登録（写し）は、元とは別の画像を持つ
            Clip copy = s.ToSnippet(made);
            copy.Title = "地図のコピー";
            s.SaveSnippet(copy);
            copyId = copy.Id;
            // 元を置き換えても、写しは変わらない
            made.Text = "読み取った文字";
            s.ReplaceImage(made, "h2", 20, 15, s.EncryptImage(new byte[] { 3 }), s.EncryptImage(new byte[] { 4 }));
            s.SaveSnippet(made);
            Equal("", made.Text);       // 新しい画像から読み直す
            True(s.ReadImage(copy).SequenceEqual(new byte[] { 1 }), "写しは元のまま");
        }
        using (var s = new ClipStore(dir, Key))
        {
            Clip made = s.Snippets.Single(c => c.Id == id), copy = s.Snippets.Single(c => c.Id == copyId);
            Equal("20x15 h2 40x30", made.Width + "x" + made.Height + " " + made.Hash + " " + copy.Width + "x" + copy.Height);
            True(s.ReadImage(made).SequenceEqual(new byte[] { 3 }) && s.ReadThumb(made).SequenceEqual(new byte[] { 4 }), "置き換えた画像が、再起動後も読める");
            Equal(2, s.Snippets.Count);
        }
    }

    public static void 消したものはファイルの中にも残らない(string dir)
    {
        string other = Path.Combine(dir, "比べる");
        Directory.CreateDirectory(other);
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "残す1", T0);
            Clip secret = s.AddText(ClipKind.Text, "うっかりコピーしたパスワード", T0.AddMinutes(1));
            s.AddText(ClipKind.Text, "残す2", T0.AddMinutes(2));
            s.Delete(secret);
        }
        using (var s = new ClipStore(other, Key))
        {
            s.AddText(ClipKind.Text, "残す1", T0);
            s.AddText(ClipKind.Text, "残す2", T0.AddMinutes(2));
        }
        // 暗号化されていて中身は読めないので、大きさで比べる。消した記録が残っていれば、その分だけ大きい
        Equal(new FileInfo(Path.Combine(other, "history.dat")).Length, new FileInfo(Path.Combine(dir, "history.dat")).Length);
        using (var s = new ClipStore(dir, Key))
            Equal("残す2,残す1", Texts(s, ClipFilter.All));
    }

    public static void 履歴をすべて消すと古い記録も書き直して消す(string dir)
    {
        string path = Path.Combine(dir, "history.dat");
        using (var s = new ClipStore(dir, Key))
        {
            Clip c = s.AddText(ClipKind.Text, "ピン留めする", T0);
            s.SetPinned(c, true);
            s.SetPinned(c, false);
            s.SetPinned(c, true);       // 同じものの記録が何度も足される（起動し直すまで残る）
            long before = new FileInfo(path).Length;
            Equal(0, s.ClearHistory());     // 消すものはない
            True(new FileInfo(path).Length < before, "古い記録がなくなり、小さくなる");
            Equal("ピン留めする", Texts(s, ClipFilter.All));
        }
    }

    public static void 入力して貼る画面では差し込みの中身を見せる(string dir)
    {
        var now = new DateTime(2026, 12, 21, 9, 5, 0);
        string Show(List<Inserts.Piece> pieces) => string.Join("|", pieces.Select(p => (p.Insert ? (p.Missing ? "!" : "*") : "") + p.Text));
        Equal("*12月21日（月）|に伺います。|*9:05|、資料は|*見積書| です。",
            Show(Inserts.Preview("{今日:月日（曜）}に伺います。{時刻}、資料は{コピー中}{カーソル} です。", now, "見積書")));
        Equal("宛名 |!（コピーなし）", Show(Inserts.Preview("宛名 {コピー中}", now, "")));
        Equal("{今日:へんな書き方} と {{宛名}}", Show(Inserts.Preview("{今日:へんな書き方} と {{宛名}}", now, "x")));
        Equal("*" + new string('あ', Inserts.PreviewLength) + "…", Show(Inserts.Preview("｛コピー中｝", now, new string('あ', 5000))));
        Equal("", Show(Inserts.Preview("{カーソル}", now, "")));
        // 切れ目に絵文字（2つで1文字）があっても、半分に切らない
        string emoji = new string('あ', Inserts.PreviewLength - 1) + "😀" + "続き";
        Equal("*" + new string('あ', Inserts.PreviewLength - 1) + "…", Show(Inserts.Preview("{コピー中}", now, emoji)));
    }

    public static void 登録したものの並びを変えると起動し直しても残る(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            foreach (string t in new[] { "A", "B", "C", "D" }) s.SaveSnippet(new Clip { Kind = ClipKind.Text, Text = t });
            Clip a = s.Snippets[0], c = s.Snippets[2], d = s.Snippets[3];
            True(s.MoveSnippet(d, a, false), "D を A の前へ");
            Equal("D,A,B,C", string.Join(",", s.Snippets.Select(x => x.Text)));
            True(s.MoveSnippet(d, c, true), "D を C の後ろへ（一番下）");
            Equal("A,B,C,D", string.Join(",", s.Snippets.Select(x => x.Text)));
            True(s.MoveSnippet(a, c, false), "A を C の前へ");
            Equal("B,A,C,D", string.Join(",", s.Snippets.Select(x => x.Text)));
            True(!s.MoveSnippet(a, a, true), "自分の所へは動かさない");
            Clip history = s.AddText(ClipKind.Text, "履歴", T0);
            True(!s.MoveSnippet(history, a, true), "履歴は動かさない");
        }
        using (var s = new ClipStore(dir, Key))
            Equal("B,A,C,D", string.Join(",", s.Snippets.Select(x => x.Text)));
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

    public static void 消したものを元に戻せる(string dir)
    {
        byte[] png = Enumerable.Range(0, 3000).Select(i => (byte)(i * 7)).ToArray();
        using (var s = new ClipStore(dir, Key))
        {
            s.AddText(ClipKind.Text, "a", T0);
            Clip b = s.AddText(ClipKind.Text, "b", T0.AddMinutes(1));
            s.AddText(ClipKind.Text, "c", T0.AddMinutes(2));
            s.SetPinned(b, true);
            ClipStore.Removed gone = s.DeleteForUndo(b);
            Equal("c,a", Texts(s));
            s.AddText(ClipKind.Text, "d", T0.AddMinutes(3));
            True(ReferenceEquals(b, s.Restore(gone)), "同じ1件が戻る");
            Equal("b,d,c,a", Texts(s));        // ピン留めは先頭のまま
            True(b.Pinned, "ピン留めも戻る");
            True(ReferenceEquals(b, s.Restore(gone)), "2回戻しても増えない");

            // 消した後に同じものをコピーしていたら、増やさずにそちらを返す
            Clip c = s.Clips.First(x => x.Text == "c");
            ClipStore.Removed goneC = s.DeleteForUndo(c);
            Clip again = s.AddText(ClipKind.Text, "c", T0.AddMinutes(4));
            True(ReferenceEquals(again, s.Restore(goneC)), "あとからコピーした方を返す");
            Equal(4, s.Clips.Count);

            // 画像は、消したときにファイルも消えるが、戻すと元どおりに読める
            Clip image = s.AddImage("img", 10, 20, s.EncryptImage(png), s.EncryptImage(new byte[] { 9 }), T0.AddMinutes(5));
            ClipStore.Removed goneImage = s.DeleteForUndo(image);
            Equal(0, Directory.GetFiles(Path.Combine(dir, "images")).Length);
            s.Restore(goneImage);
            True(s.ReadImage(image).SequenceEqual(png), "画像が戻る");

            // 登録したものは、元の順番に戻る
            foreach (string t in new[] { "一", "二", "三" }) s.SaveSnippet(new Clip { Kind = ClipKind.Text, Text = t });
            s.Restore(s.DeleteForUndo(s.Snippets[1]));
            Equal("一,二,三", string.Join(",", s.Snippets.Select(x => x.Text)));
            True(s.DeleteForUndo(new Clip { Text = "ない" }) == null, "ないものは消せない");
        }
        using (var s = new ClipStore(dir, Key))
        {
            Equal("b,c,d,a", Texts(s, ClipFilter.Text));
            Equal("一,二,三", string.Join(",", s.Snippets.Select(x => x.Text)));
            True(s.ReadImage(s.Clips.First(x => x.Kind == ClipKind.Image)).SequenceEqual(png), "再起動しても画像が戻っている");
        }
    }

    public static void でたらめな操作を続けても手本と同じになる(string dir)
    {
        for (int seed = 0; seed < 30; seed++)
        {
            string d = Path.Combine(dir, "s" + seed);
            var rng = new Random(seed);
            var model = new List<KeyValuePair<string, bool>>();     // 新しい順の、内容とピン留め
            ClipStore.Removed removed = null;
            KeyValuePair<string, bool> removedModel = default(KeyValuePair<string, bool>);
            var s = new ClipStore(d, Key);
            DateTime now = T0;
            for (int i = 0; i < 400; i++)
            {
                now = now.AddMinutes(1);
                int at = model.Count == 0 ? -1 : rng.Next(model.Count);
                switch (rng.Next(12))
                {
                    case 0:
                        if (at < 0) break;
                        // 消したものは、あとで戻すことがある
                        removed = s.DeleteForUndo(s.Clips[at]); removedModel = model[at]; model.RemoveAt(at);
                        break;
                    case 4:
                        if (removed == null || rng.Next(3) != 0) break;
                        int same = model.FindIndex(m => m.Key == removedModel.Key);
                        Clip back = s.Restore(removed);
                        if (same >= 0) { if (removedModel.Value && !model[same].Value) model[same] = new KeyValuePair<string, bool>(model[same].Key, true); }
                        else
                        {
                            // コピーした時刻の場所に戻る。ピン留めは先頭の組に入る
                            var all = s.Clips.ToList();
                            model.Insert(all.IndexOf(back), removedModel);
                        }
                        removed = null;
                        break;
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

    /// <summary>COPPE_SMALL_DISK に、数百KBしかない置き場所を渡したときだけ試す。</summary>
    public static void ディスクがいっぱいになっても保存済みの履歴は無事(string dir)
    {
        string disk = Environment.GetEnvironmentVariable("COPPE_SMALL_DISK");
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
        Equal(ThemeChoice.System, s.Theme);     // はじめは Windows に合わせる
        True(!s.BigText, "はじめは標準の大きさ");
        s.Position = PanelPosition.Center;
        s.Theme = ThemeChoice.Dark;
        s.BigText = true;
        Equal("", s.ImageFolder);       // はじめは空（ピクチャから選ぶ）
        s.ImageFolder = @"C:\Users\me\Pictures\資料 = 画像";
        s.ExcludedApps = Settings.ParseApps(new[] { " foo.exe ", "", "FOO", "メモ帳" });
        s.Save(path);
        s.Save(path);
        s = Settings.Load(path);
        Equal("Ctrl+Shift+B", s.HotkeyText);
        Equal(7, s.RetentionDays);
        Equal(PanelPosition.Center, s.Position);
        Equal("foo,メモ帳", string.Join(",", s.ExcludedApps));
        Equal(ThemeChoice.Dark, s.Theme);
        True(s.BigText, "大きいが残る");
        Equal(@"C:\Users\me\Pictures\資料 = 画像", s.ImageFolder);     // = が入っていても読める
        // お試しの版（v0.20.0 の途中）で残った IconLook= は、読み飛ばす
        File.WriteAllText(path, "Modifiers=0\nKey=あ\nRetentionDays=-3\nPosition=9\nTheme=7\nBigText=はい\nIconLook=3\nゴミ");
        s = Settings.Load(path);
        Equal(PanelPosition.Auto, s.Position);
        Equal(ThemeChoice.System, s.Theme);
        True(!s.BigText, "読めない値は標準");
        File.WriteAllText(path, "Theme=Light");
        Equal(ThemeChoice.Light, Settings.Load(path).Theme);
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
        // 文字を大きくすると、画面も同じ割合で大きくなる。かんたんモードには効かない
        Equal("300,126 528x564", At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.Normal, true)));
        Equal("300,129 792x846", At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1.5, PanelSize.Normal, true)));
        Equal("300,126 720x792", At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.Large, true)));
        Equal(At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.Easy)),
              At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.Easy, true)));
        Equal(At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.EasyLarge)),
              At(Placement.Place(new Box(300, 100, 301, 120), Anchor.Caret, screen, 1, PanelSize.EasyLarge, true)));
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
            Box b = Placement.Place(at, kind, area, scale, (PanelSize)rng.Next(4), rng.Next(2) == 0);
            string where = kind + " " + At(at) + " 画面 " + At(area) + " 拡大 " + scale + " → " + At(b);
            True(b.Left >= area.Left && b.Top >= area.Top && b.Right <= area.Right && b.Bottom <= area.Bottom, "はみ出した " + where);
            True(b.Width > 0 && b.Height > 0, "大きさがない " + where);
            bool room = Math.Max(area.Bottom - at.Bottom, at.Top - area.Top) >= (Placement.MinHeight + 6) * scale;
            if (kind == Anchor.Caret && room) True(b.Top >= at.Bottom || b.Bottom <= at.Top, "書いている行を隠した " + where);
        }
    }

    public static void 定型文の穴埋め(string dir)
    {
        const string t = "{{宛名}}さま\r\n{{日付}}で問題ございません。\r\n{{ 宛名 }}さまのご都合は？";
        Equal("宛名,日付", string.Join(",", Blanks.Names(t)));
        Equal("田中さま\r\n12月18日で問題ございません。\r\n田中さまのご都合は？", Blanks.Fill(t, n => n == "宛名" ? "田中" : "12月18日"));
        Equal("件名,名前", string.Join(",", Blanks.Names("｛｛件名｝｝と{{名前｝｝")));       // 全角や混ざった打ち方
        foreach (string plain in new[] { "", "{宛名}", "{{}}", "{{  }}", "{{a\nb}}", "if (x) { y = {}; }", "{{{", "}}{{", "{ \"a\": { \"b\": 1 } }" })
        {
            True(!Blanks.Has(plain), "穴ではない: " + plain);
            Equal(plain, Blanks.Fill(plain, n => "×"));
        }
        // 入れた中身に {{ }} があっても、もう一度置き換えない
        Equal("{{b}}と1", Blanks.Fill("{{a}}と{{b}}", n => n == "a" ? "{{b}}" : "1"));
        var now = new DateTime(2026, 12, 16, 9, 5, 0);
        Equal("12月16日（水）", Blanks.Default("今日", now));
        Equal("12月16日（水）", Blanks.Default("日付", now));
        Equal("1月1日（金）", Blanks.Default("明日", new DateTime(2026, 12, 31)));
        Equal("9:05", Blanks.Default("時刻", now));
        Equal("", Blanks.Default("宛名", now));
        True(Blanks.Names(string.Concat(Enumerable.Repeat("{{穴}}", 50000))).Count == 1, "多くても止まらない");
    }

    private static byte[] Export(ClipStore store, string password, bool history)
    {
        var ms = new MemoryStream();
        Backup.Write(ms, password, store.ToExport(history).Select(c => new Backup.Item
        {
            Clip = c,
            Png = c.Kind == ClipKind.Image ? store.ReadImage(c) : null,
            Thumb = c.Kind == ClipKind.Image ? store.ReadThumb(c) : null,
        }));
        return ms.ToArray();
    }

    private static int Import(ClipStore store, byte[] data, string password)
    {
        int added = 0;
        // 画面の読み込みと同じく、確かめてから取り込む
        Backup.ReadChecked(new MemoryStream(data), password, i =>
        {
            if (store.Import(i.Clip, i.Png == null ? null : store.EncryptImage(i.Png), i.Thumb == null ? null : store.EncryptImage(i.Thumb))) added++;
        });
        return added;
    }

    public static void 書き出して別のPCで読み込む(string dir)
    {
        var now = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
        string from = Path.Combine(dir, "from"), to = Path.Combine(dir, "to");
        byte[] toKey = RecordCrypto.NewKey();
        byte[] small, all;
        using (var a = new ClipStore(from, RecordCrypto.NewKey()))
        {
            a.AddText(ClipKind.Text, "古い履歴", now.AddHours(-3));
            a.SetPinned(a.AddText(ClipKind.Text, "住所🏠", now.AddHours(-2)), true);
            a.AddText(ClipKind.Url, "https://example.com/", now.AddHours(-1));
            Clip image = a.AddImage("hash", 30, 20, a.EncryptImage(new byte[] { 1, 2, 3 }), a.EncryptImage(new byte[] { 4 }), now);
            a.SaveSnippet(new Clip { Text = "{{宛名}}さま", Title = "挨拶", Folder = "メール" });
            Clip logo = a.ToSnippet(image);
            logo.Title = "ロゴ";
            a.SaveSnippet(logo);
            small = Export(a, "ひみつの言葉12", false);
            all = Export(a, "ひみつの言葉12", true);
        }
        True(Encoding.UTF8.GetString(all).IndexOf("example", StringComparison.Ordinal) < 0, "中身がそのまま見えてはいけない");

        using (var b = new ClipStore(to, toKey))
        {
            b.AddText(ClipKind.Text, "もとからある", now.AddHours(-1.5));
            b.AddText(ClipKind.Text, "住所🏠", now.AddHours(-9));
            Equal(3, Import(b, small, "ひみつの言葉１２"));     // 全角の数字でも同じとみなす
            Equal("住所🏠,もとからある", string.Join(",", b.Find(ClipFilter.All, "").Select(c => c.Text)));
            True(b.Clips.Single(c => c.Text == "住所🏠").Pinned, "ピンが付く");
            Equal("挨拶,ロゴ", string.Join(",", b.Snippets.Select(s => s.Title)));
            Equal("メール", b.Snippets[0].Folder);
            Equal(0, Import(b, small, "ひみつの言葉12"));       // 2回読み込んでも増えない
            Equal(3, Import(b, all, "ひみつの言葉12"));
        }
        using (var b = new ClipStore(to, toKey))
        {
            Equal(null, b.BrokenFileBackup);
            Equal("住所🏠,,https://example.com/,もとからある,古い履歴", string.Join(",", b.Find(ClipFilter.All, "").Select(c => c.Text)));
            Equal("1,2,3", string.Join(",", b.ReadImage(b.Snippets[1])));
            Equal("4", string.Join(",", b.ReadThumb(b.Clips.Single(c => c.Kind == ClipKind.Image))));
        }
    }

    public static void 壊れた書き出しファイルは読み込まない(string dir)
    {
        byte[] data;
        using (var a = new ClipStore(Path.Combine(dir, "a"), RecordCrypto.NewKey()))
        {
            for (int i = 0; i < 3; i++) a.SaveSnippet(new Clip { Text = "文" + i });
            data = Export(a, "password1", false);
        }
        // 前からの読み方（Read）と、確かめてから取り込む読み方（ReadChecked）の両方で。
        // ReadChecked は、壊れていれば1件も渡さない（半分だけ取り込まない）
        foreach (bool check in new[] { false, true })
        {
            int calls = 0;
            string Try(byte[] d, string password)
            {
                calls = 0;
                try
                {
                    if (check) Backup.ReadChecked(new MemoryStream(d), password, i => calls++);
                    else Backup.Read(new MemoryStream(d), password, i => calls++);
                    return "ok";
                }
                catch (Backup.WrongPasswordException) { return "パスワード"; }
                catch (InvalidDataException) { return check && calls > 0 ? "途中まで渡した" : "壊れ"; }
            }
            Equal("ok", Try(data, "password1"));
            Equal("パスワード", Try(data, "password2"));
            Equal(0, calls);
            Equal("壊れ", Try(new byte[0], "password1"));
            Equal("壊れ", Try(Encoding.ASCII.GetBytes("これは違うファイルです。これは違うファイルです。"), "password1"));
            int firstRecord = 28 + 4 + BitConverter.ToInt32(data, 28);
            foreach (int cut in new[] { 10, 27, 30, firstRecord, firstRecord + 2, firstRecord + 50, data.Length - 1 })
                Equal("壊れ", Try(data.Take(cut).ToArray(), "password1"));
            byte[] bent = (byte[])data.Clone();
            bent[firstRecord + 30] ^= 1;
            Equal("壊れ", Try(bent, "password1"));
            // 2件目を抜いて、後ろを詰めたもの
            int secondRecord = firstRecord + 4 + BitConverter.ToInt32(data, firstRecord);
            Equal("壊れ", Try(data.Take(firstRecord).Concat(data.Skip(secondRecord)).ToArray(), "password1"));
            // 回数が大きすぎるファイルで固まらない
            byte[] slow = (byte[])data.Clone();
            BitConverter.GetBytes(int.MaxValue).CopyTo(slow, 8);
            Equal("壊れ", Try(slow, "password1"));
        }
        int count = 0;
        Equal(3, Backup.ReadChecked(new MemoryStream(data), "password1", i => count++));
        Equal(3, count);
    }

    public static void 画像の文字で探せて再起動しても残る(string dir)
    {
        using (var s = new ClipStore(dir, Key))
        {
            Clip a = s.AddImage("a", 10, 10, s.EncryptImage(new byte[1]), s.EncryptImage(new byte[1]), T0);
            Clip b = s.AddImage("b", 10, 10, s.EncryptImage(new byte[1]), s.EncryptImage(new byte[1]), T0.AddSeconds(1));
            Equal(b, s.NextUnreadImage(c => false));
            Equal(a, s.NextUnreadImage(c => c == b));
            s.SetImageText(b, "会議室の予約");
            s.SetImageText(a, "");
            Equal(null, s.NextUnreadImage(c => false));
            s.AddImage("b", 10, 10, null, null, T0.AddSeconds(2));
            Equal(1, s.Find(ClipFilter.Image, "会議").Count);
            s.Delete(a);
            s.SetImageText(a, "消した後");
        }
        using (var s = new ClipStore(dir, Key))
        {
            Equal(1, s.Clips.Count);
            Equal("会議室の予約", s.Find(ClipFilter.All, "予約").Single().Text);
            Equal(null, s.NextUnreadImage(c => false));
        }
    }

    public static void 読み取った文字を見た目どおりに並べる(string dir)
    {
        ReadLayout.Piece P(string text, double x, double y, double w, double h) => new ReadLayout.Piece { Text = text, X = x, Y = y, W = w, H = h };
        Equal("番号2026-08を\r\nopen the file\r\n名前 田中", ReadLayout.Join(new[]
        {
            new[] { P("田", 300, 80, 20, 20), P("中", 322, 80, 20, 20) },
            new[] { P("番", 0, 0, 20, 20), P("号", 22, 0, 20, 20), P("2026-08", 50, 3, 70, 16), P("を", 130, 0, 20, 20) },
            new[] { P("open", 0, 40, 40, 16), P("the", 46, 40, 30, 16), P("file", 82, 40, 30, 16) },
            new[] { P("名", 0, 82, 20, 20), P("前", 22, 82, 20, 20) },
        }));
        Equal("192.168", ReadLayout.Join(new[] { new[] { P("1", 0, 0, 3, 14), P("92", 7, 0, 14, 14), P(".", 23, 11, 2, 2), P("168", 29, 0, 20, 14) } }));
        Equal("右の行\r\n左の行", ReadLayout.Join(new[]
        {
            new[] { P("左", 0, 0, 20, 20), P("の", 0, 22, 20, 20), P("行", 0, 44, 20, 20) },
            new[] { P("右", 40, 0, 20, 20), P("の", 40, 22, 20, 20), P("行", 40, 44, 20, 20) },
        }));
        Equal("", ReadLayout.Join(new ReadLayout.Piece[0][]));
    }

    public static void 読み取りの決まった間違いを直す(string dir)
    {
        foreach (string pair in new[]
        {
            "use「.name@example.com=user.name@example.com", "typesc「ipt=typescript", "12′980円=12,980円", "2026ー1216ー0834=2026-1216-0834",
            "example・com=example.com", "ありませんがあリました=ありませんがありました", "0X80070005=0x80070005", @"C:%Public%a.xlsx=C:\Public\a.xlsx",
            "「キャンセル」を押す=「キャンセル」を押す", "「OK」と「Cancel」=「OK」と「Cancel」", "データ=データ", "100%の力=100%の力", "「途中まで=「途中まで",
        })
        {
            string[] p = pair.Split('=');
            Equal(p[1], ReadLayout.Tidy(p[0]));
        }
    }

    public static void 小さいかなを大きさと場所で見分ける(string dir)
    {
        // 大きい字は 20×20。「っ」のように続く _ は、小さくて下に寄っている字
        string Fix(string seen, double tilt = 0)
        {
            var line = new List<ReadLayout.Piece>();
            for (int i = 0; i < seen.Length; i++)
            {
                bool small = i + 1 < seen.Length && seen[i + 1] == '_';
                bool flat = "つっ".IndexOf(seen[i]) >= 0;
                line.Add(new ReadLayout.Piece
                {
                    Text = seen[i].ToString(), X = line.Count * 22,
                    W = small ? 14 : 19, H = small ? flat ? 11 : 14 : flat ? 14 : 20, Y = small ? flat ? 8 : 6 : flat ? 4 : 0,
                });
                if (small) i++;
            }
            line = line.Select(p => { p.Y += p.X * tilt; return p; }).ToList();
            ReadFix.SmallKana(line);
            return string.Concat(line.Select(p => p.Text));
        }
        foreach (string pair in new[]
        {
            "写真ちよ_つ_とした=写真ちょっとした", "じや_あゆつ_くり=じゃあゆっくり", "いっか質問がある=いつか質問がある", "安いやつを2っください=安いやつを2つください",
            "フア_イルを=ファイルを", "キヤ_ツ_シユ_=キャッシュ", "いつかきよい=いつかきよい", "しやすいよう=しやすいよう", "ちょ_っ_と=ちょっと", "あっ_=あっ",
        })
        {
            string[] p = pair.Split('=');
            Equal(p[1], Fix(p[0]));
            Equal(p[1], Fix(p[0], 0.03));
        }

        // 縦書きは、下の字ほど低いのが当たり前なので触らない
        List<ReadLayout.Piece> column = "ちよつとした".Select((c, i) => new ReadLayout.Piece { Text = c.ToString(), X = 0, Y = i * 22, W = 16, H = 16 }).ToList();
        ReadFix.Fix(column, new byte[0], 0, 0);
        Equal("ちよつとした", string.Concat(column.Select(p => p.Text)));
    }

    public static void 数字の点を画像の中の場所に合わせる(string dir)
    {
        // 本当に書いてある文字を絵にして、読み取りの結果(空白で区切った、かたまりごとの文字)を直せるか
        string Fix(string real, string seen, bool dark = false)
        {
            const int Width = 400, Height = 60;
            var pixels = new byte[Width * Height * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(dark ? 30 : 250);
            void Box(int x, int y, int w, int h)
            {
                for (int b = y; b < y + h; b++) for (int a = x; a < x + w; a++) for (int c = 0; c < 4; c++) pixels[(b * Width + a) * 4 + c] = (byte)(dark ? 230 : 20);
            }
            var at = new List<int>();
            int pen = 20;
            foreach (char c in real)
            {
                if (c == ' ') { pen += 10; continue; }
                if (c == '.') { Box(pen, 36, 4, 4); pen += 6; continue; }
                if (c == ',') { Box(pen, 36, 4, 8); pen += 6; continue; }
                at.Add(pen);
                if (c == '1') { Box(pen + 6, 14, 4, 26); Box(pen - 2, 16, 8, 3); }        // 左のひげは、前の「.」の真上にかかる
                else { Box(pen, 14, 14, 3); Box(pen, 14, 3, 26); Box(pen + 11, 14, 3, 26); Box(pen, 37, 14, 3); }
                pen += 18;
            }
            var line = new List<ReadLayout.Piece>();
            int n = 0;
            foreach (string word in seen.Split(' '))
            {
                int first = at[n];
                n += word.Count(char.IsLetterOrDigit);
                line.Add(new ReadLayout.Piece { Text = word, X = first, Y = 14, W = at[n - 1] + 14 - first, H = 26 });
            }
            ReadFix.Dots(line, pixels, Width, Height);
            return string.Join(" ", line.Select(p => p.Text));
        }
        Equal("4.6", Fix("4.6", "46"));
        Equal("3.14", Fix("3.14", "314"));
        Equal("3.14GB", Fix("3.14GB", "31.4GB"));
        Equal("2.1", Fix("2.1", "2 1"));
        Equal("1.5", Fix("1.5", "1 .5"));
        Equal("0.10.2", Fix("0.10.2", "0.102"));
        Equal("192.168.10.254", Fix("192.168.10.254", "192.168 10 254", dark: true));
        Equal("12,980", Fix("12,980", "12.980"));
        Equal("12,980", Fix("12,980", "12980"));
        Equal("1234", Fix("1234", "12.34"));
        Equal("3 4.5", Fix("3 4.5", "3 45"));
        Equal("10 20", Fix("10 20", "10 20"));
        Equal("12.5", Fix("12.75", "12.5"));        // 数字の数が合わないときは、触らない
    }

    public static void 小さい字のカンマとピリオドを見分ける(string dir)
    {
        // Windows の読み取りが「1,234,567 と 3.14 と 2,500」を読んだときの、本当の画像（Yu Gothic UI 14px を2倍にしたもの）と結果。
        // 小さい字の「,」は、しっぽが薄くて形に残らず、前は「.」のままだった
        const int Width = 334, Height = 52;
        string data = ""
            + "H4sIABDnJWsC/+1aZ1RU1xb+nZUV35/XYyKDSUQTS+yI0vVJUdQkloUQUF7URFOeLCwYUYkag4kYUSKKShFFh5H2pAkIMtShBWeGDjNDn8I0pt3Cu3dGue3M"
            + "hJe43otr3e/fHu7Z+/v2KXeffZmcZMGCBQsWLFiwYMGCBQsW/1cgFnVf/wSKvkyef7+Axutiv+2E0JfJ8+8XFmXxpo9qTcjL5Pn3C9hQ9Y91lTroZfLsAKip"
            + "q0ND3g+IaayJj6Fx2GCdV0gnE+B204iRNM8WRb+oR0+cStiolhr8serm0WfrATV1NFTz+QKZZmK0kW9DTV0LeRR+ugk2BRQrzYCdCowL5kxn49gzXaE9BeZB"
            + "YR2f39Cnhm1P0G3QFEoP7heQZ9A8lL2Ow+E4+6T1WJno2q54YPbstem9JuIp5cOz4cdE8BR/02B2wJzZ2LC3/XkjNgWI9ItVczgcj58EXVm+HCucXRYHxohh"
            + "kmoUFn4Wli8zMYmB44I509k49kxXaE/B2PWPF3E4bmeq9LYn6DZjlvQDtT8tWF6snmKGouraeLdZTk5vzv/0tsSCoKg8L2rpLKdZf3PZc3vwOV8U6YzxfXtL"
            + "HbE+dG0J816bSXBBkfHmtIB5s6nZfOMPM1wiWijZRLpivuCKGfzAce1wZrBx7Jmq0J4Cs7zy0xVvOzm9u+nc0wmYaQNmSZTk8fqMFSVaghksSfouq/xJRdF5"
            + "d/98pQWF+xNiueVPSu8cXuRXZXjmBTFXrP8jJ7SR4K96fHn/kWxinyAW/la3L64VU3d67qHgsPN95B2Jov1xUSm1aoZmYFwwZyYbx56pCu0pkOedCAq9V1Vx"
            + "bY17Mj4ndJvx1lOLUvYt+OsM10c6UjZl6XdUOOnqdcsS2nQoPHA7cxxjrORynHnPYxv7093//M6uJmLNKAoT4+6RYhj6bi1eeL2bNodjcQe+f6ig/jZ4/eSV"
            + "IiyiRdo1pCHxAMUFc2ayceyZqhCsAEV7Tm2PSBifRLp2rDicK6fbzGyqay8FbUq8sGj1I9LaRI3DI7iF9MRGxHBHUdQ0gtuouXr1+2ky47Nzindyt/+S0EaC"
            + "v7Lk6repY4Tv0axTESd+NlBXi7k6wIcnMdIynB0fd0+JeYg/lFavIXiA4oI5M9k49kxVCFaAQC3b/DLazZPoaErkrjN9KM0GZTMxLEpU5bGmRAOoIwYTI4+l"
            + "Dk9515QH+GYNmWw7SxyzOzbKPVhA8B/LjT+dNkYw7j4Rca5wgurR2JvuEVBroK1XVUVyzMWW3tqM8NBkQjMoLpgziM10PNMVUhVA2nKfdXU4V0194oefihHd"
            + "Y5K9T8i8Y1nUMmG7vNANnM2+k5/EFUytaKglaWOYwGTNhHmk8EP/G8l+2xsI/gPXj33D1RMz27R13a0eWt7kvNg9Z3rpmrXNmQcPXD65ZM62i0+ZPMhxwZxB"
            + "bKbjma6QqsDQe2/tpnr8HaVruxUY0gr33yfZO5sQ4B0L0ea5riHtGmJXCkICrzVr8Myo2mr5RddORycN29adouDcjj0FWRu2kvhLL+0Nj87BqsNhfHfDxkqv"
            + "Zbdaa7ECs7nP+Py8ao8OP1+opEcySfJ2eu0KnrfkRIWOwowWF8wZzMaxZ7pCkAKdMHXjzmY8Z4a+u76bGkwdaSQ7qNoMvGPBGnA2EXmWiwt3FKsUYF359vdm"
            + "v7chplWH2rIiDvO/8Kg5M+Aj8tq8svXvM2ZiNVx6L4Tvk0LPRXEX1nA47/rHSp/fTcp8PbKkRoYqwyPXGa77uXW9KspapscFcwazceyZrhCkQCe6G7JfjO9n"
            + "iyJ7tXelriOTZHuVge9YkCZvFTObqHmAd2jxhmr8FmJTtWBrbFmHEl/p5qH8detL5J0ZfuTVIM+Ldp8zG6vh9qZ0TcCQOm+1S9SxlVjx/d6OPFsGTcNcL+ap"
            + "iUzIniRsWBmaxDjXKHFRe5zBbBx7pisEKdCL7kdEdtnuZPkr3MrUnVySvYpU7U4jm6PZK12iH8nxlW3bcRUPf/AMyFdhlYoKO/1Odxs60yn8zfJuQQ2/sui7"
            + "5atvtE/AmtzlM3dfLeLzs6NCP0scsJ5igtSvTvfQ14+h/eoqt58q2wYZq4ceF8wZzMaxZ7pCgAKD4YVlE5aL8k8t8S3SknggI/fmOl8QTcC61m++TKwwwt13"
            + "/Lc3Mw4PS43f/MhcBaLNWeoUWYy9iSdyD/ns+hlGUXTwxqkL9DoNhaW3ds8LaDLb71Ja4wr1YM6Q1h4bx55BCskK8pQmMW2nd/7ana7NORoYnCJQku8WqPnp"
            + "kZCYbOVEa+q+aLEFu4Q/2LiznSl+MDUy9FQ/ls3lyzJlmFeLJM1tbYUeRqHWkIBkoY7e56nY6HmJr7bfNrPF5Y2COWub7LFx7BmkkKzgpMQiTg8KId5C9aaO"
            + "2yTb3luImU2LvPH8rqDDUvqToynRh2/IVdwvvbbxGqpLM46v9LnZPE7fueqK+JBD3Yi+wM2Tj99mEWPx8uWFagjSlXm48uS0pWIazHQPaDY57Ojica8NgDij"
            + "6HCmPTaOPNtTSFLQC/Xe9t5Qa62Int4MwCqkvgySHWynQmJmU57zQ3RcWZcJpOqmcuCbNa++8vpszqyZf3rlNecP+PT7/9idmK9+lCLGJ57eNbZsFi1dimXT"
            + "IOGuDayk99bUNclfnu133NB1lM3uk/bYOPJsTyFJwQCs4C5b88RWrV/Zsredau8Ror+QTRTVt7erIVh8LPy7YgvRUdArxrGRqEV0NPREjmb4Sqgr3hl6zl8P"
            + "WUchZpW1vYB0fR0WmyPH7mHb/TPaMb6W/gzfoCo9rG1NDgxpoXMY5f5wMVsOPC8pcXljKKwSCeW2/UVkU3KZyobIpgPPsDiarPCZbooC7OQ3lK734Ukt2Osq"
            + "NWrf9zKqfV5i5+vJVDYRSHRgX4PWUOq/vmSc6NgoxA8rscio4sGCt+JFEybZ0wa8p1p6x7a3IIvowN46HaQo5+Pr28z3Xpwg1KEI1iMI/xHrLeh5MZ+c6YJR"
            + "dc2ljz4T0ydUmnA8hQ+sYKhxhROIrvLj4H/b+o5ENo1SKhvSbcKuZ0j3yI+sENfNUKDH7xphZwuMk3BXsFd8vYZu2/l6os5ZurIYv3dBuseenhVa3YNFcy+X"
            + "P7E2oRu7dWZ5TezxXIzv3SMLvXNVU+ceIsny3y62jfIo10GSq3H5fH5l8QXfzQ/xjo88L3bbP+9jFdKRzy+VqPATLjrkeA/jpnzj6xOpw6BNQ4sLwWruW28m"
            + "SQxUznQ20/FsGectJCnUI/YU5MRFxuZVPb7ht7loHGBPgn2/u7AAr54M/blbQtssWt6CV//iZO3tzvU5IoIMNZudMdPpjaXHi4aI3qqxPcU9UIBYR4W0Qkjn"
            + "1z5z8X62a2zpsLXGVzSc+WA+5sP7YD1WfKMdR7ZEXJbRo2vq4uZ7CyzArzqUuChEzuYUZzqb6Xi2qHnzCYVHO2CpHQVj/EivuU6zFh/IkEIAG1h56SrDI+r0"
            + "2HkzXnXz4DnsfKj6ZJULZyqbCCw6sBqznedsLtOSfBj7H35+WAij1lGSSVRyZedC7Kl3gkqfFyX6wqMrOJz3w5IU1m7h+X9dLFYw7ujDWe7LLpZU2nrJtW1E"
            + "tw6FqHFh0k4nONPZTMczrCcrPNoxUX0zEqxgNAn/xTul2wy2QWfyuEiswXkMXD+bWqVG4XGxoNrGAd/p+BlttatbVeTqDDYqOvC/2kZNokbZ01rqU7Cyux7T"
            + "IRzETz/UIOmUKS3Md40s5+iSN20LhbNwx0Up+d1AjouQ3kIEZzqb6XhGqAr1Q8ln08AKzAPCWvK3OLrtCMN3bzaOmv/bT56/bhRJtaJgPYfD1PwC/tdjmp4x"
            + "BYLfogAM08iQ1oz8b0aR7joWRfOzr8OU/fgCPm1P0/NvVcCCBQsWLFiwYMGCBQsWLFiwYMGCxS/gP5U6ISrYQwAA";
        byte[] light;
        using (var gz = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(data)), System.IO.Compression.CompressionMode.Decompress))
        using (var ms = new MemoryStream()) { gz.CopyTo(ms); light = ms.ToArray(); }
        Equal(Width * Height, light.Length);
        var pixels = new byte[Width * Height * 4];
        for (int i = 0; i < light.Length; i++) { pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = light[i]; pixels[i * 4 + 3] = 255; }
        var line = new List<ReadLayout.Piece>
        {
            new ReadLayout.Piece { Text = "1.234.567", X = 10, Y = 14, W = 119, H = 23 },
            new ReadLayout.Piece { Text = "と", X = 140, Y = 10, W = 16, H = 28 },
            new ReadLayout.Piece { Text = "3.14", X = 167, Y = 14, W = 52, H = 22 },
            new ReadLayout.Piece { Text = "と", X = 230, Y = 10, W = 16, H = 28 },
            new ReadLayout.Piece { Text = "2.500", X = 257, Y = 14, W = 68, H = 23 },
        };
        ReadFix.Dots(line, pixels, Width, Height);
        Equal("1,234,567 と 3.14 と 2,500", string.Join(" ", line.Select(p => p.Text)));

        // もっと小さい字（12px）の「.」は、ぼかしで線の1行下まで色が付く。これを「,」にしない
        string small = ""
            + "H4sIAFjtJWsC/+2Wa0xTZxzGvyxxY9GZETd1iK1MQUSy6WKYblmyi0znQjLdZAlTI4txM6JhiiKrAysBobSAXCwUQYhcplBQaEEq0tHTQksLpaUtIEKhpTda"
            + "6IXezm2np1zcpkt0X/aB58s55805v/d9/s97/ueg6LKWtaz/Ko0BRFEYtE1Mul4WgT2t1mAUFIGMRhg7FjdYURS0SXOLJl+WCdr6c+kW34n1boMTO+ZUS3Ue"
            + "t/rh1byppbsQt1Es0tihpRGPcUQIAD0KrWdxdZ7pAdkshKCoS81JS20VdQOdt48dv8MX9PAGGJVGZw+LIwOfYuobP91dLHcsjZiaLuwiEnfEM4yLs+iaY74D"
            + "5rB5Z7tbWMWxuyO2ENetWPHO5vD3BxXXcg3WuzRG/SMAEPQ/cSCoW6doTwtad7lrZnEOeLLk6HtEwpY9CeKF1c/ySas23LOBCKKvrZC2H9u5ZnXw5q1hxLde"
            + "WdXZVNLoNFzb927QRiJx2/5UFYzqqn89GXf456JOy5JPdWUhG+DVHImrktr8YxPULwLC2XYQBkfTSFKDjHWFzBZ28x7Qv/2hhN46YJaRv44M2UQghGyPl4CI"
            + "rvq3xF9IlFuPnmLqOwCsNob0E9ksEz7ikqdEvflhuw30mnknT8thFHzYZkFQxCQqqTmeo3ZKmDcYDwCA11V/MV3pgd260WE+NbVsiYnAbsssloaZSblaiWfp"
            + "0vCzDoXu67SCdnFZ3NkhFIWAJt4TFObUy0znKpSDZXnNMl+VEEtp4YgbxjMpuFS65H1B5tbCDB8TQUzNZeWXo2K4Vq+2LiXuksIoYVEuJlM598+eru2USIvP"
            + "xF4adOOGNEXXh/1M7fVnMQ3l5Pxmk29zK48ebmveu59rnZNcOXKSImzauyFw1crAjUGvB6wnNNcc/ODQNYXFYoMQaKwgf545eT2F8Xcm4laSz9X1YRl5NC0x"
            + "38v6Dnz5x8zEI0ri+XxRU/Tmbdu3R4SFRUaGh4YQA7bkcVn32vvsCDReVPAvTHii7fhPIhuWlbk2g3zbhDG7TNwWAYtMGzENSBQqlUqpVKkU8tWBYQfvKx7W"
            + "FtZpIfAxJUv1PCZokDfTk6hTvndRnp3GGvUMfL1PMMMHTENZ1EkUdoxhRJ+GNMmkOx3tPTpJCknm8CguJA08j2mtJx290KHGCm/ra6De0sPgUMxXYod1Zm44"
            + "mzblVdCjI8JCMYXvjL1T0zfM7/NqM0lcjVOZdF7ufSbTY+jNSzhBM+HvVGnijymsbm5p1K5CwSzkGcmmTrmAK9sCg4mYglbvrCkoqJMZwRlOXT3PNpaRMQoj"
            + "z2Iaf6cVVAvVXowJSg4TVr4RvImw/rUA4jf8OR9T6+6vz6axAEzMc4lVtKybEp3bNd7P4VtGsijjfsYCE3JNDz12IOBIZjJTgTtAQNmpjyNDQwh+Js+BMXM0"
            + "nkHeAxHehZy38yvpzDYWfwZy2c1ms4h09clfma5xVkKyErL1kjPH4fktZVf1dguArk6Gz7sZ9Az/g3mTL2pom/ZdQXpuSvo8cyL3Ir0DY9rlpVHR3aCBHR/P"
            + "7OEDAF+MrXp+Iyj2RwsdMIwxMe/Sxpw8ts97Y9L5qgqJgtVhxvefujM9d8L/wHh2YkG7eZ4pBMcYYa8GbcIS2PpZ8qC/2SEe4Sd7OqwgzpxyCTN3rN3oyyh4"
            + "7Z7yCqVWLLWBVrWIU1VcxDT4mfraIqbYOu9dBWnqD4SHEBeY+EJhrzzhlAjrde6hTMrUHPdy5Nt47sFrom6UT7itGLKX+hGB8DlT7fQz3fpJoxVczMhl6Bf4"
            + "jPm82xHE36vsQyoriLUsJTlDa2fnplLx3BvOnG5qxX37mCERsWI3/MJfTa+6sto0J2jhKvCiuNi1RrMXLzjmHRDIbDDyokwEdul0Hmh2embOXxOzfvkPZ1nL"
            + "Wtb/TX8CSVqnLsAPAAA=";
        Equal("1.24", Fix(small, 84, 48, new ReadLayout.Piece { Text = "1.24", X = 20, Y = 12, W = 44, H = 20 }));
    }

    /// <summary>明るさだけを gzip にした画像の上で、1かたまりを直す。</summary>
    private static string Fix(string data, int width, int height, ReadLayout.Piece piece)
    {
        byte[] light;
        using (var gz = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(data)), System.IO.Compression.CompressionMode.Decompress))
        using (var ms = new MemoryStream()) { gz.CopyTo(ms); light = ms.ToArray(); }
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < light.Length; i++) { pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = light[i]; pixels[i * 4 + 3] = 255; }
        var line = new List<ReadLayout.Piece> { piece };
        ReadFix.Dots(line, pixels, width, height);
        return line[0].Text;
    }

    public static void 高精度の読み取りに渡す行を切り分ける(string dir)
    {
        List<ReadLayout.Piece> Row(string text, double x, double y, double size) =>
            text.Select((c, i) => new ReadLayout.Piece { Text = c.ToString(), X = x + i * size, Y = y, W = size * 0.9, H = size }).ToList();
        string Show(List<List<ReadLayout.Piece>> lines) => string.Join("/", lines.Select(l => string.Concat(l.Select(p => p.Text))));
        // 途中で切れた行はつなぎ、離れた所や次の行、縦書きはつながない
        Equal("ちょっと待って", Show(FineParts.Join(new[] { Row("待って", 84, 11, 20), Row("ちょっと", 0, 10, 20) })));
        Equal("品名/価格", Show(FineParts.Join(new[] { Row("品名", 0, 10, 20), Row("価格", 200, 10, 20) })));
        Equal("一行目/二行目", Show(FineParts.Join(new[] { Row("一行目", 0, 10, 20), Row("二行目", 0, 40, 20) })));
        List<ReadLayout.Piece> column = "たてがき".Select((c, i) => new ReadLayout.Piece { Text = c.ToString(), X = 0, Y = i * 20, W = 18, H = 18 }).ToList();
        Equal("たてがき/よこ", Show(FineParts.Join(new[] { column, Row("よこ", 25, 20, 20) })));

        // 白い紙に、高さ20の四角を文字の代わりに並べる
        const int Width = 1400, Height = 60;
        byte[] Paper(params int[] marks)
        {
            var pixels = Enumerable.Repeat((byte)255, Width * Height * 4).ToArray();
            foreach (int x0 in marks)
                for (int y = 20; y < 40; y++) for (int x = x0; x < x0 + 18; x++) for (int c = 0; c < 3; c++) pixels[(y * Width + x) * 4 + c] = 0;
            return pixels;
        }
        string Boxes(List<ReadLayout.Piece> line, byte[] pixels) => string.Join(" ", FineParts.Split(line, pixels, Width, Height).Select(b => b.X0 + "-" + b.X1));
        Equal("94-164", Boxes(Row("よんもじ", 100, 20, 20).Take(3).ToList(), Paper(100, 120, 140)));
        // 見落とした隣の文字までは広げ、離れた物までは広げない
        Equal("74-183", Boxes(Row("よんもじ", 100, 20, 20).Take(3).ToList(), Paper(80, 100, 120, 140, 160)));
        Equal("94-164", Boxes(Row("よんもじ", 100, 20, 20).Take(3).ToList(), Paper(60, 100, 120, 140, 180)));
        List<FineParts.Box> cut = FineParts.Split(Row(new string('字', 50), 100, 20, 20), Paper(), Width, Height);
        Equal(3, cut.Count);
        True(cut[0].X0 == 94 && cut[2].X1 == 1104 && Math.Abs(cut[0].X1 - cut[1].X0) <= 1 && Math.Abs(cut[1].X1 - cut[2].X0) <= 1, "長い行を切っても、抜けも重なりもない");

        float[] data = FineParts.Scale(Paper(100), Width, new FineParts.Box { X0 = 100, X1 = 136, Y0 = 20, Y1 = 40 });
        Equal(3 * FineParts.High * FineParts.Wide, data.Length);
        Equal("-1 1", data[FineParts.Wide * 12 + 10] + " " + data[FineParts.Wide * 12 + 350]);
        FineParts.Split(Row("端", 0, 0, 60), Paper(), Width, Height).ForEach(b => FineParts.Scale(Paper(), Width, b));       // 画像の端でも止まらない
        FineParts.Split(Row("はし", Width - 40, 40, 20), Paper(), Width, Height).ForEach(b => FineParts.Scale(Paper(), Width, b));

        Equal("〒150-0002 東京都", FineParts.Finish("150-0002 東京都", "〒150-0002東京都", 0.9f));
        Equal("エラー(0x80070005)", FineParts.Finish("エラー(0×80070005)", "", 0.9f));
        Equal("1920×1080", FineParts.Finish("1920×1080", "", 0.9f));
        Equal("違うじゃん!", FineParts.Finish("違うじゃん!!!!!!", "", 0.2f));
        Equal("違うじゃん!!!!!!", FineParts.Finish("違うじゃん!!!!!!", "", 0.9f));
        Equal("Version 2.14.3 was released in March.", FineParts.Finish("Version 2.14.3 wasreleased in March.", "Version 2.14.3 was released in March.", 0.9f));
        Equal("Please restart your computer", FineParts.Finish("Please restart your computer", "Please restart yo computer", 0.9f));
        Equal("the lazy dog", FineParts.Finish("the lazy dog", "•le lazydog", 0.9f));
        Equal("Ctrl + Vで貼る", FineParts.Finish("Ctrl + Vで貼る", "Ct「1 + V で貼る", 0.9f));
        Equal("もとのまま", FineParts.Finish(" ", "もとのまま", 0));
        // 高精度で読んだ行に、Windows の読み取りに合わせた直しをしない
        ReadLayout.Piece One(bool fine) => new ReadLayout.Piece { Text = "A・B", X = 0, Y = 0, W = 60, H = 20, Fine = fine };
        Equal("A・B A.B", ReadLayout.Join(new[] { new[] { One(true) } }) + " " + ReadLayout.Join(new[] { new[] { One(false) } }));
    }

    public static void いつのことかをふだんの言葉で言う(string dir)
    {
        var now = new DateTime(2026, 12, 16, 14, 0, 0);
        Equal("さっき", ClipText.Ago(now.AddSeconds(-20), now));
        Equal("さっき", ClipText.Ago(now.AddSeconds(20), now));      // 時計が戻ったとき
        Equal("10分前に", ClipText.Ago(now.AddMinutes(-10), now));
        Equal("59分前に", ClipText.Ago(now.AddMinutes(-59.9), now));
        Equal("3時間前に", ClipText.Ago(now.AddHours(-3.5), now));
        Equal("きのう", ClipText.Ago(now.AddHours(-20), now));
        Equal("12月10日に", ClipText.Ago(new DateTime(2026, 12, 10), now));
        Equal("2025年12月31日に", ClipText.Ago(new DateTime(2025, 12, 31), now));
        Equal("30分前に", ClipText.Ago(new DateTime(2026, 12, 15, 23, 40, 0), new DateTime(2026, 12, 16, 0, 10, 0)));

        // 一覧の右端に出す、短い言い方
        Equal("今", ClipText.Short(now.AddSeconds(-20), now));
        Equal("今", ClipText.Short(now.AddSeconds(20), now));      // 時計が戻ったとき
        Equal("1分", ClipText.Short(now.AddSeconds(-61), now));
        Equal("59分", ClipText.Short(now.AddMinutes(-59.9), now));
        Equal("1時間", ClipText.Short(now.AddMinutes(-61), now));
        Equal("13時間", ClipText.Short(new DateTime(2026, 12, 16, 0, 30, 0), now));
        Equal("昨日", ClipText.Short(now.AddHours(-20), now));
        Equal("12/10", ClipText.Short(new DateTime(2026, 12, 10), now));
        Equal("1/3", ClipText.Short(new DateTime(2026, 1, 3), now));
        Equal("2025/12/31", ClipText.Short(new DateTime(2025, 12, 31), now));
        Equal("30分", ClipText.Short(new DateTime(2026, 12, 15, 23, 40, 0), new DateTime(2026, 12, 16, 0, 10, 0)));   // 日をまたいでも、1時間以内なら分
    }

    public static void 大きく表示する分を切り出す(string dir)
    {
        string[] none = new string[0];
        Equal("a\nb", ClipText.Part("\r\n  a\r\nb\r\n", none, 5, 100));
        Equal("1\n2\n3 …", ClipText.Part("1\n2\n3\n4", none, 3, 100));
        Equal("1\n2\n3", ClipText.Part("1\n2\n3\n\n", none, 3, 100));
        Equal("あいう", ClipText.Part("あいうえお", none, 3, 3));
        string lines = string.Join("\n", Enumerable.Range(1, 30).Select(i => i + "行目"));
        Equal("1行目\n2行目\n3行目 …", ClipText.Part(lines, ClipText.Terms("2行"), 3, 100));
        Equal("…20行目\n21行目 …", ClipText.Part(lines, ClipText.Terms("20"), 2, 100));
        Equal("", ClipText.Part("", none, 5, 100));
        Equal("", ClipText.Part("  \n ", none, 5, 100));
        // 改行のない長い文の後ろの方
        string part = ClipText.Part(new string('長', 5000) + "さがす" + new string('後', 50), ClipText.Terms("サガス"), 5, 200);
        True(part.StartsWith("…長") && part.Contains("さがす後"), part);
        for (int i = 1; i < 8; i++) ClipText.Part("😀😀😀さ😀", ClipText.Terms("さ"), 1, i);
    }

    public static void 行をつかんで動かすときの置き場所(string dir)
    {
        // 高さ50の行が5つ、0 から並ぶ
        (double, double)[] five = { (0, 50), (50, 50), (100, 50), (150, 50), (200, 50) };
        int At(int from, double top) => RowLift.DropIndex(from, 0, five, top, top + 50);
        Equal(1, At(1, 50));                // 動かしていない
        Equal(1, At(1, 74));                // 下の行の真ん中までは、そのまま
        Equal(3, At(1, 76));                // 越えたら、2 の後ろ
        Equal(5, At(1, 200));               // 一番下
        Equal(1, At(1, 26));
        Equal(0, At(1, 24));                // 0 の真ん中を越えたら、その前
        Equal(0, At(4, 0));
        Equal(5, At(0, 200));

        // 高さの違う行。背の高い行（100〜300）は、その真ん中を越えたら入れ替わる
        (double, double)[] tall = { (0, 50), (50, 50), (100, 200) };
        Equal(1, RowLift.DropIndex(1, 0, tall, 149, 199));
        Equal(3, RowLift.DropIndex(1, 0, tall, 151, 201));

        // つかんだ行がスクロールで見えなくなり、部品のある行が 10〜14 だけのとき
        Equal(10, RowLift.DropIndex(2, 10, five, -40, 10));
        Equal(12, RowLift.DropIndex(2, 10, five, 30, 80));
        Equal(15, RowLift.DropIndex(2, 10, five, 200, 250));
        Equal(15, RowLift.DropIndex(20, 10, five, 240, 290));
        Equal(12, RowLift.DropIndex(20, 10, five, 80, 130));
        Equal(10, RowLift.DropIndex(20, 10, five, 0, 50));

        // よける量。1 を 3 の後ろへ（置く場所 4）動かすと、2 と 3 が上へ詰める
        Equal("0 0 -50 -50 0", string.Join(" ", Enumerable.Range(0, 5).Select(i => RowLift.Shift(i, 1, 4, 50))));
        Equal("0 50 50 0 0", string.Join(" ", Enumerable.Range(0, 5).Select(i => RowLift.Shift(i, 3, 1, 50))));
        Equal("0 0 0 0 0", string.Join(" ", Enumerable.Range(0, 5).Select(i => RowLift.Shift(i, 2, 2, 50))));
        Equal("0 0 0 0 0", string.Join(" ", Enumerable.Range(0, 5).Select(i => RowLift.Shift(i, 2, 3, 50))));
    }

    public static void ポインターの設定が標準かを見分ける(string dir)
    {
        True(PointerLook.IsStandard(null, null), "設定なし");
        True(PointerLook.IsStandard(32, ""), "空");
        True(PointerLook.IsStandard(32, @"C:\Windows\cursors\aero_arrow.cur"), "標準");
        True(PointerLook.IsStandard(32, @"%SystemRoot%\cursors\AERO_ARROW.CUR"), "大文字");
        True(!PointerLook.IsStandard(48, @"C:\Windows\cursors\aero_arrow.cur"), "大きくしている");
        True(!PointerLook.IsStandard(32, @"C:\Users\a\AppData\Local\Microsoft\Windows\Cursors\arrow_eoa.cur"), "色を変えている");
        True(!PointerLook.IsStandard(32, @"C:\Windows\cursors\aero_arrow_xl.cur"), "特大の配色");
        True(!PointerLook.IsStandard(32, @"C:\Windows\cursors\arrow_r.cur"), "黒の配色");
    }

    public static void 画像を直すときの座標(string dir)
    {
        string At(Spot p) => Math.Round(p.X, 3) + "," + Math.Round(p.Y, 3);
        string In(Frame? f) => f is Frame r ? r.Left + "," + r.Top + "-" + r.Right + "," + r.Bottom : "全体";
        var e = new ImageEdit(400, 300);
        True(!e.Changed, "はじめは、変えていない");
        Equal("400x300", e.OutWidth + "x" + e.OutHeight);

        // 左上に近い点が、回すと右上、右下、左下へ
        var p = new Spot(10, 20);
        var seen = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            Equal("10,20", At(e.FromTurned(e.ToTurned(p))));
            seen.Add(At(e.ToTurned(p)));
            e.Rotate(90);
        }
        Equal("10,20 280,10 390,280 20,390", string.Join(" ", seen));
        True(!e.Changed, "4回まわしたら、変えていないのと同じ");
        e.Rotate(-90);
        Equal(270, e.Turn);
        Equal("300x400", e.OutWidth + "x" + e.OutHeight);
        e.Rotate(90);

        // 切り抜き。点の境目にそろえ、画像からはみ出さない
        e.SetCrop(new Frame(new Spot(300.4, 250.2), new Spot(99.6, -5)));
        Equal("100,0-300,250", In(e.Crop));
        Equal("200x250", e.OutWidth + "x" + e.OutHeight);
        e.Rotate(90);
        Equal("250x200", e.OutWidth + "x" + e.OutHeight);
        Equal("50,100-300,300", In(e.TurnedCrop));
        for (int i = 0; i < 40; i++) e.Rotate(90);
        Equal("100,0-300,250", In(e.Crop));
        e.Rotate(-90);
        e.SetShrink(0.5);
        Equal("100x125", e.OutWidth + "x" + e.OutHeight);
        e.SetCrop(new Frame(0, 0, 100, 100));
        Equal("50x50", e.OutWidth + "x" + e.OutHeight);      // 枠を変えても、割合はそのまま
        e.SetShrink(1);
        e.SetCrop(new Frame(0, 0, 400, 300));
        Equal("全体", In(e.Crop));
        True(!e.Changed, "全体を選び直したら、変えていない");
        e.SetCrop(new Frame(400, 300, 400, 300));
        Equal("399,299-400,300", In(e.Crop));           // 必ず1点は残す
        e.SetCrop(null);
        var mark = new Mark { Kind = MarkTool.Arrow, A = p, B = new Spot(100, 100) };
        e.Marks.Add(mark);
        True(e.Changed, "描いた");
        e.Marks.Remove(mark);
        True(!e.Changed, "描いて消した");
        e.SetShrink(3);
        Equal(400, e.OutWidth);     // 元より大きくしない
        e.SetShrink(0);
        Equal(1, e.OutWidth);

        // 幅を打ったとき、打ったとおりになる
        foreach (int w in new[] { 1, 7, 333, 1919 })
        {
            var wide = new ImageEdit(1920, 1080);
            wide.SetShrink(w / 1920.0);
            Equal(w, wide.OutWidth);
        }

        // 太さの基準。小さい画像は 1、大きい画像は見える割合に合わせる
        Equal(1.0, new ImageEdit(400, 300).Unit);
        Equal("2.892", new ImageEdit(1920, 1080).Unit.ToString("0.000"));
        Equal("5.134", new ImageEdit(1080, 1920).Unit.ToString("0.000"));

        Equal(5.0, ImageEdit.Distance(new Spot(5, 5), new Spot(0, 0), new Spot(10, 0)));
        Equal(5.0, ImageEdit.Distance(new Spot(13, 4), new Spot(0, 0), new Spot(10, 0)));
        Equal("5,-3", At(ImageEdit.KeepInside(new Frame(10, 3, 95, 50), 40, -40, 100, 100)));

        // 矢印は、先から根元まで同じ太さ
        Spot[] arrow = ImageEdit.ArrowShape(new Spot(0, 0), new Spot(100, 0), 4);
        Equal("0,0 42,21 42,4 100,4 100,-4 42,-4 42,-21", string.Join(" ", arrow.Select(At)));
    }

    public static void 画像を直すときの取り消しとやり直し(string dir)
    {
        var e = new ImageEdit(400, 300);
        string Now() => e.Turn + " " + e.OutWidth + "x" + e.OutHeight + " " + string.Join(",", e.Marks.Select(m => m.Color + "@" + m.A.X));
        True(!e.CanUndo && !e.CanRedo && !e.Undo() && !e.Redo(), "はじめは、戻すものがない");
        e.Commit();
        True(!e.CanUndo, "変えていなければ、区切っても増えない");

        var mark = new Mark { Kind = MarkTool.Box, A = new Spot(10, 10), B = new Spot(50, 50) };
        e.Marks.Add(mark);
        e.Commit();
        mark.A = new Spot(20, 10);          // 動かす
        e.Commit();
        mark.Color = MarkColor.White;       // 色を変える
        e.Commit();
        e.Rotate(90);
        e.Commit();
        e.SetCrop(new Frame(0, 0, 200, 300));
        e.Commit();
        e.SetShrink(0.5);
        e.Commit();
        e.Marks.Clear();                    // 消す
        e.Commit();

        string[] steps = { "90 150x100 ", "90 150x100 White@20", "90 300x200 White@20", "90 300x400 White@20", "0 400x300 White@20", "0 400x300 Red@20", "0 400x300 Red@10", "0 400x300 " };
        Equal(steps[0], Now());
        for (int i = 1; i < steps.Length; i++) { True(e.Undo(), "戻せる " + i); Equal(steps[i], Now()); }
        True(!e.CanUndo && !e.Undo(), "全部戻した");
        True(!e.Changed, "全部戻したら、変えていないのと同じ");
        for (int i = steps.Length - 2; i >= 0; i--) { True(e.Redo(), "やり直せる " + i); Equal(steps[i], Now()); }
        True(!e.CanRedo, "全部やり直した");

        // 戻してから別のことをしたら、やり直しはなくなる。控えは、後から動かしても変わらない
        e.Undo();
        e.Marks[0].A = new Spot(99, 0);
        e.Commit();
        True(!e.CanRedo, "やり直しはなくなる");
        e.Undo();
        Equal("90 150x100 White@20", Now());

        // 区切っていない分（打っている途中の数字）も、1回と数えて戻す
        e.SetShrink(0.25);
        True(e.CanUndo && !e.CanRedo, "区切っていない分がある");
        e.Undo();
        Equal("90 150x100 White@20", Now());
        e.Redo();
        Equal("90 75x50 White@20", Now());
    }

    public static void 画像を直す間だけパネルを広げる(string dir)
    {
        string At(Box b) => b.Left + "," + b.Top + " " + b.Width + "x" + b.Height;
        var screen = new Box(0, 0, 1920, 1040);
        var panel = new Box(800, 300, 1240, 770);
        Equal("670,240 700x590", At(Placement.Widen(panel, screen, 1, false)));          // 真ん中を中心に
        Equal("0,0 700x590", At(Placement.Widen(new Box(0, 0, 440, 470), screen, 1, false)));      // 左上の端で止まる
        Equal("1220,450 700x590", At(Placement.Widen(new Box(1480, 570, 1920, 1040), screen, 1, false)));
        Equal("600,181 840x708", At(Placement.Widen(panel, screen, 1, true)));           // 文字を大きく
        // 隣の画面（左が 1920 から）では、その画面の中に収まる
        Equal("1920,240 700x590", At(Placement.Widen(new Box(1930, 300, 2370, 770), new Box(1920, 0, 3840, 1040), 1, false)));
        // 小さい画面の 150%。95% まで。ただし、今より狭くはしない
        Equal("105,8 1050x705", At(Placement.Widen(new Box(300, 8, 960, 713), new Box(0, 0, 1366, 728), 1.5, false)));
        // 縮めるときも、真ん中を中心に
        Equal("800,300 440x470", At(Placement.Around(new Box(670, 240, 1370, 830), 440, 470, screen)));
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
