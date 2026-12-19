using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Coppe.Core
{
    /// <summary>
    /// 読み取った1行を、文字の大きさや場所と、元の画像に照らして直す。
    /// Windows の読み取りは、小さい「っ」「ゃ」を大きく読み、小数点を落としたり違う所に付けたりすることが多いため。
    /// </summary>
    public static class ReadFix
    {
        private const string Large = "つやゆよツヤユヨアイウエオ", Small = "っゃゅょッャュョァィゥェォ";
        private const string BeforeYa = "きぎしじちぢにひびぴみりキギシジチヂニヒビピミリテデフヴ";
        private const string BeforeVowel = "フヴウクグテデトドシジチツスズイキファヴェ";
        private const string AfterTsu = "かきくけこがぎぐげごさしすせそざじずぜぞただちぢつづてでとどぱぴぷぺぽばびぶべぼ"
            + "カキクケコガギグゲゴサシスセソザジズゼゾタダチヂツヅテデトドパピプペポバビブベボフハ";

        /// <summary>1行分を直す。場所は、読み取りに使った画像 pixels（BGRA）の中のもの。</summary>
        public static void Fix(List<ReadLayout.Piece> line, byte[] pixels, int width, int height)
        {
            if (line.Count == 0 || line.Max(p => p.Bottom) - line.Min(p => p.Y) > line.Max(p => p.Right) - line.Min(p => p.X)) return;     // 縦書き
            Dots(line, pixels, width, height);
            SmallKana(line);
        }

        /// <summary>「っ」「ゃ」などの大小を、まわりの文字と比べた大きさと、上の端の低さで直す。</summary>
        public static void SmallKana(List<ReadLayout.Piece> line)
        {
            bool IsWide(ReadLayout.Piece p) => p.Text.Length == 1 && p.Text[0] >= 'ぁ';
            List<double> sizes = line.Where(IsWide).Select(p => Math.Max(p.W, p.H)).OrderBy(v => v).ToList();
            if (sizes.Count < 3) return;
            double size = sizes[sizes.Count * 3 / 4];
            for (int i = 0; i < line.Count; i++)
            {
                ReadLayout.Piece p = line[i];
                if (!IsWide(p)) continue;
                // 写真などで行が少し傾いていてもよいように、上の端は左右2文字ずつとだけ比べる
                double top = line.Skip(i - 2).Take(i < 2 ? i + 3 : 5).Where(IsWide).Min(q => q.Y);
                double smaller = 1 - Math.Max(p.W, p.H) / size, sign = smaller + (p.Y - top) / size;
                // 「つ」は平たくて、大きい字でも上の端が低い。逆に「っ」と読まれることも多い
                if (p.Text == "っ" && sign < 0.4) p.Text = "つ";
                int kind = Large.IndexOf(p.Text[0]);
                if (kind < 0 || i == 0) { line[i] = p; continue; }
                char before = line[i - 1].Text.Last(), after = i + 1 < line.Count ? line[i + 1].Text[0] : '\0';
                bool possible = kind == 0 || kind == 4 ? AfterTsu.IndexOf(after) >= 0 : (kind < 8 ? BeforeYa : BeforeVowel).IndexOf(before) >= 0;
                if (possible && smaller >= 0.1 && sign >= (kind == 0 ? 0.42 : kind < 8 ? 0.3 : 0.35)) p.Text = Small[kind].ToString();
                line[i] = p;
            }
        }

        /// <summary>数字の並びを、画像の中の点の場所に合わせて直す。pixels は BGRA。</summary>
        public static void Dots(List<ReadLayout.Piece> line, byte[] pixels, int width, int height)
        {
            for (int i = 0; i < line.Count; i++)
            {
                if (!Regex.IsMatch(line[i].Text, "^[0-9.,]*[0-9][0-9.,]*[A-Za-z]*$")) continue;
                // 点が落ちると、前後の数字が別々に読まれていることがある
                int last = i;
                while (last + 1 < line.Count && Regex.IsMatch(line[last].Text, "^[0-9.,]+$") && Regex.IsMatch(line[last + 1].Text, "^[0-9.,]+[A-Za-z]*$")
                    && line[last + 1].X - line[last].Right < line[i].H * 0.6) last++;
                string right;
                for (int cut; ; last = cut)
                {
                    right = Place(line.GetRange(i, last - i + 1), pixels, width, height, out List<int> dots);
                    // つなぐのは、間に点があるときだけ。「3 4.5」のように空けて書いた数はつながない
                    cut = i;
                    for (int digits = 0; cut < last; cut++)
                        if (dots == null || !dots.Contains(digits += line[cut].Text.Count(char.IsLetterOrDigit))) break;
                    if (cut == last) break;
                }
                if (right == null) continue;
                ReadLayout.Piece all = line[i];
                all.Text = right;
                all.Y = line.Skip(i).Take(last - i + 1).Min(p => p.Y);
                all.H = line.Skip(i).Take(last - i + 1).Max(p => p.Bottom) - all.Y;
                all.W = line[last].Right - all.X;
                line[i] = all;
                line.RemoveRange(i + 1, last - i);
            }
        }

        private sealed class Mark
        {
            public int Left, Right, Top, Bottom;
            public int Height => Bottom - Top + 1;
        }

        /// <summary>画像の中の文字の形を左から数え、点を正しい所に入れる。dots は、何文字目の後に点があるか。数が合わないときは null。</summary>
        private static string Place(List<ReadLayout.Piece> pieces, byte[] pixels, int width, int height, out List<int> dots)
        {
            dots = null;
            string text = string.Concat(pieces.Select(p => p.Text)), letters = Regex.Replace(text, "[.,]", "");
            double from = pieces.Min(p => p.Y), to = pieces.Max(p => p.Bottom);
            int left = Math.Max(0, (int)pieces[0].X - 2), right = Math.Min(width - 1, (int)pieces.Last().Right + 2);
            int top = Math.Max(0, (int)from), bottom = Math.Min(height - 1, (int)(to + (to - from) * 0.2));
            List<Mark> marks = FindMarks(pixels, width, left, top, right, bottom, out Func<int, int, double> ink);
            if (marks.Count == 0) return null;

            int full = marks.Max(m => m.Height);
            List<Mark> tall = marks.Where(m => m.Height > full * 0.6).OrderBy(m => m.Left).ToList();
            if (tall.Count != letters.Length) return null;
            int line = tall.Select(m => m.Bottom).OrderBy(v => v).ElementAt(tall.Count / 2);

            var old = new Dictionary<int, char>();
            for (int i = 0, n = 0; i < text.Length; i++)
                if (text[i] == '.' || text[i] == ',') old[n] = text[i]; else n++;
            var found = new Dictionary<int, char>();
            foreach (Mark m in marks.Where(m => m.Height <= full * 0.4 && m.Top >= line - full * 0.35 && m.Right - m.Left < full * 0.45))
            {
                int at = tall.Count(t => t.Left + t.Right < m.Left + m.Right);
                if (at == 0 || at == letters.Length || !char.IsDigit(letters[at - 1]) || !char.IsDigit(letters[at])) continue;
                // 「,」は、数字の下の線より下まで伸びる。小さい字では、伸びた所が薄くて形には残らないので、濃さでも見る
                found[at] = m.Bottom > line + full * 0.12 || Tail(m, line, full, ink) ? ',' : old.TryGetValue(at, out char was) ? was : '.';
            }
            dots = found.Keys.ToList();
            return string.Concat(letters.Select((c, i) => found.TryGetValue(i, out char dot) ? dot + c.ToString() : c.ToString()));
        }

        /// <summary>小さな点の、数字の下の線より下に、はっきり濃い所があるか（「,」のしっぽ）。「.」はほぼない。</summary>
        private static bool Tail(Mark m, int line, int full, Func<int, int, double> ink)
        {
            double above = 0, below = 0;
            for (int x = m.Left - 1; x <= m.Right + 1; x++)
            {
                for (int y = m.Top; y <= line; y++) above += ink(x, y);
                for (int y = line + 1; y <= line + Math.Max(1, (int)(full * 0.3)); y++) below += ink(x, y);
            }
            return above > 0 && below > above * 0.2;
        }

        /// <summary>つながっている線のかたまりを集める。紙と字の、どちらが暗くてもよい。ink は、その場所の字の濃さ（0〜1）。</summary>
        private static List<Mark> FindMarks(byte[] pixels, int width, int left, int top, int right, int bottom, out Func<int, int, double> ink)
        {
            var marks = new List<Mark>();
            ink = (x, y) => 0;
            int w = right - left + 1, h = bottom - top + 1;
            if (w < 4 || h < 6) return marks;
            var light = new int[w * h];
            var count = new int[256];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int at = ((y + top) * width + x + left) * 4;
                    count[light[y * w + x] = (pixels[at] * 29 + pixels[at + 1] * 150 + pixels[at + 2] * 77) >> 8]++;
                }
            int low = 0, high = 255;
            for (int sum = count[0]; sum < w * h / 100; sum += count[++low]) { }
            for (int sum = count[255]; sum < w * h / 100; sum += count[--high]) { }
            if (high - low < 40) return marks;       // 薄すぎて見分けられない
            int middle = (low + high) / 2;
            bool darkPaper = count.Take(middle + 1).Sum() > w * h / 2;
            int lo = low, hi = high;
            ink = (x, y) => x < 0 || y < 0 || x >= w || y >= h ? 0 : Math.Max(0, Math.Min(1, (darkPaper ? light[y * w + x] - lo : hi - light[y * w + x]) / (double)(hi - lo)));

            bool[] isInk = light.Select(v => v > middle == darkPaper).ToArray();
            var next = new Stack<int>();
            for (int start = 0; start < isInk.Length; start++)
            {
                if (!isInk[start]) continue;
                var mark = new Mark { Left = w, Top = h };
                isInk[start] = false;
                for (next.Push(start); next.Count > 0;)
                {
                    int at = next.Pop(), x = at % w, y = at / w;
                    mark.Left = Math.Min(mark.Left, x);
                    mark.Right = Math.Max(mark.Right, x);
                    mark.Top = Math.Min(mark.Top, y);
                    mark.Bottom = Math.Max(mark.Bottom, y);
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                        for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                            if (isInk[ny * w + nx]) { isInk[ny * w + nx] = false; next.Push(ny * w + nx); }
                }
                marks.Add(mark);
            }
            return marks;
        }
    }
}
