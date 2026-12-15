using System;
using System.Text;
using System.Threading.Tasks;
using Accessibility;

namespace Koppe.Windows
{
    /// <summary>今使っているウィンドウと、その中の文字カーソルの位置。</summary>
    internal static class ForegroundWindow
    {
        /// <summary>貼り付け先になるウィンドウ。デスクトップやタスクバーなら IntPtr.Zero。</summary>
        public static IntPtr GetTarget()
        {
            IntPtr hwnd = Native.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return hwnd;
            var name = new StringBuilder(256);
            Native.GetClassName(hwnd, name, name.Capacity);
            switch (name.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "NotifyIconOverflowWindow":
                case "TopLevelWindowForOverflowXamlIsland":
                    return IntPtr.Zero;
            }
            return hwnd;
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

        /// <summary>文字カーソルの位置を画面の座標で返す。分からなければマウスの位置。</summary>
        public static Native.RECT GetCaret(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
            {
                var info = new Native.GUITHREADINFO();
                info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(info);
                uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
                if (Native.GetGUIThreadInfo(thread, ref info))
                {
                    if (info.hwndCaret != IntPtr.Zero && info.rcCaret.Bottom > info.rcCaret.Top)
                    {
                        var topLeft = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
                        var bottomRight = new Native.POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };
                        Native.ClientToScreen(info.hwndCaret, ref topLeft);
                        Native.ClientToScreen(info.hwndCaret, ref bottomRight);
                        return new Native.RECT { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y };
                    }

                    // ブラウザなど、独自に文字カーソルを描くアプリ。応答が遅いアプリは待たない。
                    IntPtr focus = info.hwndFocus != IntPtr.Zero ? info.hwndFocus : hwnd;
                    Task<Native.RECT?> task = Task.Run(() => AccessibleCaret(focus));
                    if (task.Wait(60) && task.Result != null) return task.Result.Value;
                }
            }

            Native.GetCursorPos(out Native.POINT p);
            return new Native.RECT { Left = p.X, Top = p.Y, Right = p.X, Bottom = p.Y };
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
