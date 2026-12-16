using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Koppe.Core
{
    /// <summary>画像から読み取った文字を、見た目の並びどおりの文章にする。</summary>
    public static class ReadLayout
    {
        /// <summary>読み取った1かたまりの文字と、その場所。日本語はほぼ1文字ずつ、英語は1語ずつになる。</summary>
        public struct Piece
        {
            public string Text;
            public double X, Y, W, H;
            /// <summary>高精度の読み取りで読んだもの。Windows の読み取りに合わせた直しは、しない。</summary>
            public bool Fine;
            public double Right => X + W;
            public double Bottom => Y + H;
        }

        private sealed class Line
        {
            public List<Piece> Pieces;
            public double Top, Bottom, Left, Right;
            public double Height => Bottom - Top;
            // 「一」だけの行などもあるので、3文字以上のときだけ縦書きとみなす
            public bool Vertical => Pieces.Count >= 3 && Height > (Right - Left) * 2;
        }

        /// <summary>読み取った行を、上から順につなぐ。離れた所にある文字も、高さが重なれば1行にまとめる。</summary>
        public static string Join(IEnumerable<IEnumerable<Piece>> lines)
        {
            List<Line> all = lines.Select(l => l.Where(p => !string.IsNullOrEmpty(p.Text)).ToList()).Where(l => l.Count > 0).Select(l => new Line
            {
                Pieces = l,
                Top = l.Min(p => p.Y), Bottom = l.Max(p => p.Bottom),
                Left = l.Min(p => p.X), Right = l.Max(p => p.Right),
            }).ToList();

            // 縦書きは右の行から順に読む
            if (all.Count(l => l.Vertical) * 2 > all.Count)
                return string.Join("\r\n", all.OrderByDescending(l => l.Right).Select(l => Tidy(string.Concat(l.Pieces.Select(p => p.Text)))));

            var rows = new List<List<Line>>();
            foreach (Line line in all.OrderBy(l => l.Top + l.Bottom))
            {
                List<Line> row = rows.LastOrDefault();
                if (row != null && SameRow(row[0], line) && row.All(l => l.Right <= line.Left || line.Right <= l.Left)) row.Add(line);
                else rows.Add(new List<Line> { line });
            }
            return string.Join("\r\n", rows.Select(row => string.Join(" ", row.OrderBy(l => l.Left).Select(l => l.Pieces[0].Fine ? Text(l) : Tidy(Text(l))))));
        }

        private static bool SameRow(Line a, Line b)
        {
            return Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > Math.Min(a.Height, b.Height) * 0.5;
        }

        /// <summary>1行分をつなぐ。英数字どうしの間が空いているときだけ、空白を入れる。</summary>
        private static string Text(Line line)
        {
            var sb = new StringBuilder();
            Piece last = default(Piece);
            foreach (Piece piece in line.Pieces)
            {
                if (sb.Length > 0 && IsNarrow(sb[sb.Length - 1]) && IsNarrow(piece.Text[0]))
                {
                    // 「1」のような細い数字や記号のまわりは、空白がなくても広く空く
                    bool word = IsLetter(sb[sb.Length - 1]) && IsLetter(piece.Text[0]);
                    if (piece.X - last.Right > line.Height * (word ? 0.16 : 0.3)) sb.Append(' ');
                }
                sb.Append(piece.Text);
                last = piece;
            }
            return sb.ToString();
        }

        /// <summary>日本語の読み取りで、決まって起きる間違いを直す。</summary>
        public static string Tidy(string line)
        {
            // 英語の中の r が「 になる。閉じる 」 がある行は、本当のかぎかっこかもしれないので触らない
            if (line.IndexOf('」') < 0) line = Regex.Replace(line, "(?<=[A-Za-z])「+|「+(?=[a-z])", m => new string('r', m.Length));
            line = Regex.Replace(line, "(?<=[0-9])[′'](?=[0-9]{3}(?![0-9]))", ",");
            line = Regex.Replace(line, "(?<=[0-9])ー(?=[0-9])", "-");
            line = Regex.Replace(line, "(?<=[A-Za-z0-9])・(?=[A-Za-z0-9])", ".");
            line = Regex.Replace(line, "(?<=[ぁ-ん])リ(?=[ぁ-ん])", "り");
            line = Regex.Replace(line, @"\b0X(?=[0-9A-F]{2})", "0x");
            // C:\ で始まる場所の \ が % になる
            return Regex.Replace(line, @"\b[A-Z]:%\S*", m => m.Value.Replace('%', '\\'));
        }

        private static bool IsLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        private static bool IsNarrow(char c) => c > ' ' && c < '⺀' && c != '…' && c != '―';
    }
}
