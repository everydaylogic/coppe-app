using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// 履歴の1件をクリップボードに戻す。
    /// WPF の Clipboard は、先に「置いた」と知らせてから中身を渡す。Windows の履歴機能や Qt のアプリのように、
    /// 知らせを受けてすぐ読みに来るものがいると、つかんだまま coppe の返事を待ち、coppe はそれが離すのを待つので、
    /// お互いに止まって貼り付けが失敗する。そこで、中身をすべて用意してから、Windows に直接まとめて渡す。
    /// </summary>
    internal static class ClipboardWriter
    {
        /// <summary>coppe が置いたものの目印。履歴に入れ直さないために使う。</summary>
        public const string OwnFormat = "CoppeItem";

        private const uint CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15;

        /// <summary>クリップボードに置く。ファイルがすべてなくなっていたら false。</summary>
        public static async Task<bool> SetAsync(IntPtr owner, Clip clip, ClipStore store)
        {
            var items = new List<KeyValuePair<uint, IntPtr>>();
            void Add(uint format, IntPtr memory) => items.Add(new KeyValuePair<uint, IntPtr>(format, memory));
            try
            {
                switch (clip.Kind)
                {
                    case ClipKind.Image:
                        byte[] png = store.ReadImage(clip);
                        Add(Native.RegisterClipboardFormat("PNG"), Copy(png));      // 透明な所も残る
                        Add(CF_DIB, Dib(ImageTools.FromPng(png)));
                        break;

                    case ClipKind.Files:
                        string[] files = clip.FilePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                        if (files.Length == 0) return false;
                        Add(CF_HDROP, Copy(DropFiles(files)));
                        // 画像ファイルは、画像としても入れる。ファイルを受け取れないアプリ（ペイントなど）にも貼れるように
                        if (clip.IsImageFile && File.Exists(files[0]))
                            foreach (KeyValuePair<uint, IntPtr> picture in await Task.Run(() => Picture(files[0]))) items.Add(picture);
                        break;

                    default:
                        // Encoding を通すと、片割れの絵文字などが別の文字に変わる
                        var text = new byte[(clip.Text.Length + 1) * 2];
                        Buffer.BlockCopy(clip.Text.ToCharArray(), 0, text, 0, clip.Text.Length * 2);
                        Add(CF_UNICODETEXT, Copy(text));
                        break;
                }
                Add(Native.RegisterClipboardFormat(OwnFormat), Copy(new byte[] { 1 }));

                // 他のアプリが使っていれば、固まらずに待つ
                int start = Environment.TickCount;
                while (!Native.OpenClipboard(owner))
                {
                    if (unchecked(Environment.TickCount - start) > 2000) throw new Win32Exception("クリップボードを開けない");
                    await Task.Delay(15);
                }
                try
                {
                    if (!Native.EmptyClipboard()) throw new Win32Exception();
                    while (items.Count > 0)
                    {
                        if (Native.SetClipboardData(items[0].Key, items[0].Value) == IntPtr.Zero) throw new Win32Exception();
                        items.RemoveAt(0);      // 渡した分は Windows のもの
                    }
                }
                finally { Native.CloseClipboard(); }
            }
            finally
            {
                foreach (KeyValuePair<uint, IntPtr> item in items) Native.GlobalFree(item.Value);
            }

            // 変わったと知ったアプリが一斉に読みに来る。その最中に貼ると、貼り付け先が読めずに何も入らないことがある。
            // 続けて3回空いているのを見てから進む。
            int waitStart = Environment.TickCount;
            for (int free = 0; free < 3 && unchecked(Environment.TickCount - waitStart) < 500;)
            {
                await Task.Delay(10);
                free = ClipboardWatcher.IsFree() ? free + 1 : 0;
            }
            return true;
        }

        /// <summary>
        /// 画像ファイルの中身を、画像として足す。PNG ならそのまま渡し、ほかはふつうの画像（DIB）にする。
        /// 読めなくても、ファイルとしては貼れるので、あきらめる。大きな写真は時間がかかるので、画面を止めないよう別の所で呼ぶ。
        /// </summary>
        private static List<KeyValuePair<uint, IntPtr>> Picture(string path)
        {
            var found = new List<KeyValuePair<uint, IntPtr>>();
            void add(uint format, IntPtr memory) => found.Add(new KeyValuePair<uint, IntPtr>(format, memory));
            try
            {
                var info = new FileInfo(path);
                if (info.Length > Clip.MaxImageFileBytes) return found;
                // ファイルは1回だけ読み、絵にするのと PNG のまま渡すのに使い回す（大きな写真で、同じファイルを何度も読まない）
                byte[] data = File.ReadAllBytes(path);
                BitmapSource image = ImageTools.FromBytes(data, 0, out _, out _);
                if (ImageTools.IsPngHead(data)) add(Native.RegisterClipboardFormat("PNG"), Copy(data));
                add(CF_DIB, Dib(image));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException
                || e is FileFormatException || e is ArgumentException || e is InvalidOperationException || e is OutOfMemoryException)
            {
                Log.Write(e);
            }
            finally { ImageTools.ReleaseMemoryLater(); }
            return found;
        }

        private static IntPtr Allocate(long size)
        {
            IntPtr memory = Native.GlobalAlloc(2, (UIntPtr)(ulong)size);      // GMEM_MOVEABLE
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            return memory;
        }

        private static IntPtr Copy(byte[] data)
        {
            IntPtr memory = Allocate(data.Length);
            Marshal.Copy(data, 0, Native.GlobalLock(memory), data.Length);
            Native.GlobalUnlock(memory);
            return memory;
        }

        /// <summary>DROPFILES。20バイトの見出しの後に、パスを \0 で区切って並べ、最後にもう1つ \0。</summary>
        private static byte[] DropFiles(string[] files)
        {
            byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", files) + "\0\0");
            var data = new byte[20 + names.Length];
            data[0] = 20;       // 一覧が始まる位置
            data[16] = 1;       // Unicode
            names.CopyTo(data, 20);
            return data;
        }

        /// <summary>PNG を読めないアプリのための、ふつうの画像。透明な所は白にする。</summary>
        private static IntPtr Dib(BitmapSource source)
        {
            if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = source.PixelWidth, height = source.PixelHeight, stride = (width * 3 + 3) / 4 * 4;
            IntPtr memory = Allocate(40 + (long)stride * height);
            try
            {
                IntPtr start = Native.GlobalLock(memory);
                var header = new byte[40];
                BitConverter.GetBytes(40).CopyTo(header, 0);
                BitConverter.GetBytes(width).CopyTo(header, 4);
                BitConverter.GetBytes(height).CopyTo(header, 8);
                header[12] = 1;
                header[14] = 24;
                Marshal.Copy(header, 0, start, 40);

                const int Rows = 64;
                var from = new byte[width * 4 * Rows];
                var line = new byte[stride];
                for (int top = 0; top < height; top += Rows)
                {
                    int rows = Math.Min(Rows, height - top);
                    source.CopyPixels(new Int32Rect(0, top, width, rows), from, width * 4, 0);
                    for (int y = 0; y < rows; y++)
                    {
                        for (int x = 0, i = y * width * 4, o = 0; x < width; x++, i += 4, o += 3)
                        {
                            int a = from[i + 3], white = 255 * (255 - a);
                            line[o] = (byte)((from[i] * a + white) / 255);
                            line[o + 1] = (byte)((from[i + 1] * a + white) / 255);
                            line[o + 2] = (byte)((from[i + 2] * a + white) / 255);
                        }
                        // 下の行から順に並べる決まり
                        Marshal.Copy(line, 0, new IntPtr(start.ToInt64() + 40 + (long)stride * (height - 1 - top - y)), stride);
                    }
                }
                Native.GlobalUnlock(memory);
                return memory;
            }
            catch
            {
                Native.GlobalFree(memory);
                throw;
            }
        }
    }
}
