using System;
using System.IO;
using System.Security.Cryptography;

namespace Coppe.Core
{
    /// <summary>
    /// データの暗号化。AES-256-CBC で暗号化し、HMAC-SHA256 で改ざんと破損を検出する。
    /// 形は [IV 16][暗号文][MAC 32]。
    /// </summary>
    public sealed class RecordCrypto
    {
        public const int KeySize = 64;
        private const int IvSize = 16;
        private const int MacSize = 32;

        private readonly byte[] _encKey = new byte[32];
        private readonly byte[] _macKey = new byte[32];

        public RecordCrypto(byte[] key)
        {
            if (key == null || key.Length != KeySize) throw new ArgumentException("鍵の長さが違います", nameof(key));
            Buffer.BlockCopy(key, 0, _encKey, 0, 32);
            Buffer.BlockCopy(key, 32, _macKey, 0, 32);
        }

        public static byte[] NewKey()
        {
            var key = new byte[KeySize];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            return key;
        }

        public byte[] Encrypt(byte[] plain)
        {
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = _encKey;
                aes.GenerateIV();

                byte[] cipher;
                using (var enc = aes.CreateEncryptor())
                    cipher = enc.TransformFinalBlock(plain, 0, plain.Length);

                var result = new byte[IvSize + cipher.Length + MacSize];
                Buffer.BlockCopy(aes.IV, 0, result, 0, IvSize);
                Buffer.BlockCopy(cipher, 0, result, IvSize, cipher.Length);
                using (var hmac = new HMACSHA256(_macKey))
                {
                    byte[] mac = hmac.ComputeHash(result, 0, IvSize + cipher.Length);
                    Buffer.BlockCopy(mac, 0, result, IvSize + cipher.Length, MacSize);
                }
                return result;
            }
        }

        /// <summary>復号する。壊れている、または鍵が違う場合は InvalidDataException。</summary>
        public byte[] Decrypt(byte[] data)
        {
            int cipherLength = data.Length - IvSize - MacSize;
            if (cipherLength <= 0 || cipherLength % 16 != 0) throw new InvalidDataException("データの長さが不正です");

            using (var hmac = new HMACSHA256(_macKey))
            {
                byte[] mac = hmac.ComputeHash(data, 0, IvSize + cipherLength);
                int diff = 0;
                for (int i = 0; i < MacSize; i++) diff |= mac[i] ^ data[IvSize + cipherLength + i];
                if (diff != 0) throw new InvalidDataException("データが壊れているか、鍵が違います");
            }

            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = _encKey;
                var iv = new byte[IvSize];
                Buffer.BlockCopy(data, 0, iv, 0, IvSize);
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor())
                    return dec.TransformFinalBlock(data, IvSize, cipherLength);
            }
        }
    }
}
