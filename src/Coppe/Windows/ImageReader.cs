using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Coppe.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Coppe.Windows
{
    /// <summary>Windows に文字の読み取りの部品が入っていない。</summary>
    internal sealed class NoReaderException : Exception
    {
    }

    /// <summary>
    /// 画像の中の文字を読み取る。Windows に付いている機能を使うので、画像が外に送られることはない。
    /// 読み取りの部品は数百MBのメモリを使い、使い終わっても返さない。常駐する側を重くしないよう、別のプロセスで読み、終わったら閉じる。
    /// </summary>
    internal sealed class ImageReader : IDisposable
    {
        public const string Argument = "--read-text";
        private const int TimeoutMilliseconds = 60000;

        private readonly Process _process;

        public ImageReader(bool background) : this(background, FinePart.Find())
        {
        }

        /// <param name="fine">高精度の読み取りの部品の場所。なければ null。</param>
        public ImageReader(bool background, string fine)
        {
            _process = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, fine == null ? Argument : Argument + " \"" + fine + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            });
            if (!background) return;
            try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
        }

        /// <summary>PNG の中の文字を返す。なければ空。時間がかかるので、UI スレッドからは呼ばない。</summary>
        public string Read(byte[] png)
        {
            // 壊れた画像などで止まったままになったら、読み取り側を閉じて IOException にする
            using (new System.Threading.Timer(_ => Kill(), null, TimeoutMilliseconds, System.Threading.Timeout.Infinite))
            {
                Stream from = _process.StandardOutput.BaseStream;
                int length = Send(png);
                if (length == NoReader) throw new NoReaderException();
                if (length < 0) throw new InvalidDataException("画像を読み取れない");
                return Encoding.UTF8.GetString(ReadExactly(from, length) ?? throw new IOException("読み取りが途中で終わった"));
            }
        }

        /// <summary>高精度の読み取りが動くか。</summary>
        public bool IsFine()
        {
            using (new System.Threading.Timer(_ => Kill(), null, TimeoutMilliseconds, System.Threading.Timeout.Infinite))
            {
                try { return Send(new byte[0]) == 1; }
                catch (IOException) { return false; }
            }
        }

        private int Send(byte[] data)
        {
            Stream to = _process.StandardInput.BaseStream;
            to.Write(BitConverter.GetBytes(data.Length), 0, 4);
            to.Write(data, 0, data.Length);
            to.Flush();
            return BitConverter.ToInt32(ReadExactly(_process.StandardOutput.BaseStream, 4) ?? throw new IOException("読み取りが途中で終わった"), 0);
        }

        private void Kill()
        {
            try { _process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
        }

        public void Dispose()
        {
            Kill();
            // 止めるのを頼んだだけでは、まだ終わっていないことがある。終わってファイルを手放すまで待つ（部品の入れ替えで使う）
            try { _process.WaitForExit(5000); }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
            _process.Dispose();
        }

        private static byte[] ReadExactly(Stream stream, int length)
        {
            var data = new byte[length];
            for (int done = 0; done < length;)
            {
                int count = stream.Read(data, done, length - done);
                if (count == 0) return null;
                done += count;
            }
            return data;
        }

        // ---- ここから下は、別のプロセスの中で動く ----

        private const int NoReader = -1, Unreadable = -2;

        /// <summary>これより高い画像は、分けて読む。</summary>
        private const int TileHeight = 4000;
        private const int Margin = 30;

        /// <summary>高精度の読み取りに使う時間の上限。遅いパソコンや文字の多い画像では、残りの行を Windows の読み取りのままにする。</summary>
        private static readonly TimeSpan FineTime = TimeSpan.FromSeconds(15);

        /// <summary>標準入力から画像を受け取り、文字を返す。相手が閉じたら終わる。長さ 0 を受け取ったら、高精度の読み取りが動くかを返す。</summary>
        public static void Serve(string fine)
        {
            // 読み込みに数秒かかるので、画像が届く前に始めておく
            Task<FineReader> loading = Task.Run(() =>
            {
                try { return fine == null ? null : new FineReader(fine); }
                catch (Exception) { return null; }      // 古い Windows や、壊れたファイル。今までの読み取りで続ける
            });
            Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
            OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Language("ja")) ?? OcrEngine.TryCreateFromUserProfileLanguages();
            for (byte[] head; (head = ReadExactly(input, 4)) != null;)
            {
                byte[] png = ReadExactly(input, BitConverter.ToInt32(head, 0));
                if (png == null) return;
                if (png.Length == 0)
                {
                    output.Write(BitConverter.GetBytes(loading.Result == null ? 0 : 1), 0, 4);
                    output.Flush();
                    continue;
                }
                byte[] text = null;
                if (engine != null)
                {
                    try { text = Encoding.UTF8.GetBytes(Recognize(engine, loading.Result, png)); }
                    catch (Exception) { }       // 壊れた画像など。理由は相手に伝えても役に立たない
                }
                output.Write(BitConverter.GetBytes(engine == null ? NoReader : text == null ? Unreadable : text.Length), 0, 4);
                if (text != null) output.Write(text, 0, text.Length);
                output.Flush();
            }
        }

        private static string Recognize(OcrEngine engine, FineReader fine, byte[] png)
        {
            Stopwatch time = Stopwatch.StartNew();
            using (var stream = new InMemoryRandomAccessStream())
            {
                stream.WriteAsync(png.AsBuffer()).AsTask().GetAwaiter().GetResult();
                stream.Seek(0);
                BitmapDecoder decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
                var lines = new List<List<ReadLayout.Piece>>();
                for (uint top = 0; top < decoder.PixelHeight; top += TileHeight)
                    lines.AddRange(RecognizePart(engine, fine, time, decoder, top, Math.Min(TileHeight, decoder.PixelHeight - top)));
                return ReadLayout.Join(lines);
            }
        }

        /// <summary>文字の端ぎりぎりで切れた画像では、端の文字が抜ける。まわりに、左上の角と同じ色の余白を足す。</summary>
        private static byte[] AddMargin(byte[] pixels, int width, int height)
        {
            int stride = (width + Margin * 2) * 4;
            var result = new byte[stride * (height + Margin * 2)];
            for (int i = 0; i < stride; i++) result[i] = pixels[i % 4];
            for (int y = 1; y < height + Margin * 2; y++) System.Buffer.BlockCopy(result, 0, result, y * stride, stride);
            for (int y = 0; y < height; y++) System.Buffer.BlockCopy(pixels, y * width * 4, result, (y + Margin) * stride + Margin * 4, width * 4);
            return result;
        }

        private static IEnumerable<List<ReadLayout.Piece>> RecognizePart(OcrEngine engine, FineReader fine, Stopwatch time, BitmapDecoder decoder, uint top, uint height)
        {
            // 画面の文字は小さいので、大きくしてから読むと正しくなる。2倍を超えても良くならない
            double scale = Math.Min(2, Math.Min((OcrEngine.MaxImageDimension - Margin * 2.0) / decoder.PixelWidth, (OcrEngine.MaxImageDimension - Margin * 2.0) / height));
            scale = Math.Min(scale, Math.Sqrt(40e6 / ((double)decoder.PixelWidth * height)));
            var transform = new BitmapTransform
            {
                ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * scale)),
                ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Cubic,
            };
            uint y = (uint)(top * scale);
            transform.Bounds = new BitmapBounds { X = 0, Y = y, Width = transform.ScaledWidth, Height = Math.Max(1, Math.Min((uint)(height * scale), transform.ScaledHeight - y)) };
            byte[] pixels = decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult().DetachPixelData();
            int width = (int)transform.Bounds.Width + Margin * 2, rows = (int)transform.Bounds.Height + Margin * 2;
            pixels = AddMargin(pixels, (int)transform.Bounds.Width, (int)transform.Bounds.Height);
            using (SoftwareBitmap bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, rows, BitmapAlphaMode.Ignore))
            {
                OcrResult result = engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();
                List<List<ReadLayout.Piece>> lines = result.Lines.Select(l => l.Words.Select(w => new ReadLayout.Piece
                {
                    Text = w.Text, X = w.BoundingRect.X, Y = w.BoundingRect.Y, W = w.BoundingRect.Width, H = w.BoundingRect.Height,
                }).ToList()).ToList();
                if (fine != null) lines = FineParts.Join(lines);
                foreach (List<ReadLayout.Piece> line in lines)
                {
                    List<ReadLayout.Piece> seen = line.ToList();
                    ReadFix.Fix(line, pixels, width, rows);
                    if (fine == null || line.Count == 0 || FineParts.IsVertical(seen) || time.Elapsed > FineTime) continue;
                    string plain = ReadLayout.Join(new[] { line }), text = FineParts.Finish(fine.Read(seen, pixels, width, rows, out float sure), plain, sure);
                    double left = line.Min(p => p.X), up = line.Min(p => p.Y);
                    var whole = new ReadLayout.Piece { Text = text, Fine = true, X = left, Y = up, W = line.Max(p => p.Right) - left, H = line.Max(p => p.Bottom) - up };
                    line.Clear();
                    line.Add(whole);
                }
                return lines.Select(l => l.Select(p => new ReadLayout.Piece
                {
                    Text = p.Text, Fine = p.Fine, X = (p.X - Margin) / scale, Y = (p.Y - Margin) / scale + top, W = p.W / scale, H = p.H / scale,
                }).ToList()).ToList();
            }
        }
    }
}
