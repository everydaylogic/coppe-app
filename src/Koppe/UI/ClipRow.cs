using System;
using System.Collections.Generic;
using System.Windows.Media;
using Koppe.Core;
using Koppe.Windows;

namespace Koppe.UI
{
    /// <summary>一覧の1行に出す内容。画面に出る行の分だけ計算する。</summary>
    public sealed class ClipRow
    {
        private readonly ClipStore _store;
        private string _primary, _secondary;

        public ClipRow(Clip clip, ClipStore store, int number)
        {
            Clip = clip;
            _store = store;
            Number = number > 0 && number <= 9 ? number.ToString() : "";
        }

        public Clip Clip { get; }
        public string Number { get; }
        public bool IsPinned => Clip.Pinned;
        public bool IsImage => Clip.Kind == ClipKind.Image;
        public string Label => Clip.IsSnippet ? Clip.Folder : "";

        public string Primary
        {
            get { Prepare(); return _primary; }
        }

        public string Secondary
        {
            get { Prepare(); return _secondary; }
        }

        public ImageSource Thumb
        {
            get
            {
                if (!IsImage) return null;
                try { return ImageTools.FromPng(_store.ReadThumb(Clip)); }
                catch (Exception e)
                {
                    Log.Write(e);
                    return null;
                }
            }
        }

        private void Prepare()
        {
            if (_primary != null) return;
            _secondary = "";
            switch (Clip.Kind)
            {
                case ClipKind.Image:
                    _primary = "画像";
                    _secondary = Clip.Width + " × " + Clip.Height;
                    break;

                case ClipKind.Files:
                    string[] paths = Clip.FilePaths;
                    _primary = FileName(paths[0]) + (paths.Length > 1 ? "　ほか" + (paths.Length - 1) + "件" : "");
                    _secondary = paths[0];
                    break;

                default:
                    List<string> lines = ClipText.PreviewLines(Clip.Text, 2);
                    _primary = lines.Count > 0 ? lines[0] : "";
                    if (lines.Count > 1) _secondary = lines[1];
                    break;
            }
            if (Clip.Title.Length > 0)
            {
                _secondary = _primary;
                _primary = Clip.Title;
            }
        }

        private static string FileName(string path)
        {
            string trimmed = path.TrimEnd('\\');
            int slash = trimmed.LastIndexOf('\\');
            return slash >= 0 && slash < trimmed.Length - 1 ? trimmed.Substring(slash + 1) : path;
        }
    }
}
