using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// Alt などを押している間だけ、キー入力を coppe が受け取る。
    /// パネルを開いている間しか動かさないので、普段のキー入力には一切触れない。
    /// </summary>
    internal sealed class HoldKeyboard
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int VK_TAB = 0x09;
        private const uint WM_FINISHED = 0x8002;

        /// <summary>押されたままのキーの繰り返しは、長くてもこの間隔で届く。</summary>
        private const int RepeatGap = 1200;

        private readonly Dispatcher _dispatcher;
        private Session _session;

        public HoldKeyboard(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
        }

        /// <summary>キーが押された。引数は仮想キーコードと、押しっぱなしの繰り返しかどうか。</summary>
        public event Action<int, bool> KeyDown;

        /// <summary>修飾キーが離された。引数は押していた時間（ミリ秒）。</summary>
        public event Action<int> Released;

        /// <summary>Alt+Tab や Windows キーなど、別の操作に移った。</summary>
        public event Action Cancelled;

        public void Start(int modifiers, int mainKey, int startTick)
        {
            Stop();
            _session = new Session(this, modifiers, mainKey, startTick);
        }

        public void Stop()
        {
            _session?.Stop();
            _session = null;
        }

        /// <summary>
        /// 押したまま貼り付ける間だけ、離したかどうかの見回りを休む。coppe が一瞬だけ Alt を離した扱いにするため。
        /// 返したものの Released で、本当に指が離れたかが分かる。使い終わったら Dispose する。
        /// </summary>
        public IPause Pause() => _session?.Pause();

        public interface IPause : IDisposable
        {
            bool Released { get; }
        }

        public static bool ModifiersDown(int modifiers)
        {
            if ((modifiers & Settings.ModAlt) != 0 && !KeySender.IsDown(Native.VK_MENU)) return false;
            if ((modifiers & Settings.ModCtrl) != 0 && !KeySender.IsDown(Native.VK_CONTROL)) return false;
            if ((modifiers & Settings.ModShift) != 0 && !KeySender.IsDown(Native.VK_SHIFT)) return false;
            return true;
        }

        private sealed class Session
        {
            private readonly HoldKeyboard _owner;
            private readonly int _modifiers;
            private readonly int _mainKey;
            private readonly int _startTick;
            private readonly HashSet<int> _down = new HashSet<int>();   // フックのスレッドだけが触る
            private readonly Native.HookProc _proc;
            private readonly DispatcherTimer _watch;
            private volatile bool _finished;
            private volatile uint _threadId;
            private volatile int _lastEvent;
            private volatile int _lastHeld;     // 修飾キーが押されているのを、最後に確かめた時刻
            private bool _firstPress;       // 呼び出しに使ったキーが、まだ押されたまま
            private volatile bool _paused, _released;

            public IPause Pause()
            {
                _paused = true;
                return new PauseToken(this);
            }

            private sealed class PauseToken : IPause
            {
                private readonly Session _session;
                public PauseToken(Session session) { _session = session; }
                public bool Released => _session._released || _session._finished;
                public void Dispose() { _session._paused = false; }
            }

            public Session(HoldKeyboard owner, int modifiers, int mainKey, int startTick)
            {
                _owner = owner;
                _modifiers = modifiers;
                _mainKey = mainKey;
                _startTick = _lastHeld = startTick;
                _proc = OnKey;

                // フックは専用スレッドで動かす。画面の描画中でもキー入力を待たせないため。
                var ready = new ManualResetEventSlim();
                var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "coppe keyboard" };
                thread.Start();
                ready.Wait(500);

                // フックを付ける前に離された場合や、フックが外された場合の備え
                _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input,
                    (s, e) => CheckReleased(), owner._dispatcher);
                _watch.Start();
            }

            private void Run(ManualResetEventSlim ready)
            {
                Native.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);    // メッセージを受け取れる状態にする
                _threadId = Native.GetCurrentThreadId();
                IntPtr hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
                // 呼び出しに使ったキーは、ふつうまだ押されている。素早く離されていれば数えない。
                if (KeySender.IsDown(_mainKey))
                {
                    _down.Add(_mainKey);
                    _firstPress = true;
                }
                // ここまでの間に、もう離されていることがある。いつ離したかは分からないが、すぐ離したのは確か。
                // 後から気づいた時刻で数えると、coppe が重いときに「長く押した」と取り違えて、勝手に貼り付けてしまう。
                if (hook != IntPtr.Zero && !ModifiersDown(_modifiers)) Finish(0);
                ready.Set();
                if (hook == IntPtr.Zero) return;

                while (Native.GetMessage(out Native.MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == WM_FINISHED)
                    {
                        if (_down.Count == 0) break;
                        Native.SetTimer(IntPtr.Zero, IntPtr.Zero, 500, IntPtr.Zero);
                    }
                    else if (msg.message == Native.WM_TIMER && Idle() > RepeatGap) break;
                }
                Native.UnhookWindowsHookEx(hook);
            }

            private int Idle() => unchecked(Environment.TickCount - _lastEvent);

            /// <summary>
            /// 知らせるのをやめる。フックは、押されたままのキーが離されるまで残す。
            /// すぐ外すと、繰り返し入力の「v」が貼り付け先や検索欄に入ってしまうため。
            /// </summary>
            private void Detach()
            {
                _lastEvent = Environment.TickCount;
                _finished = true;
                if (_threadId != 0) Native.PostThreadMessage(_threadId, WM_FINISHED, IntPtr.Zero, IntPtr.Zero);
            }

            public void Stop()
            {
                _watch.Stop();
                if (!_finished) Detach();
            }

            private void CheckReleased()
            {
                if (_finished || _paused) return;
                if (ModifiersDown(_modifiers)) { _lastHeld = Environment.TickCount; return; }
                // パソコンがとても重いと、離した知らせがフックに届かないことがある。気づいた時刻で数えると、
                // 短く押しただけなのに「長く押した」と取り違えて、勝手に貼り付けてしまう。確かめられた所までで数える。
                Finish(unchecked(_lastHeld - _startTick));
            }

            private void Finish(int held)
            {
                if (_finished) return;
                Detach();
                Post(() => _owner.Released?.Invoke(held));
            }

            private void Cancel()
            {
                Detach();
                Post(() => _owner.Cancelled?.Invoke());
            }

            private void Post(Action action)
            {
                _owner._dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (_owner._session == this) action();
                }));
            }

            private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
            {
                if (code < 0) return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);

                var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                int vk = (int)info.vkCode;
                bool down = wParam == (IntPtr)Native.WM_KEYDOWN || wParam == (IntPtr)Native.WM_SYSKEYDOWN;

                bool pass = info.dwExtraInfo == KeySender.Marker;

                if (!pass && !down && vk == _mainKey && _firstPress)
                {
                    // 最初に押したことは Windows も知っている。離したことも伝えないと、
                    // 他のアプリからは、このキーがずっと押されたままに見えてしまう。
                    _firstPress = false;
                    _down.Remove(vk);
                    if (_finished && _down.Count == 0) Native.PostThreadMessage(_threadId, WM_FINISHED, IntPtr.Zero, IntPtr.Zero);
                    return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                }

                if (!pass && !down && IsRequired(vk)) _released = true;
                if (!pass && down && IsRequired(vk)) _lastHeld = Environment.TickCount;     // 押しっぱなしの繰り返し

                if (_finished)
                {
                    if (!pass && down && !_down.Contains(vk))
                    {
                        // 別のキーが押されると、前のキーの繰り返しは止まる。もう待つ必要はない。
                        // 離した知らせを受け取り損ねていても、次の呼び出しを飲み込まないようにする。
                        _down.Clear();
                        Native.PostThreadMessage(_threadId, WM_FINISHED, IntPtr.Zero, IntPtr.Zero);
                    }
                    if (pass || !_down.Contains(vk) || Idle() > RepeatGap) return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    _lastEvent = Environment.TickCount;
                    if (!down && _down.Remove(vk) && _down.Count == 0)
                        Native.PostThreadMessage(_threadId, WM_FINISHED, IntPtr.Zero, IntPtr.Zero);
                    return (IntPtr)1;
                }

                if (!pass && IsModifier(vk))
                {
                    pass = true;
                    if (down && (vk == Native.VK_LWIN || vk == Native.VK_RWIN)) Cancel();
                    else if (!down && IsRequired(vk)) Finish(unchecked((int)info.time - _startTick));
                }
                else if (!pass && vk == VK_TAB)
                {
                    pass = true;
                    if (down) Cancel();
                }
                else if (!pass && vk >= 0xA6 && vk <= 0xB7)
                {
                    pass = true;    // 音量などのキー
                }

                if (pass) return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);

                if (down)
                {
                    bool repeat = !_down.Add(vk);
                    Post(() => _owner.KeyDown?.Invoke(vk, repeat));
                }
                else _down.Remove(vk);
                return (IntPtr)1;   // 元のアプリには渡さない
            }

            private bool IsRequired(int vk)
            {
                switch (vk)
                {
                    case Native.VK_MENU: case Native.VK_LMENU: case Native.VK_RMENU: return (_modifiers & Settings.ModAlt) != 0;
                    case Native.VK_CONTROL: case Native.VK_LCONTROL: case Native.VK_RCONTROL: return (_modifiers & Settings.ModCtrl) != 0;
                    case Native.VK_SHIFT: case Native.VK_LSHIFT: case Native.VK_RSHIFT: return (_modifiers & Settings.ModShift) != 0;
                }
                return false;
            }

            private static bool IsModifier(int vk)
            {
                return vk == Native.VK_SHIFT || vk == Native.VK_CONTROL || vk == Native.VK_MENU
                    || (vk >= Native.VK_LSHIFT && vk <= Native.VK_RMENU)
                    || vk == Native.VK_LWIN || vk == Native.VK_RWIN;
            }
        }
    }
}
