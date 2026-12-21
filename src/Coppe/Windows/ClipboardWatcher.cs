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
        /// <summary>自分でコピーして、今クリップボードにあるもの。coppe が貼るために入れたものや、まだ読んでいなければ null。</summary>
        public Clip Current => _currentClip;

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
                if (found.Files.Length == 1 && Clip.LooksLikeImageFile(found.Files[0]))
                    StoreImageFile(found.Files[0], DateTime.UtcNow, found.Sequence);
                else if (found.Files.Length > 0)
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

        /// <summary>
        /// 1つだけコピーした画像ファイル。サムネイルを作って、画像タブにも出す。中身は元の場所から読むので、保存しない。
        /// 大きすぎる、読めないなど、サムネイルを作れなければ、ふつうのファイルとして入れる。
        /// </summary>
        private async void StoreImageFile(string path, DateTime copied, uint sequence)
        {
            ImageData image = null;
            try
            {
                image = await Task.Run(() =>
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length == 0 || info.Length > Clip.MaxImageFileBytes) return null;
                    BitmapSource thumb = ImageTools.ThumbFromFile(path, 240, 160, out int width, out int height);
                    return new ImageData { Width = width, Height = height, Thumb = _store.EncryptImage(ImageTools.ToPng(thumb)) };
                });
            }
            catch (Exception e)
            {
                Log.Write(e);       // 壊れた画像や、対応していない形式。ふつうのファイルとして入れる
            }
            finally
            {
                ImageTools.ReleaseMemoryLater();
            }
            try
            {
                SetCurrent(image == null ? _store.AddText(ClipKind.Files, path, copied) : _store.AddImageFile(path, image.Width, image.Height, image.Thumb, copied), sequence);
            }
            catch (IOException e)
            {
                Log.Write(e);
                SaveFailed?.Invoke();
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
