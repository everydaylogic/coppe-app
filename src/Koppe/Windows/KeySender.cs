using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Koppe.Windows
{
    /// <summary>キー入力を送る。</summary>
    internal static class KeySender
    {
        /// <summary>koppe が送ったキーの目印。自分のフックで無視するために使う。</summary>
        public static readonly UIntPtr Marker = new UIntPtr(0x4B4F5050);   // "KOPP"

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 1;
        private const uint KEYEVENTF_KEYUP = 2;
        private const ushort VK_UNASSIGNED = 0xE8;
        private const ushort VK_V = 0x56;

        private static readonly int[] ModifierKeys =
        {
            Native.VK_LMENU, Native.VK_RMENU, Native.VK_LCONTROL, Native.VK_RCONTROL,
            Native.VK_LSHIFT, Native.VK_RSHIFT, Native.VK_LWIN, Native.VK_RWIN,
        };

        public static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>
        /// 何も割り当てのないキーを送る。Alt だけを押して離したと見なされ、
        /// 元のアプリのメニューが開いてしまうのを防ぐ。
        /// </summary>
        public static void SendNeutralKey()
        {
            Send(Key(VK_UNASSIGNED, false), Key(VK_UNASSIGNED, true));
        }

        public static void SendEmptyMouseInput()
        {
            var input = new Native.INPUT();     // type 0 はマウス
            input.u.mi.dwExtraInfo = Marker;
            Send(input);
        }

        /// <summary>
        /// target を前面にして Ctrl+V を送る。前面にできなければ何も送らず false。
        /// </summary>
        public static async Task<bool> PasteIntoAsync(IntPtr target)
        {
            if (target == IntPtr.Zero || !Native.IsWindow(target)) return false;
            ForegroundWindow.Activate(target);

            // 修飾キーが残っていると Ctrl+Alt+V などになってしまうので、離されるのを待つ
            for (int i = 0; i < 30 && (AnyModifierDown() || Native.GetForegroundWindow() != target); i++)
                await Task.Delay(10);
            if (Native.GetForegroundWindow() != target) return false;

            bool ime = await ImeState.CommitAsync(target);
            var inputs = new List<Native.INPUT>();
            foreach (int vk in ModifierKeys)
                if (IsDown(vk)) inputs.Add(Key((ushort)vk, true));
            inputs.Add(Key(Native.VK_LCONTROL, false));
            inputs.Add(Key(VK_V, false));
            inputs.Add(Key(VK_V, true));
            inputs.Add(Key(Native.VK_LCONTROL, true));
            bool sent = Send(inputs.ToArray());
            if (ime)
            {
                await Task.Delay(60);
                ImeState.TurnOn(target);
            }
            return sent;
        }

        private static bool AnyModifierDown()
        {
            foreach (int vk in ModifierKeys) if (IsDown(vk)) return true;
            return false;
        }

        private static Native.INPUT Key(ushort vk, bool up)
        {
            var input = new Native.INPUT { type = INPUT_KEYBOARD };
            input.u.ki.wVk = vk;
            input.u.ki.wScan = (ushort)Native.MapVirtualKey(vk, 0);
            input.u.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
            if (vk == Native.VK_RMENU || vk == Native.VK_RCONTROL || vk == Native.VK_LWIN || vk == Native.VK_RWIN)
                input.u.ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
            input.u.ki.dwExtraInfo = Marker;
            return input;
        }

        private static bool Send(params Native.INPUT[] inputs)
        {
            return Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT))) == inputs.Length;
        }
    }
}
