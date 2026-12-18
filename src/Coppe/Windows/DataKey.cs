using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// 暗号化の鍵。Windows のログインユーザーにひも付けて key.dat に保存する（DPAPI）。
    /// ファイルを他のPCや他のユーザーに持っていっても開けない。
    /// </summary>
    internal static class DataKey
    {
        private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("coppe history key v1");

        /// <summary>鍵を読む。なければ作る。鍵が使えないときは古いデータを退避し、その場所を movedTo に返す。</summary>
        public static byte[] LoadOrCreate(string directory, out string movedTo)
        {
            movedTo = null;
            string path = Path.Combine(directory, "key.dat");
            if (File.Exists(path))
            {
                try
                {
                    byte[] key = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                    if (key.Length == RecordCrypto.KeySize) return key;
                }
                catch (CryptographicException e)
                {
                    Log.Write(e);
                }
            }

            if (File.Exists(path) || File.Exists(Path.Combine(directory, "history.dat")))
            {
                // 読めないデータも勝手に消さない
                movedTo = Path.Combine(directory, "old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                Directory.CreateDirectory(movedTo);
                foreach (string name in new[] { "key.dat", "history.dat" })
                    if (File.Exists(Path.Combine(directory, name)))
                        File.Move(Path.Combine(directory, name), Path.Combine(movedTo, name));
                if (Directory.Exists(Path.Combine(directory, "images")))
                    Directory.Move(Path.Combine(directory, "images"), Path.Combine(movedTo, "images"));
            }

            byte[] created = RecordCrypto.NewKey();
            File.WriteAllBytes(path, ProtectedData.Protect(created, Entropy, DataProtectionScope.CurrentUser));
            return created;
        }
    }
}
