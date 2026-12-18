using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Coppe.Core
{
    /// <summary>高精度の読み取りに渡すために、1行の画像を切り分けて大きさをそろえる。</summary>
    public static class FineParts
    {
        public const int High = 24, Wide = 384;

        public struct Box
        {
            public int X0, Y0, X1, Y1;       // X1 と Y1 は含まない
        }

        /// <summary>Windows が途中で切った行をつなぐ。離れた所にある文字は、別の行のままにする。</summary>
        public static List<List<ReadLayout.Piece>> Join(IEnumerable<List<ReadLayout.Piece>> lines)
        {
            var result = new List<List<ReadLayout.Piece>>();
            foreach (List<ReadLayout.Piece> line in lines.Where(l => l.Count > 0).OrderBy(l => l.Min(p => p.X)))
            {
                double left = line.Min(p => p.X), top = line.Min(p => p.Y), bottom = line.Max(p => p.Bottom);
                List<ReadLayout.Piece> before = IsVertical(line) ? null : result.LastOrDefault(l =>
                {
                    double up = l.Min(p => p.Y), down = l.Max(p => p.Bottom), gap = left - l.Max(p => p.Right), low = Math.Min(bottom - top, down - up);
                    return !IsVertical(l) && Math.Min(bottom, down) - Math.Max(top, up) > low * 0.6 && gap > -low * 0.3 && gap < low * 1.5;
                });
                if (before != null) before.AddRange(line);
                else result.Add(line.ToList());
            }
            return result;
        }

        public static bool IsVertical(List<ReadLayout.Piece> line)
        {
            return line.Count > 1 && line.Max(p => p.Bottom) - line.Min(p => p.Y) > line.Max(p => p.Right) - line.Min(p => p.X);
        }

        /// <summary>高精度の読み取りで、決まって起きる間違いを直す。plain は Windows の読み取り、sure は一番自信のない文字の確かさ。</summary>
        public static string Finish(string text, string plain, float sure)
        {
            text = text.Trim();
            if (text.Length == 0) return plain;
            if (plain.StartsWith("〒") && Regex.IsMatch(text, "^[0-9]{3}-[0-9]{4}")) text = "〒" + text;      // 〒 だけは読めない
            text = Regex.Replace(text, @"(?<![0-9A-Za-z])0[×X](?=[0-9A-Fa-f]{4})", "0x");
            // 自信のないまま、最後の記号を何度もくり返すことがある
            return AddSpaces(sure < 0.5 ? Regex.Replace(text, @"([!?！？。、・.])\1{2,}$", "$1") : text, plain);
        }

        /// <summary>英単語の間の空白は落ちやすいので、Windows の読み取りにあるものを足す。文字は変えない。</summary>
        private static string AddSpaces(string text, string plain)
        {
            string a = plain.Replace(" ", "");
            if (a.Length == plain.Length || text.Length > 500 || plain.Length > 500) return text;
            var spaced = new HashSet<int>();        // この番号の文字の前に空白がある（空白を除いて数える）
            for (int i = 0, n = 0; i < plain.Length; i++) if (plain[i] == ' ') spaced.Add(n); else n++;

            // 同じ文字どうしを、できるだけ多く対応させる
            var same = new int[a.Length + 1, text.Length + 1];
            for (int i = a.Length - 1; i >= 0; i--)
                for (int j = text.Length - 1; j >= 0; j--)
                    same[i, j] = a[i] == text[j] ? same[i + 1, j + 1] + 1 : Math.Max(same[i + 1, j], same[i, j + 1]);
            var result = new System.Text.StringBuilder();
            bool before = false;        // 1つ前の文字どうしも、続けて対応している
            for (int i = 0, j = 0; j < text.Length;)
            {
                if (i < a.Length && a[i] == text[j])
                {
                    if (before && spaced.Contains(i) && text[j] < 128 && text[j - 1] < 128) result.Append(' ');
                    result.Append(text[j]);
                    before = true;
                    i++;
                    j++;
                }
                else if (i < a.Length && same[i + 1, j] >= same[i, j + 1]) { i++; before = false; }
                else { result.Append(text[j++]); before = false; }
            }
            return result.ToString();
        }

        /// <summary>長い行を、文字と文字の間で切る。一度に読ませる幅は、高さの18倍ぐらいまで。</summary>
        public static List<Box> Split(List<ReadLayout.Piece> line, byte[] pixels, int width, int height)
        {
            double top = line.Min(p => p.Y), bottom = line.Max(p => p.Bottom), high = bottom - top;
            double left = line.Min(p => p.X), right = line.Max(p => p.Right);
            int y0 = Math.Max(0, (int)(top - high * 0.1)), y1 = Math.Min(height, (int)Math.Ceiling(bottom + high * 0.1));
            double from = Reach(pixels, width, y0, y1, (int)left, (int)right, -1, high), to = Reach(pixels, width, y0, y1, (int)left, (int)right, 1, high);

            int count = Math.Max(1, (int)Math.Ceiling((right - left) / high / 18));
            var cuts = new List<double> { from };
            for (int i = 1; i < line.Count && cuts.Count < count; i++)
                if ((line[i].X + line[i].Right) / 2 - left > (right - left) / count * cuts.Count) cuts.Add((line[i - 1].Right + line[i].X) / 2);
            cuts.Add(to);

            var boxes = new List<Box>();
            for (int i = 0; i + 1 < cuts.Count; i++)
            {
                var box = new Box { X0 = (int)cuts[i], X1 = Math.Min(width, (int)Math.Ceiling(cuts[i + 1])), Y0 = y0, Y1 = y1 };
                if (box.X1 > box.X0 && box.Y1 > box.Y0) boxes.Add(box);
            }
            return boxes;
        }

        /// <summary>行の端の文字は見落とされることがある。すぐ隣に続いている文字があれば、そこまで広げる。</summary>
        private static double Reach(byte[] pixels, int width, int y0, int y1, int left, int right, int step, double high)
        {
            int edge = step < 0 ? left : right, start = edge, blank = 0;
            double margin = high * 0.3;
            int Light(int x, int y) => (pixels[(y * width + x) * 4] * 29 + pixels[(y * width + x) * 4 + 1] * 150 + pixels[(y * width + x) * 4 + 2] * 77) >> 8;
            List<int> border = Enumerable.Range(left, Math.Max(1, right - left)).Where(x => x >= 0 && x < width).SelectMany(x => new[] { Light(x, y0), Light(x, y1 - 1) }).OrderBy(v => v).ToList();
            if (border.Count > 0 && border[border.Count * 9 / 10] - border[border.Count / 10] < 24)      // 写真の上の文字では、見分けられない
            {
                int paper = border[border.Count / 2];
                for (int x = start + step; x >= 0 && x < width && blank <= high * 0.35; x += step)
                {
                    bool ink = false;
                    for (int y = y0; y < y1 && !ink; y++) ink = Math.Abs(Light(x, y) - paper) > 60;
                    blank = ink ? 0 : blank + 1;
                    if (ink) edge = x;
                    if (Math.Abs(x - start) > high * 3) { edge = start; break; }     // 文字ではなく、線や絵が続いている
                }
            }
            return Math.Max(0, Math.Min(width, edge + step * margin));
        }

        /// <summary>切り取った所を決まった大きさに伸び縮みさせ、赤・緑・青の順に -1〜1 で並べる。</summary>
        public static float[] Scale(byte[] pixels, int width, Box box)
        {
            var data = new float[3 * High * Wide];
            int w = box.X1 - box.X0, h = box.Y1 - box.Y0;
            for (int y = 0; y < High; y++)
            {
                double sy = Math.Max(0, Math.Min(h - 1, (y + 0.5) * h / High - 0.5));
                int up = (int)sy, down = Math.Min(h - 1, up + 1);
                for (int x = 0; x < Wide; x++)
                {
                    double sx = Math.Max(0, Math.Min(w - 1, (x + 0.5) * w / Wide - 0.5));
                    int near = (int)sx, far = Math.Min(w - 1, near + 1);
                    for (int c = 0; c < 3; c++)
                    {
                        int At(int px, int py) => pixels[((box.Y0 + py) * width + box.X0 + px) * 4 + 2 - c];
                        double a = At(near, up) + (At(far, up) - At(near, up)) * (sx - near), b = At(near, down) + (At(far, down) - At(near, down)) * (sx - near);
                        data[(c * High + y) * Wide + x] = (float)((a + (b - a) * (sy - up)) / 127.5 - 1);
                    }
                }
            }
            return data;
        }
    }
}
