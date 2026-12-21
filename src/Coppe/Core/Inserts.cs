using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Coppe.Core
{
    /// <summary>
    /// 登録したものの差し込み。{今日:月日} のように書いた所を、貼るときに、その時の中身に置き換える。
    /// 聞かずに決まるものだけを扱う。聞くもの（宛名など）は {{宛名}} の穴埋め（Blanks）。
    /// 日本語入力のまま打てるよう、全角の ｛ ｝ と ： も同じに扱う。
    /// </summary>
    public static class Inserts
    {
        public const string Today = "今日";
        public const string Time = "時刻";
        public const string Copied = "コピー中";
        public const string Cursor = "カーソル";

        /// <summary>貼った後のカーソルを戻すのは、この文字数まで。長い文で、キーを延々と送らないように。</summary>
        public const int MaxCursorBack = 400;

        // {{今日}} は穴埋めなので、二重のかっこの中は差し込みにしない
        private static readonly Regex Pattern = new Regex(
            @"(?<![{｛])[{｛](今日|時刻|コピー中|カーソル)(?:[:：]([^{}｛｝\r\n]{1,12}))?[}｝](?![}｝])",
            RegexOptions.CultureInvariant);

        /// <summary>日付の書き方。書き方の名前と、選ぶときに見せる見本の作り方。</summary>
        public static readonly string[] DayFormats = { "月日", "月日（曜）", "年月日", "年/月/日", "和暦" };

        public static bool Has(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (Match m in Pattern.Matches(text))
                if (Value(m, DateTime.Now, "") != null) return true;
            return false;
        }

        /// <summary>差し込みの文字。書き方を付けると {今日:月日} のようになる。</summary>
        public static string Token(string name, string format = null)
        {
            return "{" + name + (string.IsNullOrEmpty(format) ? "" : ":" + format) + "}";
        }

        /// <summary>
        /// 差し込みを置き換える。copied は今コピーしているもの（なければ空）。
        /// cursorBack は、貼った後に ← を何回押せば {カーソル} の所に戻るか。カーソルがなければ 0。
        /// {カーソル} が2つ以上あれば、最初のものを使い、残りは消す。
        /// </summary>
        public static string Fill(string text, DateTime now, string copied, out int cursorBack)
        {
            cursorBack = 0;
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var result = new StringBuilder();
            int start = 0, cursorAt = -1;
            foreach (Match m in Pattern.Matches(text))
            {
                string value = Value(m, now, copied ?? "");
                if (value == null) continue;        // 知らない書き方は、打ち間違いに気づけるよう、そのまま残す
                result.Append(text, start, m.Index - start);
                if (m.Groups[1].Value == Cursor) { if (cursorAt < 0) cursorAt = result.Length; }
                else result.Append(value);
                start = m.Index + m.Length;
            }
            result.Append(text, start, text.Length - start);
            string filled = result.ToString();
            if (cursorAt >= 0) cursorBack = KeyPresses(filled.Substring(cursorAt));
            return filled;
        }

        /// <summary>見せるための一切れ。差し込みの所は Insert が true で、Text はその時の中身。</summary>
        public sealed class Piece
        {
            public string Text;
            public bool Insert;
            /// <summary>{コピー中} で、コピーしているものがないとき。</summary>
            public bool Missing;
        }

        /// <summary>{コピー中} を見せるときの長さの上限。長い文をコピーしていても、画面が埋まらないように。</summary>
        public const int PreviewLength = 200;

        /// <summary>
        /// 入力して貼る画面で見せるために、文を差し込みの所とそれ以外に分ける。差し込みの所は、その時の中身にする。
        /// {カーソル} は見せない。{コピー中} が空なら「（コピーなし）」。知らない書き方は、そのままの文字。
        /// </summary>
        public static List<Piece> Preview(string text, DateTime now, string copied)
        {
            var pieces = new List<Piece>();
            if (string.IsNullOrEmpty(text)) return pieces;
            int start = 0;
            void Plain(int end) { if (end > start) pieces.Add(new Piece { Text = text.Substring(start, end - start) }); }
            foreach (Match m in Pattern.Matches(text))
            {
                string value = Value(m, now, copied ?? "");
                if (value == null) continue;
                Plain(m.Index);
                start = m.Index + m.Length;
                if (m.Groups[1].Value == Cursor) continue;
                bool missing = m.Groups[1].Value == Copied && value.Length == 0;
                if (missing) value = "（コピーなし）";
                else if (value.Length > PreviewLength) value = ClipText.Head(value, PreviewLength) + "…";     // 絵文字を半分に切らない
                pieces.Add(new Piece { Text = value, Insert = true, Missing = missing });
            }
            Plain(text.Length);
            return pieces;
        }

        /// <summary>
        /// 文字カーソルを、この文字の並びの頭まで戻すのに ← を何回押すか。
        /// 改行（\r\n）は1回、絵文字のような2つで1文字のものも1回。
        /// </summary>
        public static int KeyPresses(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 0;
            TextElementEnumerator e = StringInfo.GetTextElementEnumerator(text.Replace("\r\n", "\n"));
            while (e.MoveNext()) count++;
            return count;
        }

        /// <summary>日付を書き方に合わせて書く。知らない書き方なら null。</summary>
        public static string Day(DateTime d, string format)
        {
            string week = "日月火水木金土"[(int)d.DayOfWeek].ToString();
            switch ((format ?? "月日").Replace('(', '（').Replace(')', '）'))
            {
                case "": case "月日": return d.Month + "月" + d.Day + "日";
                case "月日（曜）": return d.Month + "月" + d.Day + "日（" + week + "）";
                case "年月日": return d.Year + "年" + d.Month + "月" + d.Day + "日";
                case "年/月/日": return d.Year + "/" + d.Month + "/" + d.Day;
                case "和暦": return Era(d) + d.Month + "月" + d.Day + "日";
                default: return null;
            }
        }

        /// <summary>和暦の年。令和元年のように、1年目は「元年」。</summary>
        public static string Era(DateTime d)
        {
            string name;
            int year;
            if (d >= new DateTime(2019, 5, 1)) { name = "令和"; year = d.Year - 2018; }
            else if (d >= new DateTime(1989, 1, 8)) { name = "平成"; year = d.Year - 1988; }
            else { name = "昭和"; year = d.Year - 1925; }
            return name + (year == 1 ? "元" : year.ToString(CultureInfo.InvariantCulture)) + "年";
        }

        private static string Value(Match m, DateTime now, string copied)
        {
            string name = m.Groups[1].Value;
            string format = m.Groups[2].Success ? m.Groups[2].Value.Trim() : null;
            switch (name)
            {
                case Today: return Day(now, format);
                case Time: return format == null ? now.ToString("H:mm", CultureInfo.InvariantCulture) : null;
                case Copied: return format == null ? copied : null;
                case Cursor: return format == null ? "" : null;
                default: return null;
            }
        }
    }
}
