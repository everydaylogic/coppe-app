using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Coppe.Core
{
    /// <summary>
    /// 別のPCへの引っ越しや控えのためのファイル。
    /// 普段の保存は Windows のログインにひも付いた鍵を使うので、他のPCでは読めない。ここではパスワードから鍵を作る。
    /// 形は [目印 8][回数 4][塩 16] の後に、暗号化した記録 [長さ 4][中身] が並ぶ。最後の記録は件数で、途中で切れていないかを確かめる。
    /// </summary>
    public static class Backup
    {
        public const int MinPasswordLength = 8;
        private const int Iterations = 300000;
        private const int MaxIterations = 10000000;
        private const int MaxRecordLength = 512 * 1024 * 1024;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("COPPEBK1");

        private const byte ItemRecord = 1, EndRecord = 2;

        /// <summary>1件分。画像なら Png と Thumb も入る。</summary>
        public sealed class Item
        {
            public Clip Clip;
            public byte[] Png, Thumb;
        }

        public sealed class WrongPasswordException : Exception
        {
            public WrongPasswordException() : base("パスワードが違います。") { }
        }

        /// <summary>書き出す。items は1件ずつ読むので、画像が多くてもメモリを使いすぎない。件数を返す。</summary>
        public static int Write(Stream stream, string password, IEnumerable<Item> items)
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            stream.Write(Magic, 0, Magic.Length);
            stream.Write(BitConverter.GetBytes(Iterations), 0, 4);
            stream.Write(salt, 0, salt.Length);
            var crypto = new RecordCrypto(MakeKey(password, salt, Iterations));

            int count = 0;
            foreach (Item item in items)
            {
                WriteRecord(stream, crypto, w =>
                {
                    w.Write(ItemRecord);
                    w.Write(count);
                    item.Clip.Write(w);
                    WriteBytes(w, item.Png);
                    WriteBytes(w, item.Thumb);
                });
                count++;
            }
            WriteRecord(stream, crypto, w => { w.Write(EndRecord); w.Write(count); });
            return count;
        }

        /// <summary>
        /// 最初から最後まで読み、1件ずつ渡す。パスワードが違えば WrongPasswordException、壊れていれば InvalidDataException。
        /// 途中で壊れていることもあるので、取り込む前に一度、何もせずに読み通して確かめること。
        /// </summary>
        public static int Read(Stream stream, string password, Action<Item> found)
        {
            var reader = new BinaryReader(stream, Encoding.UTF8);
            return ReadRecords(reader, stream, ReadHead(reader, password), found);
        }

        /// <summary>
        /// 取り込む前の確かめと、取り込みを1回で行う。まず何もせずに最後まで読んで確かめ、壊れていなければ、もう一度読んで1件ずつ渡す。
        /// 鍵を作る計算（わざと時間がかかる）は1回だけで済む。stream は先頭に戻せるもの（ファイル）。
        /// </summary>
        public static int ReadChecked(Stream stream, string password, Action<Item> found)
        {
            var reader = new BinaryReader(stream, Encoding.UTF8);
            RecordCrypto crypto = ReadHead(reader, password);
            long start = stream.Position;
            ReadRecords(reader, stream, crypto, item => { });
            stream.Position = start;
            return ReadRecords(reader, stream, crypto, found);
        }

        /// <summary>はじめの印と、鍵を作るための値を読み、鍵を作る。</summary>
        private static RecordCrypto ReadHead(BinaryReader reader, string password)
        {
            byte[] magic = reader.ReadBytes(Magic.Length);
            if (!Same(magic, Magic)) throw new InvalidDataException("coppe から書き出したファイルではありません。");
            byte[] head = reader.ReadBytes(20);
            if (head.Length < 20) throw Broken();
            int iterations = BitConverter.ToInt32(head, 0);
            if (iterations < 1 || iterations > MaxIterations) throw Broken();
            var salt = new byte[16];
            Buffer.BlockCopy(head, 4, salt, 0, 16);
            return new RecordCrypto(MakeKey(password, salt, iterations));
        }

        private static int ReadRecords(BinaryReader reader, Stream stream, RecordCrypto crypto, Action<Item> found)
        {
            for (int count = 0; ; count++)
            {
                byte[] size = reader.ReadBytes(4);
                if (size.Length < 4) throw Broken();
                int length = BitConverter.ToInt32(size, 0);
                if (length <= 0 || length > MaxRecordLength || length > stream.Length - stream.Position) throw Broken();
                byte[] plain;
                try { plain = crypto.Decrypt(reader.ReadBytes(length)); }
                catch (Exception e) when (e is InvalidDataException || e is CryptographicException)
                {
                    if (count == 0) throw new WrongPasswordException();
                    throw Broken();
                }
                using (var r = new BinaryReader(new MemoryStream(plain), Encoding.UTF8))
                {
                    byte kind = r.ReadByte();
                    if (r.ReadInt32() != count) throw Broken();
                    if (kind == EndRecord) return count;
                    if (kind != ItemRecord) throw new InvalidDataException("新しい coppe で書き出したファイルです。coppe を更新してください。");
                    found(new Item { Clip = Clip.Read(r), Png = ReadBytes(r), Thumb = ReadBytes(r) });
                }
            }
        }

        private static Exception Broken() => new InvalidDataException("ファイルが壊れているか、途中で切れています。");

        private static void WriteRecord(Stream stream, RecordCrypto crypto, Action<BinaryWriter> write)
        {
            byte[] plain;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                write(w);
                w.Flush();
                plain = ms.ToArray();
            }
            byte[] data = crypto.Encrypt(plain);
            stream.Write(BitConverter.GetBytes(data.Length), 0, 4);
            stream.Write(data, 0, data.Length);
        }

        private static void WriteBytes(BinaryWriter w, byte[] data)
        {
            w.Write(data == null ? 0 : data.Length);
            if (data != null) w.Write(data);
        }

        private static byte[] ReadBytes(BinaryReader r)
        {
            int length = r.ReadInt32();
            return length == 0 ? null : r.ReadBytes(length);
        }

        /// <summary>総当たりで試しにくいよう、わざと時間のかかる計算をする。1秒前後かかるので、画面のスレッドでは呼ばないこと。</summary>
        private static byte[] MakeKey(string password, byte[] salt, int iterations)
        {
            // 同じ文字でも入力のしかたで内部の形が違うことがあるので、そろえる
            byte[] secret = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
            byte[] root;
#if NET
            root = Rfc2898DeriveBytes.Pbkdf2(secret, salt, iterations, HashAlgorithmName.SHA256, 32);
#else
            using (var derive = new Rfc2898DeriveBytes(secret, salt, iterations, HashAlgorithmName.SHA256)) root = derive.GetBytes(32);
#endif
            var key = new byte[RecordCrypto.KeySize];
            using (var hmac = new HMACSHA256(root))
            {
                Buffer.BlockCopy(hmac.ComputeHash(new byte[] { 1 }), 0, key, 0, 32);
                Buffer.BlockCopy(hmac.ComputeHash(new byte[] { 2 }), 0, key, 32, 32);
            }
            return key;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
