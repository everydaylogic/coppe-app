using System.Reflection;
using Microsoft.Win32;

namespace Koppe.Windows
{
    /// <summary>パソコンの起動時に始める設定。このユーザーの分だけで、管理者権限は使わない。</summary>
    internal static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "koppe";

        private static string Command => "\"" + Assembly.GetExecutingAssembly().Location + "\"";

        public static bool IsEnabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(Name) != null;
            }
        }

        public static void Set(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(Name, Command);
                else key.DeleteValue(Name, false);
            }
        }

        /// <summary>exe を別の場所に移した場合に、登録を今の場所に直す。</summary>
        public static void Refresh()
        {
            if (IsEnabled) Set(true);
        }
    }
}
