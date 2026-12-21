using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>一覧の1行に出す内容。画面に出る行の分だけ計算する。</summary>
    public sealed class ClipRow : INotifyPropertyChanged
    {
        private readonly ClipStore _store;
        private string _primary, _secondary;

        public ClipRow(Clip clip, ClipStore store, string[] terms = null)
        {
            Terms = terms ?? new string[0];
            Clip = clip;
            _store = store;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public Clip Clip { get; }
        public bool CanPin => !Clip.IsSnippet;

        // ---- 選んでいる行にだけ出す案内 ----

        public string Hint { get; private set; } = "";
        public bool HasHint => Hint.Length > 0;

        /// <summary>案内を、押せるボタンにする。</summary>
        public bool IsButton { get; private set; }

        /// <summary>N で切り替えられることを示す言葉（「書式なし」か「書式付き」）。書式を持つ行だけに出す。</summary>
        public string Switch { get; private set; } = "";
        public bool HasSwitch => Switch.Length > 0;

        /// <summary>離すと書式なしで貼る。案内の色を変える。</summary>
        public bool IsPlain { get; private set; }

        public void SetHint(string hint, bool button, string switchTo = "", bool plain = false)
        {
            if (Hint == hint && IsButton == button && Switch == switchTo && IsPlain == plain) return;
            Hint = hint;
            IsButton = button;
            Switch = switchTo;
            IsPlain = plain;
            Changed(nameof(Hint));
            Changed(nameof(HasHint));
            Changed(nameof(IsButton));
            Changed(nameof(Switch));
            Changed(nameof(HasSwitch));
            Changed(nameof(IsPlain));
        }

        // ---- ピン留めとの境目 ----

        /// <summary>ピン留めのすぐ次の行の上に出す言葉。</summary>
        public string Boundary { get; set; } = "";
        public bool HasBoundary => Boundary.Length > 0;

        /// <summary>行の外側の空き。件数が少なくても、ピン留めを上に隠せるようにする。</summary>
        public Thickness Gap { get; private set; }

        public void SetGapBelow(double height)
        {
            Gap = new Thickness(0, 0, 0, height);
            Changed(nameof(Gap));
        }

        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        /// <summary>検索語。一覧で当たった所に線を引く。</summary>
        public string[] Terms { get; }
        public bool IsPinned => Clip.Pinned;
        public bool IsImage => Clip.Kind == ClipKind.Image;

        /// <summary>行にサムネイルを出すか。画像と、1つだけコピーした画像ファイル。</summary>
        public bool HasPicture => Clip.HasThumb;
        public string Label => Clip.IsSnippet ? Clip.Folder : "";

        /// <summary>行の右端。登録したものはフォルダ名、ほかはコピーした時（開くたびに作り直すので、それで新しくなる）。</summary>
        public string Corner => Clip.IsSnippet ? Clip.Folder : ClipText.Short(Clip.CopiedUtc.ToLocalTime(), DateTime.Now);

        /// <summary>行の左のアイコンの種類。Text、Url、Files、Snippet、Image。</summary>
        public string IconKind => Clip.IsSnippet ? "Snippet" : HasPicture ? "Image" : Clip.Kind == ClipKind.Url ? "Url" : Clip.Kind == ClipKind.Files ? "Files" : "Text";

        /// <summary>2行目も本文の続き。名前を付けたものの「名前と中身」と見分けられるよう、1行目と同じ見た目にする。</summary>
        public bool IsBody => Clip.Title.Length == 0 && (Clip.Kind == ClipKind.Text || Clip.Kind == ClipKind.Url);

        public string Primary
        {
            get { Prepare(); return _primary; }
        }

        public string Secondary
        {
            get { Prepare(); return _secondary; }
        }

        // ---- かんたんモード。むずかしい言葉を使わない ----

        public string EasyPrimary => Clip.Title.Length > 0 ? Clip.Title : IsImage ? "写真" : Clip.Kind == ClipKind.Url ? "URL" : Primary;

        public string EasySecondary
        {
            get
            {
                // 写真は見れば分かるので、中身の代わりを書かない
                string body = IsImage ? "" : Clip.Kind == ClipKind.Url ? Regex.Replace(Clip.Text.Trim(), "^https?://(www\\.)?", "", RegexOptions.IgnoreCase)
                    : Clip.Title.Length > 0 ? Secondary : "";
                // 穴の {{宛名}} は、記号を見せずに（宛名）とする
                if (Clip.IsSnippet) return string.Concat(Blanks.Split(body).Select(p => p.Name == null ? p.Text : "（" + p.Name + "）"));
                return ClipText.Ago(Clip.CopiedUtc.ToLocalTime(), DateTime.Now) + "コピー" + (body.Length > 0 ? "　" + body : "");
            }
        }

        public bool CanFix => Clip.IsSnippet && Clip.Text.Length <= PanelWindow.MaxEditLength;

        // ---- 大きく表示 ----

        public string Part => HasPicture ? "" : ClipText.Part(Clip.Text, Terms, 5, 600);
        public string LongPart => HasPicture ? "" : ClipText.Part(Clip.Text, Terms, 15, 2000);

        /// <summary>選んだ画像を見せる高さ。読み終わる前から場所を取っておき、一覧が動かないようにする。</summary>
        public double PreviewHeight => HasPicture ? Math.Max(130, Math.Min(330, Clip.Height * Math.Min(1, 480.0 / Math.Max(1, Clip.Width)))) : 0;

        public ImageSource Preview
        {
            get
            {
                try
                {
                    // 画像ファイルは元の場所から読む。なくなっていたら、サムネイルで代わりにする
                    if (Clip.IsImageFile)
                    {
                        string path = Clip.FilePaths[0];
                        return File.Exists(path) ? ImageTools.FromFile(path, 1000, out _, out _) : Thumb;
                    }
                    return ImageTools.Preview(_store.ReadImage(Clip), 1000);
                }
                catch (Exception e)
                {
                    Log.Write(e);
                    return null;
                }
                finally { ImageTools.ReleaseMemoryLater(); }
            }
        }

        public ImageSource Thumb
        {
            get
            {
                if (!HasPicture) return null;
                try { return ThumbCache.Get(Clip, () => ImageTools.FromPng(_store.ReadThumb(Clip))); }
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
                    // 画像ファイルは、画像と同じく大きさを出す。場所は、検索で当たったときに見える
                    _secondary = Clip.IsImageFile ? Clip.Width + " × " + Clip.Height : paths[0];
                    break;

                default:
                    List<string> lines = ClipText.PreviewLines(Clip.Text, 3);
                    _primary = lines.Count > 0 && lines[0].Any(IsVisible) ? lines[0] : "（目に見えない文字）";
                    if (lines.Count > 1) _secondary = lines[1] + (lines.Count > 2 ? " …" : "");
                    break;
            }
            if (Clip.Title.Length > 0)
            {
                _secondary = _primary;
                _primary = Clip.Title;
            }

            // 見えている2行に検索語がなければ、当たった所を見せる
            foreach (string term in Terms)
            {
                if (ClipText.Contains(_primary, term) || ClipText.Contains(_secondary, term)) continue;
                string excerpt = ClipText.Excerpt(Clip.Text, term);
                if (excerpt.Length == 0) continue;
                _secondary = excerpt;
                break;
            }
        }

        private static bool IsVisible(char c)
        {
            return CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format;
        }

        private static string FileName(string path)
        {
            string trimmed = path.TrimEnd('\\');
            int slash = trimmed.LastIndexOf('\\');
            return slash >= 0 && slash < trimmed.Length - 1 ? trimmed.Substring(slash + 1) : path;
        }
    }
}
