using System;
using System.IO;

namespace Koppe.Windows
{
    /// <summary>エラーの記録。コピーした内容は書かない。</summary>
    internal static class Log
    {
        private const long MaxSize = 200 * 1024;
        private static readonly object Gate = new object();
        private static string _path;

        public static void Open(string directory)
        {
            _path = Path.Combine(directory, "error.log");
        }

        public static void Write(Exception e)
        {
            if (_path == null) return;
            lock (Gate)
            {
                try
                {
                    if (File.Exists(_path) && new FileInfo(_path).Length > MaxSize) File.Delete(_path);
                    File.AppendAllText(_path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + e + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
