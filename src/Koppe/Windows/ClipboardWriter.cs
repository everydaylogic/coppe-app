using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;
using Koppe.Core;

namespace Koppe.Windows
{
    /// <summary>履歴の1件をクリップボードに戻す。</summary>
    internal static class ClipboardWriter
    {
        /// <summary>koppe が置いたものの目印。履歴に入れ直さないために使う。</summary>
        public const string OwnFormat = "KoppeItem";

        /// <summary>クリップボードに置く。ファイルがすべてなくなっていたら false。</summary>
        public static bool Set(Clip clip, ClipStore store)
        {
            var data = new DataObject();
            switch (clip.Kind)
            {
                case ClipKind.Image:
                    byte[] png = store.ReadImage(clip);
                    data.SetImage(ImageTools.FromPng(png));
                    data.SetData("PNG", new MemoryStream(png), false);
                    break;

                case ClipKind.Files:
                    var files = new StringCollection();
                    files.AddRange(clip.FilePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray());
                    if (files.Count == 0) return false;
                    data.SetFileDropList(files);
                    break;

                default:
                    data.SetData(DataFormats.UnicodeText, clip.Text, true);
                    break;
            }
            data.SetData(OwnFormat, new MemoryStream(new byte[] { 1 }), false);
            Clipboard.SetDataObject(data, true);
            return true;
        }
    }
}
