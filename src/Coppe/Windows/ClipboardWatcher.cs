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
using Coppe.Core;

namespace Coppe.Windows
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
            _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);      // 描画などに後回しにされない
            _timer.Tick += (s, e) => Capture();
        }

        /// <summary>今クリップボードにあるのが、この1件そのものか。</summary>
        public bool IsCurrent(Clip clip)
        {
            return clip == _currentClip && _currentSequence == Native.GetClipboardSequenceNumber();
        }

        /// <summary>
        /// 今すぐ使えるか。他のアプリが使っていれば、時間を置いてから使う。
        /// </summary>
        public static bool IsFree()
        {
            if (!Native.OpenClipboard(IntPtr.Zero)) return false;
            Native.CloseClipboard();
            return true;
        }

        private static readonly uint[] StyleFormats =
        {
            Native.RegisterClipboardFormat("HTML Format"),
            Native.RegisterClipboardFormat("Rich Text Format"),
        };

        /// <summary>今クリップボードにあるものに、書式（色や太さ、表など）が付いているか。</summary>
        public static bool HasStyle() => StyleFormats.Any(Native.IsClipboardFormatAvailable);

        /// <summary>WM_CLIPBOARDUPDATE を受け取ったときに呼ぶ。</summary>
        public void OnClipboardChanged()
        {
            _timer.Stop();
            _currentClip = null;
            // 記録しないものは、中身を読む前にここで弾く
            if (Native.IsClipboardFormatAvailable(OwnFormat)) return;
            foreach (uint format in IgnoreFormats)
                if (Native.IsClipboardFormatAvailable(format)) return;
            if (_settings.IsExcluded(ProcessName(Native.GetClipboardOwner()))) return;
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
                ClipText.IsUrl(ClipboardReader.Read().Text ?? "");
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
            int waited = unchecked(Environment.TickCount - _waitStart);
            try
            {
                Record(ClipboardReader.Read());
            }
            catch (ExternalException e)
            {
                // 他のアプリが使っている。次のコピーで上書きされる前に読めるよう、初めは短い間隔でやり直す
                if (waited < 10000) Retry(waited < 1000 ? 30 : 200);
                else Log.Write(e);
            }
            catch (Exception e) when (e is OutOfMemoryException || e is OverflowException || e is NotSupportedException
                || e is ArgumentException || e is IOException)
            {
                // 保存に失敗したなど。少し待ってやり直す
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

        private void Record(ClipboardReader found)
        {
            if (found.Png != null || found.Bitmap != null)
            {
                StoreImage(found.Png, found.Bitmap, DateTime.UtcNow, found.Sequence);
            }
            else if (found.Files != null)
            {
                if (found.Files.Length > 0)
                    SetCurrent(_store.AddText(ClipKind.Files, string.Join("\n", found.Files), DateTime.UtcNow), found.Sequence);
            }
            else if (!string.IsNullOrWhiteSpace(found.Text) && found.Text.Length <= ClipStore.MaxTextLength)
            {
                ClipKind kind = ClipText.IsUrl(found.Text) ? ClipKind.Url : ClipKind.Text;
                SetCurrent(_store.AddText(kind, found.Text, DateTime.UtcNow), found.Sequence);
            }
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
