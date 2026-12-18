using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Accessibility;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>今使っているウィンドウと、その中の文字カーソルの位置。</summary>
    internal static class ForegroundWindow
    {
        /// <summary>貼り付け先になるウィンドウ。タスクバーなら IntPtr.Zero。</summary>
        public static IntPtr GetTarget()
        {
            IntPtr hwnd = Native.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return hwnd;
            var name = new StringBuilder(256);
            Native.GetClassName(hwnd, name, name.Capacity);
            switch (name.ToString())
            {
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "NotifyIconOverflowWindow":
                case "TopLevelWindowForOverflowXamlIsland":
                    return IntPtr.Zero;
            }
            return hwnd;
        }

        /// <summary>デスクトップか。ファイルは貼れるが、文字や画像は貼れない。</summary>
        public static bool IsDesktop(IntPtr hwnd)
        {
            var name = new StringBuilder(256);
            Native.GetClassName(hwnd, name, name.Capacity);
            return name.ToString() == "Progman" || name.ToString() == "WorkerW";
        }

        public static bool Activate(IntPtr hwnd)
        {
            IntPtr current = Native.GetForegroundWindow();
            if (current == hwnd) return true;
            // 直前に入力を送ったアプリには切り替えが許されるため、動きのないマウス入力を1つ送っておく
            KeySender.SendEmptyMouseInput();
            if (Native.SetForegroundWindow(hwnd) && Native.GetForegroundWindow() == hwnd) return true;

            // Windows が切り替えを断った場合は、今のウィンドウの入力に一時的につないでから切り替える
            uint mine = Native.GetCurrentThreadId();
            uint other = Native.GetWindowThreadProcessId(current, out _);
            bool attached = other != 0 && other != mine && Native.AttachThreadInput(mine, other, true);
            Native.BringWindowToTop(hwnd);
            Native.SetForegroundWindow(hwnd);
            if (attached) Native.AttachThreadInput(mine, other, false);
            return Native.GetForegroundWindow() == hwnd;
        }

        /// <summary>
        /// 続けて貼るとき、改行を Enter キーで送るアプリか。LibreOffice と Excel。
        /// LibreOffice の文書は、貼り付けた文の最後の改行を捨てる。表計算は Enter で次のセルへ進む。どちらも Enter で送信されることはない。
        /// </summary>
        public static bool WantsEnterKey(IntPtr hwnd)
        {
            var name = new StringBuilder(256);
            Native.GetClassName(hwnd, name, name.Capacity);
            return name.ToString() == "SALFRAME" || name.ToString() == "XLMAIN";
        }

        /// <summary>
        /// coppe より強い権限で動いているか（管理者として実行したアプリなど）。
        /// Windows の決まりで、そういうアプリにはキー入力を送れない。
        /// </summary>
        public static bool RefusesInput(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
            IntPtr process = Native.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                int mine = IntegrityLevel(Native.GetCurrentProcess(), out _);
                int theirs = IntegrityLevel(process, out bool denied);
                return denied || theirs > mine;
            }
            finally { Native.CloseHandle(process); }
        }

        private static int IntegrityLevel(IntPtr process, out bool denied)
        {
            const uint TOKEN_QUERY = 8;
            const int TokenIntegrityLevel = 25, ERROR_ACCESS_DENIED = 5;
            denied = false;
            if (!Native.OpenProcessToken(process, TOKEN_QUERY, out IntPtr token))
            {
                denied = Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
                return -1;
            }
            IntPtr buffer = IntPtr.Zero;
            try
            {
                Native.GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int length);
                if (length <= 0) return -1;
                buffer = Marshal.AllocHGlobal(length);
                if (!Native.GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _)) return -1;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                byte count = Marshal.ReadByte(Native.GetSidSubAuthorityCount(sid));
                return Marshal.ReadInt32(Native.GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                Native.CloseHandle(token);
            }
        }

        /// <summary>
        /// パネルを出す目安の場所を、設定に合わせて画面の座標で返す。
        /// 自動なら文字カーソルの位置。分からなければマウスの位置。マウスが別のウィンドウの上にあるときは、使っているウィンドウの中央。
        /// </summary>
        public static Box GetAnchor(IntPtr hwnd, PanelPosition position, out Anchor kind)
        {
            bool hasWindow = hwnd != IntPtr.Zero & Native.GetWindowRect(hwnd, out Native.RECT r);
            var window = new Box(r.Left, r.Top, r.Right, r.Bottom);
            var middle = new Box(window.Left + window.Width / 2, window.Top + window.Height / 2, window.Left + window.Width / 2, window.Top + window.Height / 2);
            Native.GetCursorPos(out Native.POINT p);
            var mouse = new Box(p.X, p.Y, p.X, p.Y);

            if (position == PanelPosition.Center)
            {
                kind = Anchor.Center;
                return WorkArea(hasWindow ? middle : mouse, out _);
            }
            if (position == PanelPosition.Auto && hasWindow)
            {
                Box? caret = Caret(hwnd, window);
                if (caret != null)
                {
                    kind = Anchor.Caret;
                    return caret.Value;
                }
                if (!window.Contains(p.X, p.Y))
                {
                    kind = Anchor.Center;
                    return middle;
                }
            }
            kind = Anchor.Mouse;
            return mouse;
        }

        /// <summary>その場所がある画面の、タスクバーを除いた範囲と拡大率。</summary>
        public static Box WorkArea(Box at, out double scale)
        {
            IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = at.Left + at.Width / 2, Y = at.Top + at.Height / 2 }, 2);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            Native.GetMonitorInfo(monitor, ref info);
            scale = Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
            return new Box(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
        }

        /// <summary>文字カーソルの位置。分からなければ null。</summary>
        private static Box? Caret(IntPtr hwnd, Box window)
        {
            var info = new Native.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(info);
            uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
            if (!Native.GetGUIThreadInfo(thread, ref info)) return null;

            if (info.hwndCaret != IntPtr.Zero && info.rcCaret.Bottom > info.rcCaret.Top)
            {
                var topLeft = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
                var bottomRight = new Native.POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };
                Native.ClientToScreen(info.hwndCaret, ref topLeft);
                Native.ClientToScreen(info.hwndCaret, ref bottomRight);
                if (window.Contains(topLeft.X, bottomRight.Y)) return new Box(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
            }

            // ブラウザなど、独自に文字カーソルを描くアプリ。応答が遅いアプリは待たない。
            IntPtr focus = info.hwndFocus != IntPtr.Zero ? info.hwndFocus : hwnd;
            Task<Box?> task = Task.Run(() => AccessibleCaret(focus));
            return task.Wait(60) && task.Result != null && window.Contains(task.Result.Value.Left, task.Result.Value.Bottom) ? task.Result : null;
        }

        /// <summary>そのウィンドウの中で、今キー入力を受け取っている部品。</summary>
        public static IntPtr FocusIn(IntPtr hwnd)
        {
            var info = new Native.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(info);
            uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
            return Native.GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero ? info.hwndFocus : hwnd;
        }

        private static Box? AccessibleCaret(IntPtr hwnd)
        {
            const uint OBJID_CARET = 0xFFFFFFF8;
            try
            {
                var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");     // IAccessible
                if (Native.AccessibleObjectFromWindow(hwnd, OBJID_CARET, ref iid, out object o) != 0) return null;
                if (!(o is IAccessible accessible)) return null;
                accessible.accLocation(out int left, out int top, out int width, out int height, 0);
                if (height <= 0 || (left == 0 && top == 0)) return null;
                return new Box(left, top, left + width, top + height);
            }
            catch (Exception)
            {
                return null;    // 位置が分からないだけなので、マウスの位置で代用する
            }
        }
    }
}
