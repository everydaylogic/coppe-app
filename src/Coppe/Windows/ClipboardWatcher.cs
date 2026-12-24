using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// コピーを見張り、履歴に入れる。見張って読むのは ClipboardListener が専用のスレッドで行い、ここでは読み終えたものを履歴に入れる。
    /// IsFree と HasStyle のほかは、UIスレッドから呼ぶこと。
    /// </summary>
    internal sealed class ClipboardWatcher : IDisposable
    {
        /// <summary>画面が固まっている間に、読み終えたコピーをためておく上限。</summary>
        private const long MaxWaitingBytes = 100 * 1024 * 1024;

        /// <summary>読み終わるのを待つ時間。コピー元の返事が遅いときに、画面まで固まらないように短くする。</summary>
        private const int WaitForRead = 100;

        private readonly ClipStore _store;
        private readonly Dispatcher _dispatcher;
        private readonly CopyInbox _inbox = new CopyInbox(MaxWaitingBytes);
        private readonly ClipboardListener _listener;
        private readonly DispatcherTimer _again;
        private Clip _currentClip;
        private uint _currentSequence;
        private bool _closed;

        /// <summary>コピーが履歴に入った。古い順。</summary>
        public event Action<IReadOnlyList<Clip>> Added;

        /// <summary>コピーを履歴に保存できなかった（ディスクがいっぱいなど）。</summary>
        public event Action SaveFailed;

        public ClipboardWatcher(ClipStore store, Settings settings, Dispatcher dispatcher)
        {
            _store = store;
            _dispatcher = dispatcher;
            // Normal なら、描画などに後回しにされない
            _listener = new ClipboardListener(_inbox, settings, store.EncryptImage, () => _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Save)));
            _again = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
            _again.Tick += (s, e) => Save();
            store.Clearing += Forget;
        }

        /// <summary>見張り始める。見張れなければ false。</summary>
        public bool Start() => _listener.Start();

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

        /// <summary>
        /// まだ履歴に入れていないコピーがあれば、すぐに読んで入れる。コピーした直後に開いても間に合うように。
        /// coppe がクリップボードに置く前にも呼ぶこと。上書きすると、読む前のコピーが消えてしまう。
        /// </summary>
        public void Flush()
        {
            if (_closed) return;
            _listener.ReadNow(WaitForRead);
            Save();
        }

        private void Save()
        {
            if (_closed) return;
            _again.Stop();
            var added = new List<Clip>();
            int left = _inbox.Save(_store, DateTime.UtcNow, false, (item, clip) =>
            {
                added.Add(clip);
                // 画像の準備をしている間に、別のコピーがあったかもしれない
                if (item.Sequence != Native.GetClipboardSequenceNumber()) return;
                _currentClip = clip;
                _currentSequence = item.Sequence;
            }, e =>
            {
                Log.Write(e);
                if (CopyInbox.IsDisk(e)) SaveFailed?.Invoke();
            });
            if (left > 0) _again.Start();
            if (added.Count > 0) Added?.Invoke(added);
        }

        /// <summary>履歴をすべて消すとき。読んでいる途中のものや、保存の準備をしている画像が、消した後に入らないようにする。</summary>
        private void Forget()
        {
            if (_closed) return;
            _listener.ReadNow(WaitForRead);
            _inbox.Forget();
        }

        /// <summary>終わるとき。読み終えたものは入れてから終わる。インストーラーは4秒までしか待たないので、長くは待たない。</summary>
        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            _again.Stop();
            _store.Clearing -= Forget;
            _listener.ReadNow(200);
            _listener.Stop(300);
            _inbox.Save(_store, DateTime.UtcNow, true, (item, clip) => { }, Log.Write);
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

        /// <summary>先頭8バイトが PNG のしるしか。</summary>
        public static bool IsPngHead(byte[] head)
        {
            byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            return head.Length >= 8 && signature.SequenceEqual(head.Take(8));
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

        /// <summary>
        /// 画像ファイルを、写真の向き（縦に撮った写真など）を直して読む。
        /// decodeWidth を渡すと、その幅に縮めながら読む（大きな写真でもメモリを使いすぎない）。
        /// </summary>
        public static BitmapSource FromFile(string path, int decodeWidth, out int width, out int height)
        {
            return FromBytes(File.ReadAllBytes(path), decodeWidth, out width, out height);
        }

        /// <summary>FromFile と同じ。もう読んであるファイルの中身から。</summary>
        public static BitmapSource FromBytes(byte[] data, int decodeWidth, out int width, out int height)
        {
            int rotation;
            using (var ms = new MemoryStream(data))
            {
                BitmapFrame first = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                width = first.PixelWidth;
                height = first.PixelHeight;
                rotation = Rotation(first.Metadata as BitmapMetadata);
            }
            var image = new BitmapImage();
            using (var ms = new MemoryStream(data))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = ms;
                // 横か縦のどちらか一方を決めれば、もう一方は形を保って縮む。回す前の向きで決める
                if (decodeWidth > 0 && width > decodeWidth) image.DecodePixelWidth = decodeWidth;
                image.EndInit();
            }
            image.Freeze();
            if (rotation == 90 || rotation == 270) { int w = width; width = height; height = w; }
            if (rotation == 0) return image;
            var turned = new TransformedBitmap(image, new RotateTransform(rotation));
            turned.Freeze();
            return turned;
        }

        /// <summary>サムネイル。大きな写真でも、縮めながら読む。</summary>
        public static BitmapSource ThumbFromFile(string path, int maxWidth, int maxHeight, out int width, out int height)
        {
            BitmapSource image = FromFile(path, maxWidth * 2, out width, out height);
            return Shrink(image, maxWidth, maxHeight);
        }

        /// <summary>写真に書いてある向き。1 そのまま、3 逆さ、6 右に90度、8 左に90度。鏡写しは扱わない。</summary>
        private static int Rotation(BitmapMetadata metadata)
        {
            try
            {
                object value = metadata?.GetQuery("System.Photo.Orientation");
                switch (value is ushort u ? u : 1)
                {
                    case 3: return 180;
                    case 6: return 90;
                    case 8: return 270;
                    default: return 0;
                }
            }
            catch (Exception e) when (e is NotSupportedException || e is InvalidOperationException || e is ArgumentException) { return 0; }
        }

        /// <summary>
        /// 右回りに degrees 度回してから、width × height にする。
        /// できあがりは、メモリの中だけの画像（Bgra32）にする。元の読み込み方や形式に関係なく、ほかの所で PNG にできるように。
        /// </summary>
        public static BitmapSource TurnAndResize(BitmapSource bitmap, int degrees, int width, int height)
        {
            BitmapSource result = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            if (degrees % 360 != 0)
            {
                result = new TransformedBitmap(result, new RotateTransform(degrees));
                result.Freeze();
            }
            if (width != result.PixelWidth || height != result.PixelHeight)
            {
                result = new TransformedBitmap(result, new ScaleTransform((double)width / result.PixelWidth, (double)height / result.PixelHeight));
                result.Freeze();
            }
            int stride = result.PixelWidth * 4;
            var pixels = new byte[(long)stride * result.PixelHeight];
            result.CopyPixels(pixels, stride, 0);
            BitmapSource plain = BitmapSource.Create(result.PixelWidth, result.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            plain.Freeze();
            return plain;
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
