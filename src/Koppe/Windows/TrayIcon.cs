using System;
using System.Runtime.InteropServices;

namespace Koppe.Windows
{
    /// <summary>画面右下の常駐アイコン。</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        private const int NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 16;
        private const int IMAGE_ICON = 1;
        private const uint MF_SEPARATOR = 0x800;
        private const uint TPM_RETURNCMD = 0x100, TPM_BOTTOMALIGN = 0x20;
        public const int CallbackMessage = 0x8001;

        private readonly IntPtr _hwnd;
        private readonly IntPtr _icon;
        private string _tip = "koppe";

        public event Action Clicked;
        public event Action MenuRequested;

        public TrayIcon(IntPtr hwnd)
        {
            _hwnd = hwnd;
            // 32512 は、コンパイラがアプリのアイコンに付ける番号
            _icon = Native.LoadImage(Native.GetModuleHandle(null), (IntPtr)32512, IMAGE_ICON,
                Native.GetSystemMetrics(49), Native.GetSystemMetrics(50), 0);
            Add();
        }

        /// <summary>アイコンを出す。エクスプローラーが再起動したときも呼ぶ。</summary>
        public void Add()
        {
            Native.NOTIFYICONDATA d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
            Native.Shell_NotifyIcon(NIM_ADD, ref d);
        }

        public void SetTip(string tip)
        {
            _tip = tip;
            Native.NOTIFYICONDATA d = Data(NIF_TIP);
            Native.Shell_NotifyIcon(NIM_MODIFY, ref d);
        }

        public void Notify(string title, string text)
        {
            Native.NOTIFYICONDATA d = Data(NIF_INFO);
            d.szInfoTitle = title;
            d.szInfo = text;
            Native.Shell_NotifyIcon(NIM_MODIFY, ref d);
        }

        public void OnMessage(IntPtr lParam)
        {
            int message = (int)(lParam.ToInt64() & 0xFFFF);
            if (message == Native.WM_LBUTTONUP) Clicked?.Invoke();
            else if (message == Native.WM_RBUTTONUP) MenuRequested?.Invoke();
        }

        /// <summary>メニューを出し、選ばれた番号を返す。0 は選ばれなかった。null の項目は区切り線。</summary>
        public int ShowMenu(params string[] items)
        {
            IntPtr menu = Native.CreatePopupMenu();
            try
            {
                for (int i = 0; i < items.Length; i++)
                    Native.AppendMenu(menu, items[i] == null ? MF_SEPARATOR : 0, (UIntPtr)(uint)(i + 1), items[i]);
                Native.GetCursorPos(out Native.POINT p);
                Native.SetForegroundWindow(_hwnd);      // これがないと、外をクリックしてもメニューが閉じない
                return Native.TrackPopupMenu(menu, TPM_RETURNCMD | TPM_BOTTOMALIGN, p.X, p.Y, 0, _hwnd, IntPtr.Zero);
            }
            finally { Native.DestroyMenu(menu); }
        }

        private Native.NOTIFYICONDATA Data(int flags)
        {
            return new Native.NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf(typeof(Native.NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1,
                uFlags = flags,
                uCallbackMessage = CallbackMessage,
                hIcon = _icon,
                szTip = _tip,
                szInfo = "",
                szInfoTitle = "",
            };
        }

        public void Dispose()
        {
            Native.NOTIFYICONDATA d = Data(0);
            Native.Shell_NotifyIcon(NIM_DELETE, ref d);
        }
    }
}
