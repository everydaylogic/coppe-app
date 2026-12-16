using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Koppe.Windows
{
    /// <summary>後から足せる、高精度の読み取りの部品（モデルのファイル1つ）。koppe.exe の隣か、データの場所に置く。</summary>
    internal static class FinePart
    {
        public const string FileName = "koppe-read.onnx";

        private static string _added, _beside;

        public static void Open(string directory)
        {
            _added = Path.Combine(directory, FileName);
            _beside = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), FileName);
        }

        /// <summary>入っている場所。なければ null。</summary>
        public static string Find() => new[] { _beside, _added }.FirstOrDefault(p => p != null && File.Exists(p));

        /// <summary>選んだファイルを入れる。動かなければ入れずに、理由の文を返す。時間がかかるので、UI スレッドからは呼ばない。</summary>
        public static string Add(string file)
        {
            if (!LooksRight(file)) return "koppe の部品ではないようです。「" + FileName + "」を選んでください。";
            string temporary = _added + ".tmp";
            try
            {
                File.Copy(file, temporary, true);
                using (var reader = new ImageReader(true, temporary))
                    if (!reader.IsFine()) return "このパソコンでは動きませんでした。今までの読み取りのまま使えます。";
                File.Delete(_added);
                File.Move(temporary, _added);
                return null;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        public static void Remove()
        {
            File.Delete(_added);
            File.Delete(_beside);
        }

        /// <summary>関係のない大きなファイルを読み込まないよう、終わりの方にある出典の名前を確かめる。</summary>
        private static bool LooksRight(string file)
        {
            using (FileStream stream = File.OpenRead(file))
            {
                if (stream.Length < 1000000 || stream.Length > 200000000) return false;
                var end = new byte[100000];
                stream.Seek(-end.Length, SeekOrigin.End);
                int count = stream.Read(end, 0, end.Length);
                return Encoding.UTF8.GetString(end, 0, count).Contains("NDLOCR-Lite");
            }
        }
    }
}
