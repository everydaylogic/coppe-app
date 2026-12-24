using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// クリップボードの中身を、一度開いている間に全部読む。
    /// WPF の Clipboard は形式ごとに開き直すので、他のアプリが同じ瞬間に読んでいると失敗し、しかもエラーではなく空を返す。
    /// 空のコピーと見分けが付かず、履歴から抜けていた。
    /// </summary>
    internal sealed class ClipboardReader
    {
        private const uint CF_BITMAP = 2, CF_UNICODETEXT = 13, CF_HDROP = 15;
        private static readonly uint PngFormat = Native.RegisterClipboardFormat("PNG");
        private static readonly uint HistoryFormat = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");

        public string Text;
        public string[] Files;
        public byte[] Png;
        public BitmapSource Bitmap;
        public uint Sequence;

        /// <summary>他のアプリが使っているか、あるはずの中身を受け取れなければ ExternalException。時間を置いてやり直す。</summary>
        /// <param name="owner">呼んだスレッドのウィンドウ。coppe の中のほかのスレッドと、同時に開いてしまわないように渡す。</param>
        public static ClipboardReader Read(IntPtr owner)
        {
            if (!Native.OpenClipboard(owner)) throw new ExternalException("クリップボードを開けない");
            try
            {
                var found = new ClipboardReader();
                found.ReadAll();
                // 番号は読んだ後に取る。読むことで番号が進むアプリがあるため。
                found.Sequence = Native.GetClipboardSequenceNumber();
                return found;
            }
            finally { Native.CloseClipboard(); }
        }

        private void ReadAll()
        {
            if (Has(HistoryFormat))
            {
                byte[] flag = Bytes(HistoryFormat);
                if (flag.Length >= 4 && BitConverter.ToInt32(flag, 0) == 0) return;     // 「履歴に残さないで」の目印
            }
            bool hasText = Has(CF_UNICODETEXT);
            if (!hasText && Has(PngFormat))
            {
                byte[] png = Bytes(PngFormat);
                if (ImageTools.IsPng(png)) { Png = png; return; }
            }
            if (!hasText && Has(CF_BITMAP))
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(Get(CF_BITMAP), IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                // 透明度の情報が壊れて真っ黒や透明になるアプリがあるため、透明度なしに揃える
                Bitmap = new CachedBitmap(new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0),
                    BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Bitmap.Freeze();
            }
            else if (Has(CF_HDROP)) Files = DropFiles(Get(CF_HDROP));
            else if (hasText) Text = ReadText();
        }

        private static bool Has(uint format) => Native.IsClipboardFormatAvailable(format);

        private static IntPtr Get(uint format)
        {
            IntPtr handle = Native.GetClipboardData(format);
            if (handle == IntPtr.Zero) throw new ExternalException("クリップボードの中身を受け取れない");
            return handle;
        }

        private static byte[] Bytes(uint format)
        {
            IntPtr memory = Get(format);
            var data = new byte[checked((int)(ulong)Native.GlobalSize(memory))];
            Marshal.Copy(Lock(memory), data, 0, data.Length);
            Native.GlobalUnlock(memory);
            return data;
        }

        private static string ReadText()
        {
            IntPtr memory = Get(CF_UNICODETEXT);
            // 長すぎるものは記録しないので、全部は読まない。1文字多く読み、長すぎると分かるようにする
            int max = (int)Math.Min((ulong)Native.GlobalSize(memory) / 2, ClipStore.MaxTextLength + 1);
            string text = Marshal.PtrToStringUni(Lock(memory), max);
            Native.GlobalUnlock(memory);
            int end = text.IndexOf('\0');
            return end < 0 ? text : text.Substring(0, end);
        }

        private static IntPtr Lock(IntPtr memory)
        {
            IntPtr start = Native.GlobalLock(memory);
            if (start == IntPtr.Zero) throw new ExternalException("クリップボードの中身を読めない");
            return start;
        }

        private static string[] DropFiles(IntPtr drop)
        {
            var files = new string[Native.DragQueryFile(drop, 0xFFFFFFFF, null, 0)];
            for (uint i = 0; i < files.Length; i++)
            {
                var path = new StringBuilder((int)Native.DragQueryFile(drop, i, null, 0) + 1);
                Native.DragQueryFile(drop, i, path, (uint)path.Capacity);
                files[i] = path.ToString();
            }
            return files;
        }
    }
}
