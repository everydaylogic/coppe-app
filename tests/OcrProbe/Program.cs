using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Coppe.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

// 読み取りの間違いを調べるための道具。coppe と同じ手順で読み、直す前と後、元の画素を出す。
internal static class Program
{
    private const int Margin = 30;

    private static void Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        string[] lines = { "じゃあ、ちょっとだけ待ってください。", "図3.4と表4.6を見比べると、約1.24倍です。", "キャッシュを削除して、もう一度お試しください。", "合計 12,980円（送料 660円）", "support@example.co.jp", "価格 1,280円 / 3,450円 / 12,000円", "1,234,567 と 3.14 と 2,500", "Total 12,980 yen (tax 1,180 yen)" };
        OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Language("ja"));
        Console.WriteLine("engine " + (engine?.RecognizerLanguage.LanguageTag ?? "なし"));
        foreach (int size in new[] { 12, 14, 16, 20 })
            foreach (string font in new[] { "Yu Gothic UI", "Meiryo UI", "Segoe UI" })
            {
                byte[] png;
                using (var b = new Bitmap(760, lines.Length * size * 2 + 40))
                using (Graphics g = Graphics.FromImage(b))
                using (var f = new Font(font, size, GraphicsUnit.Pixel))
                {
                    g.Clear(Color.White);
                    for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], f, Brushes.Black, 20, 20 + i * size * 2);
                    using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
                    Console.WriteLine("== " + font + " " + size + "px（実際の字: " + f.Name + "）");
                }
                Read(engine, png, size == 14 && font == "Yu Gothic UI");
            }
    }

    private static void Read(OcrEngine engine, byte[] png, bool dump)
    {
        using (var stream = new InMemoryRandomAccessStream())
        {
            stream.WriteAsync(png.AsBuffer()).AsTask().GetAwaiter().GetResult();
            stream.Seek(0);
            BitmapDecoder decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
            double scale = 2;
            var transform = new BitmapTransform { ScaledWidth = (uint)(decoder.PixelWidth * scale), ScaledHeight = (uint)(decoder.PixelHeight * scale), InterpolationMode = BitmapInterpolationMode.Cubic };
            byte[] raw = decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult().DetachPixelData();
            int w0 = (int)transform.ScaledWidth, h0 = (int)transform.ScaledHeight, width = w0 + Margin * 2, rows = h0 + Margin * 2;
            int stride = width * 4;
            var pixels = new byte[stride * rows];
            for (int i = 0; i < stride; i++) pixels[i] = raw[i % 4];
            for (int y = 1; y < rows; y++) System.Buffer.BlockCopy(pixels, 0, pixels, y * stride, stride);
            for (int y = 0; y < h0; y++) System.Buffer.BlockCopy(raw, y * w0 * 4, pixels, (y + Margin) * stride + Margin * 4, w0 * 4);
            using (SoftwareBitmap bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, rows, BitmapAlphaMode.Ignore))
            {
                OcrResult result = engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();
                foreach (OcrLine l in result.Lines)
                {
                    List<ReadLayout.Piece> line = l.Words.Select(x => new ReadLayout.Piece { Text = x.Text, X = x.BoundingRect.X, Y = x.BoundingRect.Y, W = x.BoundingRect.Width, H = x.BoundingRect.Height }).ToList();
                    string before = string.Join(" ", line.Select(p => p.Text));
                    ReadFix.Fix(line, pixels, width, rows);
                    string after = ReadLayout.Join(new[] { line });
                    Console.WriteLine("  前: " + before);
                    Console.WriteLine("  後: " + after);
                    if (dump && line.Count > 0 && before.Any(char.IsDigit))
                    {
                        // 直す前の かたまり と、その行の画素（BGRA、gzip、base64）
                        var words = l.Words.Select(x => x.Text + "@" + (int)x.BoundingRect.X + "," + (int)x.BoundingRect.Y + "," + (int)x.BoundingRect.Width + "," + (int)x.BoundingRect.Height);
                        int top = (int)l.Words.Min(x => x.BoundingRect.Y) - 10, bottom = (int)l.Words.Max(x => x.BoundingRect.Bottom) + 14;
                        var crop = new byte[stride * (bottom - top)];
                        System.Buffer.BlockCopy(pixels, top * stride, crop, 0, crop.Length);
                        using (var ms = new MemoryStream())
                        {
                            using (var gz = new GZipStream(ms, CompressionLevel.Optimal)) gz.Write(crop, 0, crop.Length);
                            Console.WriteLine("  DUMP " + width + "x" + (bottom - top) + " top=" + top + " | " + string.Join(" ", words) + " | " + Convert.ToBase64String(ms.ToArray()));
                        }
                    }
                }
            }
        }
    }
}
