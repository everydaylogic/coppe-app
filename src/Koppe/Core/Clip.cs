using System;
using System.IO;

namespace Koppe.Core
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
