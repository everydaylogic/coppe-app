using System;
using System.IO;
using System.Linq;

namespace Coppe.Core
{
    public enum ClipKind : byte
    {
        Text = 0,
        Url = 1,
        Image = 2,
        Files = 3,
    }

    /// <summary>履歴または登録したものの1件。</summary>
    public sealed class Clip
    {
        private const byte FormatVersion = 1;

        public Guid Id { get; set; } = Guid.NewGuid();
        public ClipKind Kind { get; set; }

        /// <summary>本文。ファイルの場合は改行区切りのパス。画像の場合は中から読み取った文字で、まだ読んでいなければ空、何もなければ空白1つ。</summary>
        public string Text { get; set; } = "";

        /// <summary>同じ内容のコピーをまとめるための値。</summary>
        public string Hash { get; set; } = "";

        public DateTime CopiedUtc { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Pinned { get; set; }
        public bool IsSnippet { get; set; }
        public string Title { get; set; } = "";
        public string Folder { get; set; } = "";

        public string[] FilePaths =>
            Text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>
        /// 1つだけコピーした画像ファイル。中身は元の場所にあり、サムネイルだけを持つ。
        /// Width と Height に画像の大きさがあれば、サムネイルを作れたしるし。
        /// </summary>
        public bool IsImageFile => Kind == ClipKind.Files && Width > 0 && Height > 0;

        /// <summary>サムネイルを持っているか。画像と、画像ファイル。</summary>
        public bool HasThumb => Kind == ClipKind.Image || IsImageFile;

        /// <summary>サムネイルを作る画像ファイルの大きさの上限。これより大きいものは、ふつうのファイルとして扱う。</summary>
        public const long MaxImageFileBytes = 20L * 1024 * 1024;

        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

        /// <summary>名前から見て、サムネイルを作れる画像ファイルか。</summary>
        public static bool LooksLikeImageFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path);
            return ImageExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        public Clip Copy()
        {
            return (Clip)MemberwiseClone();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(Id.ToByteArray());
            w.Write((byte)Kind);
            w.Write(Text);
            w.Write(Hash);
            w.Write(CopiedUtc.Ticks);
            w.Write(Width);
            w.Write(Height);
            w.Write(Pinned);
            w.Write(IsSnippet);
            w.Write(Title);
            w.Write(Folder);
        }

        public static Clip Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version != FormatVersion) throw new InvalidDataException("未対応の形式です: " + version);
            return new Clip
            {
                Id = new Guid(r.ReadBytes(16)),
                Kind = (ClipKind)r.ReadByte(),
                Text = r.ReadString(),
                Hash = r.ReadString(),
                CopiedUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc),
                Width = r.ReadInt32(),
                Height = r.ReadInt32(),
                Pinned = r.ReadBoolean(),
                IsSnippet = r.ReadBoolean(),
                Title = r.ReadString(),
                Folder = r.ReadString(),
            };
        }
    }
}
