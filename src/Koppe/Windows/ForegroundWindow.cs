using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Accessibility;

namespace Koppe.Windows
{
    /// <summary>パネルを出す目安にする点が、何の位置か。</summary>
    internal enum Anchor
    {
        Caret,      // 文字カーソル
        Mouse,
        Center,     // 使っているウィンドウの中央
    }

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
        /// koppe より強い権限で動いているか（管理者として実行したアプリなど）。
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
        /// 文字カーソルの位置を画面の座標で返す。分からなければマウスの位置。
        /// マウスが別のウィンドウの上にあるときは、使っているウィンドウの中央。
        /// </summary>
        public static Native.RECT GetCaret(IntPtr hwnd, out Anchor kind)
        {
            kind = Anchor.Caret;
            Native.RECT window = default(Native.RECT);
            bool hasWindow = hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out window);
            if (hasWindow)
            {
                var info = new Native.GUITHREADINFO();
                info.cbSize = Marshal.SizeOf(info);
                uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
                if (Native.GetGUIThreadInfo(thread, ref info))
                {
                    if (info.hwndCaret != IntPtr.Zero && info.rcCaret.Bottom > info.rcCaret.Top)
                    {
                        var topLeft = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
                        var bottomRight = new Native.POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };
                        Native.ClientToScreen(info.hwndCaret, ref topLeft);
                        Native.ClientToScreen(info.hwndCaret, ref bottomRight);
                        var caret = new Native.RECT { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y };
                        if (Contains(window, caret.Left, caret.Bottom)) return caret;
                    }

                    // ブラウザなど、独自に文字カーソルを描くアプリ。応答が遅いアプリは待たない。
                    IntPtr focus = info.hwndFocus != IntPtr.Zero ? info.hwndFocus : hwnd;
                    Task<Native.RECT?> task = Task.Run(() => AccessibleCaret(focus));
                    if (task.Wait(60) && task.Result != null && Contains(window, task.Result.Value.Left, task.Result.Value.Bottom))
                        return task.Result.Value;
                }
            }

            Native.GetCursorPos(out Native.POINT p);
            kind = hasWindow && !Contains(window, p.X, p.Y) ? Anchor.Center : Anchor.Mouse;
            if (kind == Anchor.Center)
                p = new Native.POINT { X = (window.Left + window.Right) / 2, Y = (window.Top + window.Bottom) / 2 };
            return new Native.RECT { Left = p.X, Top = p.Y, Right = p.X, Bottom = p.Y };
        }

        /// <summary>そのウィンドウの中で、今キー入力を受け取っている部品。</summary>
        public static IntPtr FocusIn(IntPtr hwnd)
        {
            var info = new Native.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(info);
            uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
            return Native.GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero ? info.hwndFocus : hwnd;
        }

        private static bool Contains(Native.RECT r, int x, int y)
        {
            return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
        }

        private static Native.RECT? AccessibleCaret(IntPtr hwnd)
        {
            const uint OBJID_CARET = 0xFFFFFFF8;
            try
            {
                var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");     // IAccessible
                if (Native.AccessibleObjectFromWindow(hwnd, OBJID_CARET, ref iid, out object o) != 0) return null;
                if (!(o is IAccessible accessible)) return null;
                accessible.accLocation(out int left, out int top, out int width, out int height, 0);
                if (height <= 0 || (left == 0 && top == 0)) return null;
                return new Native.RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
            }
            catch (Exception)
            {
                return null;    // 位置が分からないだけなので、マウスの位置で代用する
            }
        }
    }
}
