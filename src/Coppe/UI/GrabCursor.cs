using System;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Input;
using Coppe.Core;
using Coppe.Windows;
using Microsoft.Win32;

namespace Coppe.UI
{
    /// <summary>
    /// 行を動かしている間の、握った手のカーソル。Windows に標準のものがないので、自分の絵を使う。
    /// 1つのファイルに 32〜64px の5つの大きさが入っていて、画面の拡大率に合うものを Windows が選ぶ。
    /// </summary>
    internal static class GrabCursor
    {
        private static Cursor _closed;

        /// <summary>握った手。ポインターの大きさや色を変えている人と、読めなかったときは、ふつうの矢印。</summary>
        public static Cursor Closed
        {
            get
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors"))
                        if (key != null && !PointerLook.IsStandard(key.GetValue("CursorBaseSize"), key.GetValue("Arrow") as string)) return Cursors.Arrow;
                    return _closed ?? (_closed = Load());
                }
                catch (Exception e) { Log.Write(e); return Cursors.Arrow; }
            }
        }

        private static Cursor Load()
        {
            using (Stream packed = Application.GetResourceStream(new Uri("UI/closedhand.cur.gz", UriKind.Relative)).Stream)
            using (var unpacked = new GZipStream(packed, CompressionMode.Decompress))
            using (var whole = new MemoryStream())
            {
                unpacked.CopyTo(whole);
                whole.Position = 0;
                return new Cursor(whole, true);
            }
        }
    }
}
