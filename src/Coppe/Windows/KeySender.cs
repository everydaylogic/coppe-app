using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Coppe.Windows
{
    /// <summary>キー入力を送る。</summary>
    internal static class KeySender
    {
        /// <summary>coppe が送ったキーの目印。自分のフックで無視するために使う。</summary>
        public static readonly UIntPtr Marker = new UIntPtr(0x4B4F5050);   // "KOPP"

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 1;
        private const uint KEYEVENTF_KEYUP = 2;
        private const ushort VK_UNASSIGNED = 0xE8;
        private const ushort VK_V = 0x56;
        private const ushort VK_RETURN = 0x0D;
        private const ushort VK_LEFT = 0x25;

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
        public static async Task<bool> PasteIntoAsync(IntPtr target, bool enter = false)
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
            AddPaste(inputs, enter);
            await WhileClipboardOpenAsync();
            bool sent = Send(inputs.ToArray());
            if (ime)
            {
                await Task.Delay(60);
                ImeState.TurnOn(target);
            }
            return sent;
        }

        /// <summary>
        /// Alt などを押したままの target に貼り付ける。いったん離した扱いにして Ctrl+V を送り、押している扱いに戻す。
        /// その間に本当に離されたら、戻さない。戻してしまうと、Alt が押されっぱなしの扱いになるため。
        /// </summary>
        public static async Task<bool> PasteWhileHeldAsync(IntPtr target, HoldKeyboard.IPause hold, bool enter)
        {
            if (Native.GetForegroundWindow() != target) return false;
            bool ime = await ImeState.CommitAsync(target);

            var held = new List<ushort>();
            foreach (int vk in ModifierKeys) if (IsDown(vk)) held.Add((ushort)vk);
            var inputs = new List<Native.INPUT> { Key(VK_UNASSIGNED, false), Key(VK_UNASSIGNED, true) };
            foreach (ushort vk in held) inputs.Add(Key(vk, true));
            AddPaste(inputs, enter);
            await WhileClipboardOpenAsync();
            bool sent = Send(inputs.ToArray());

            // すぐ戻すと、受け取ったときに Alt も押されていると見なすアプリがある
            await Task.Delay(60);
            if (held.Count > 0 && !hold.Released)
            {
                inputs.Clear();
                foreach (ushort vk in held) inputs.Add(Key(vk, false));
                inputs.Add(Key(VK_UNASSIGNED, false));
                inputs.Add(Key(VK_UNASSIGNED, true));
                Send(inputs.ToArray());
                await Task.Delay(30);
                // 戻すのと同時に離されていたら、離した扱いに直す
                if (hold.Released)
                    foreach (ushort vk in held) if (IsDown(vk)) Send(Key(vk, true));
            }
            if (ime) ImeState.TurnOn(target);
            return sent;
        }

        /// <summary>
        /// Ctrl+V を送る直前に、クリップボードが少しの間（4ms）続けて空いているのを見てから送る。開いているアプリがいれば、閉じるまで待つ（最長 150ms）。
        /// 空いたと見てから送るまでの間（貼り付け先を前に出す、日本語入力を確定するなど）に、変わったと知ったアプリが読みに来ていることがある。
        /// メモ帳などの入力欄は、開けないと貼り付けをあきらめてしまう。
        /// 読みに来るアプリは、開けなければ少し待ってやり直す。その待ちと coppe の待ちは、Windows の同じ時計の刻み（約15ms）で
        /// 一緒に目覚めるので、目覚めてすぐ送ると、ちょうど開かれた所に当たる。間を空けずに見続けて、目覚めた相手が開くのを捕まえる。
        /// 開いているかを見るだけで、自分では開かない（開くと、読みに来たアプリの邪魔をする）。
        /// 窓を持たずに開くアプリは見えないが、それは書いた後の確かめ（ClipboardWriter）で待っている。
        /// </summary>
        private static async Task WhileClipboardOpenAsync()
        {
            var waited = Stopwatch.StartNew();
            var quiet = Stopwatch.StartNew();
            while (waited.ElapsedMilliseconds < 150)
            {
                if (Native.GetOpenClipboardWindow() != IntPtr.Zero)
                {
                    await Task.Delay(1);
                    quiet.Restart();
                    continue;
                }
                if (quiet.Elapsed.TotalMilliseconds >= QuietMilliseconds) return;
                System.Threading.Thread.SpinWait(500);
            }
        }

        /// <summary>送る前に、続けて空いているのを見る時間。</summary>
        private const double QuietMilliseconds = 4;

        private static void AddPaste(List<Native.INPUT> inputs, bool enter)
        {
            inputs.Add(Key(Native.VK_LCONTROL, false));
            inputs.Add(Key(VK_V, false));
            inputs.Add(Key(VK_V, true));
            inputs.Add(Key(Native.VK_LCONTROL, true));
            if (!enter) return;
            inputs.Add(Key(VK_RETURN, false));
            inputs.Add(Key(VK_RETURN, true));
        }

        /// <summary>
        /// 貼った後、文字カーソルを ← で count 文字戻す。登録したものの {カーソル} の所で、続きを打てるように。
        /// 貼り付け先が前面でなくなっていたら、ほかの所を動かさないよう、何もしない。
        /// </summary>
        public static async Task MoveCaretBackAsync(IntPtr target, int count)
        {
            if (count <= 0 || count > Core.Inserts.MaxCursorBack) return;
            await Task.Delay(80);       // 貼り付けを読み終えてから
            if (Native.GetForegroundWindow() != target || AnyModifierDown()) return;
            var inputs = new List<Native.INPUT>();
            for (int i = 0; i < count; i++)
            {
                inputs.Add(Key(VK_LEFT, false));
                inputs.Add(Key(VK_LEFT, true));
            }
            Send(inputs.ToArray());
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
            if (vk == Native.VK_RMENU || vk == Native.VK_RCONTROL || vk == Native.VK_LWIN || vk == Native.VK_RWIN || vk == VK_LEFT)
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
