using System;
using System.Text;
using System.Threading.Tasks;

namespace Koppe.Windows
{
    /// <summary>他のアプリの日本語入力の状態。</summary>
    internal static class ImeState
    {
        private const uint WM_IME_CONTROL = 0x0283;
        private const int IMC_GETOPENSTATUS = 5, IMC_SETOPENSTATUS = 6;
        private const uint SMTO_ABORTIFHUNG = 2;

        /// <summary>オンなら true、オフなら false。分からなければ null。</summary>
        public static bool? IsOn(IntPtr hwnd)
        {
            if (!Control(hwnd, IMC_GETOPENSTATUS, 0, out IntPtr result)) return null;
            if (result != IntPtr.Zero) return true;
            // ブラウザなどは、オンのときもオフと答える。オフと信じてよいのは、Windows 標準の入力欄だけ。
            var name = new StringBuilder(256);
            Native.GetClassName(ForegroundWindow.FocusIn(hwnd), name, name.Capacity);
            return name.ToString().IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0 ? false : (bool?)null;
        }

        /// <summary>
        /// 変換の途中なら確定させる。途中のままだと Ctrl+V が日本語入力に横取りされ、貼り付かない。
        /// 途中かどうかを外から知る方法はないので、オンのときは一度オフにする（オフにすると確定される）。
        /// 戻り値が true なら、貼り付けた後に TurnOn でオンに戻すこと。
        /// </summary>
        public static async Task<bool> CommitAsync(IntPtr hwnd)
        {
            if (IsOn(hwnd) != true || !Control(hwnd, IMC_SETOPENSTATUS, 0, out _)) return false;
            await Task.Delay(40);
            return true;
        }

        public static void TurnOn(IntPtr hwnd)
        {
            Control(hwnd, IMC_SETOPENSTATUS, 1, out _);
        }

        private static bool Control(IntPtr hwnd, int command, int value, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (hwnd == IntPtr.Zero) return false;
            IntPtr ime = Native.ImmGetDefaultIMEWnd(ForegroundWindow.FocusIn(hwnd));
            return ime != IntPtr.Zero
                && Native.SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)command, (IntPtr)value, SMTO_ABORTIFHUNG, 100, out result) != IntPtr.Zero;
        }
    }
}
