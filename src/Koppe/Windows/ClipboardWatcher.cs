using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Koppe.Core;

namespace Koppe.Windows
{
    /// <summary>コピーを見張り、履歴に入れる。</summary>
    internal sealed class ClipboardWatcher
    {
        // パスワード管理アプリなどが付ける「記録しないで」の目印
        private static readonly uint[] IgnoreFormats =
        {
            Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
            Native.RegisterClipboardFormat("Clipboard Viewer Ignore"),
        };
        private static readonly uint OwnFormat = Native.RegisterClipboardFormat(ClipboardWriter.OwnFormat);
        private const string HistoryFormat = "CanIncludeInClipboardHistory";

        private readonly ClipStore _store;
        private readonly Settings _settings;
        private readonly DispatcherTimer _timer;
        private int _waitStart;

        /// <summary>履歴に1件入った。</summary>
        public event Action Added;

        /// <summary>コピーを履歴に保存できなかった（ディスクがいっぱいなど）。</summary>
        public event Action SaveFailed;

        private Clip _currentClip;
        private uint _currentSequence;

        public ClipboardWatcher(ClipStore store, Settings settings, Dispatcher dispatcher)
        {
            _store = store;
            _settings = settings;
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
            _timer.Tick += (s, e) => Capture();
        }

        /// <summary>今クリップボードにあるのが、この1件そのものか。</summary>
        public bool IsCurrent(Clip clip)
        {
            return clip == _currentClip && _currentSequence == Native.GetClipboardSequenceNumber();
        }

        /// <summary>
        /// 今すぐ使えるか。WPF の Clipboard は、他のアプリが使っていると最大1秒その場で待つ。
        /// その間は画面が固まるので、先にこれで確かめ、使えなければ時間を置く。
        /// </summary>
        public static bool IsFree()
        {
            if (!Native.OpenClipboard(IntPtr.Zero)) return false;
            Native.CloseClipboard();
            return true;
        }

        /// <summary>WM_CLIPBOARDUPDATE を受け取ったときに呼ぶ。</summary>
        private static readonly string RecPath = Environment.GetEnvironmentVariable("KOPPE_REC");
        private static readonly System.Diagnostics.Stopwatch Rec = System.Diagnostics.Stopwatch.StartNew();
        private static string _rec = "";
        private static void Mark(string what) { if (RecPath != null) _rec += what + Rec.ElapsedMilliseconds + " "; }

        public void OnClipboardChanged()
        {
            Mark("\n知");
            try { OnChanged(); } finally { Mark("済"); }
        }

        private void OnChanged()
        {
            _timer.Stop();
            _currentClip = null;
            // 記録しないものは、中身を読む前にここで弾く
            if (Native.IsClipboardFormatAvailable(OwnFormat)) return;
            foreach (uint format in IgnoreFormats)
                if (Native.IsClipboardFormatAvailable(format)) return;
            Mark("形");
            if (_settings.IsExcluded(ProcessName(Native.GetClipboardOwner()))) return;
            Mark("主");
            if (_settings.IsExcluded(ProcessName(Native.GetForegroundWindow()))) return;

            // 少し待ってから読む。1回のコピーで何度か通知が来るアプリがあるため。
            // 早く読みすぎると、まだ書き終えていないコピー元のアプリの邪魔をしてしまう（20ミリ秒では実際に起きた）。
            _waitStart = Environment.TickCount;
            _timer.Interval = TimeSpan.FromMilliseconds(50);
            _timer.Start();
        }

        /// <summary>
        /// 読む手順を一度通しておく。初回は準備に時間がかかり、その間に次のコピーがあると、
        /// 起動して最初の1件を取りこぼすため。読んだ内容は記録しない。
        /// </summary>
        public void Warm()
        {
            // 暗号化と、同じ内容かどうかの計算も、初回は準備に時間がかかる
            _store.EncryptImage(new byte[1]);
            ClipStore.HashBytes(new byte[1]);
            try
            {
                if (!IsFree()) return;
                IDataObject data = Clipboard.GetDataObject();
                if (data != null && data.GetDataPresent(DataFormats.UnicodeText, true)) ClipText.IsUrl(data.GetData(DataFormats.UnicodeText, true) as string ?? "");
                data?.GetDataPresent(DataFormats.Bitmap, true);
                ProcessName(Native.GetForegroundWindow());
            }
            catch (ExternalException) { }   // 準備なので、読めなくても構わない
        }

        /// <summary>まだ読んでいないコピーがあれば、すぐに読む。コピーした直後に開いても間に合うように。</summary>
        public void Flush()
        {
            if (_timer.IsEnabled) Capture();
        }

        private void Capture()
        {
            _timer.Stop();
            Mark("起");
            int waited = unchecked(Environment.TickCount - _waitStart);
            if (!IsFree())
            {
                Mark("使用中");
                if (waited < 10000) Retry(waited < 1000 ? 30 : 200);
                return;
            }
            try
            {
                Read();
                Mark("了");
                if (RecPath != null) { File.AppendAllText(RecPath, _rec); _rec = ""; }
            }
            catch (Exception e) when (e is ExternalException || e is OutOfMemoryException || e is NotSupportedException
                || e is ArgumentException || e is IOException)
            {
                Mark("失敗" + e.GetType().Name);
                // 読む直前に他のアプリが使い始めたか、保存に失敗した。少し待ってやり直す。
                if (waited < 3000) { Retry(200); return; }
                Log.Write(e);
                if (e is IOException) SaveFailed?.Invoke();
            }
        }

        private void Retry(int milliseconds)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            _timer.Start();
        }

        private void Read()
        {
            IDataObject data = Clipboard.GetDataObject();
            if (data == null) return;
            if (data.GetDataPresent(HistoryFormat, false) && data.GetData(HistoryFormat, false) is MemoryStream flag
                && flag.Length >= 4 && BitConverter.ToInt32(flag.ToArray(), 0) == 0) return;

            bool hasText = data.GetDataPresent(DataFormats.UnicodeText, true);
            bool hasPng = data.GetDataPresent("PNG", false);
            bool hasImage = hasPng || data.GetDataPresent(DataFormats.Bitmap, true);

            if (hasImage && !hasText)
            {
                ReadImage(data, hasPng);
            }
            else if (data.GetDataPresent(DataFormats.FileDrop, false))
            {
                if (data.GetData(DataFormats.FileDrop, false) is string[] files && files.Length > 0)
                    SetCurrent(_store.AddText(ClipKind.Files, string.Join("\n", files), DateTime.UtcNow), Native.GetClipboardSequenceNumber());
            }
            else if (hasText)
            {
                Mark("前");
                var text = data.GetData(DataFormats.UnicodeText, true) as string;
                Mark("読");
                if (string.IsNullOrWhiteSpace(text) || text.Length > ClipStore.MaxTextLength) return;
                ClipKind kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
                // 番号は読んだ後に取る。読むことで番号が進むアプリがあるため。
                SetCurrent(_store.AddText(kind, text, DateTime.UtcNow), Native.GetClipboardSequenceNumber());
            }
        }

        // 読み取りに失敗したら Capture がやり直せるよう、ここは async にしない
        private void ReadImage(IDataObject data, bool hasPng)
        {
            byte[] png = null;
            BitmapSource bitmap = null;
            if (hasPng && data.GetData("PNG", false) is MemoryStream stream) png = stream.ToArray();
            if (png == null || !ImageTools.IsPng(png))
            {
                png = null;
                BitmapSource source = Clipboard.GetImage();
                if (source == null) return;
                // 透明度の情報が壊れて真っ黒や透明になるアプリがあるため、透明度なしに揃える
                bitmap = new CachedBitmap(new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0),
                    BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                bitmap.Freeze();
            }

            StoreImage(png, bitmap, DateTime.UtcNow, Native.GetClipboardSequenceNumber());
        }

        private async void StoreImage(byte[] png, BitmapSource bitmap, DateTime copied, uint sequence)
        {
            try
            {
                ImageData image = await Task.Run(() => Prepare(png, bitmap));
                Clip clip = _store.AddImage(image.Hash, image.Width, image.Height, image.Png, image.Thumb, copied);
                SetCurrent(clip, sequence);
            }
            catch (Exception e)
            {
                Log.Write(e);
                if (e is IOException) SaveFailed?.Invoke();
            }
            finally
            {
                ImageTools.ReleaseMemoryLater();
            }
        }

        private void SetCurrent(Clip clip, uint sequence)
        {
            _currentClip = clip;
            _currentSequence = sequence;
            Added?.Invoke();
        }

        private sealed class ImageData
        {
            public string Hash;
            public int Width, Height;
            public byte[] Png, Thumb;
        }

        private ImageData Prepare(byte[] png, BitmapSource bitmap)
        {
            if (png == null) png = ImageTools.ToPng(bitmap);
            else bitmap = ImageTools.FromPng(png);
            return new ImageData
            {
                Hash = ImageTools.PixelHash(bitmap),
                Width = bitmap.PixelWidth,
                Height = bitmap.PixelHeight,
                Png = _store.EncryptImage(png),
                Thumb = _store.EncryptImage(ImageTools.ToPng(ImageTools.Shrink(bitmap, 240, 160))),
            };
        }

        private static string ProcessName(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            try
            {
                using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is Win32Exception)
            {
                return null;    // すでに終了している
            }
        }
    }

    internal static class ImageTools
    {
        private static readonly Timer ReleaseTimer = new Timer(_ =>
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });

        /// <summary>
        /// 大きな画像を扱った後、使い終わったメモリを返す。
        /// 普段ほとんど動かないアプリなので、任せておくと数百MBを持ったままになる。
        /// </summary>
        public static void ReleaseMemoryLater()
        {
            ReleaseTimer.Change(2000, Timeout.Infinite);
        }

        /// <summary>見た目が同じなら同じ値になる。同じ画像でもアプリによってファイルの中身は違うため。</summary>
        public static string PixelHash(BitmapSource bitmap)
        {
            var source = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
            int stride = (source.PixelWidth * 3 + 3) / 4 * 4;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            return source.PixelWidth + "x" + source.PixelHeight + ":" + ClipStore.HashBytes(pixels);
        }

        public static bool IsPng(byte[] data)
        {
            byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            return data.Length > 24 && signature.SequenceEqual(data.Take(8));
        }

        public static byte[] ToPng(BitmapSource bitmap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        public static BitmapSource FromPng(byte[] png)
        {
            using (var ms = new MemoryStream(png))
            {
                BitmapFrame frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
        }

        /// <summary>見せるためだけに読む。大きな画像は縮めながら読むので、メモリを使いすぎない。</summary>
        public static BitmapSource Preview(byte[] png, int maxWidth)
        {
            var image = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                // PNG の幅は、決まった場所に書いてある
                int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
                if (width > maxWidth) image.DecodePixelWidth = maxWidth;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        public static BitmapSource Shrink(BitmapSource bitmap, int maxWidth, int maxHeight)
        {
            double scale = Math.Min(1.0, Math.Min((double)maxWidth / bitmap.PixelWidth, (double)maxHeight / bitmap.PixelHeight));
            if (scale >= 1.0) return bitmap;
            // 極端に細長い画像でも1ピクセル未満にしない
            double sx = Math.Max(scale, 1.0 / bitmap.PixelWidth), sy = Math.Max(scale, 1.0 / bitmap.PixelHeight);
            var small = new TransformedBitmap(bitmap, new ScaleTransform(sx, sy));
            small.Freeze();
            return small;
        }
    }
}
