using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>画面の、選択できない文字を囲んでコピーする。</summary>
    internal sealed class ScreenText
    {
        private readonly ClipStore _store;
        private readonly IntPtr _owner;
        private readonly Action<string, string> _notify;
        private readonly Func<IntPtr, Clip, bool> _show;
        private bool _busy;

        /// <param name="show">読み取った後に、一覧をもう一度出す。出せなければ false を返す。</param>
        public ScreenText(ClipStore store, IntPtr owner, Action<string, string> notify, Func<IntPtr, Clip, bool> show)
        {
            _store = store;
            _owner = owner;
            _notify = notify;
            _show = show;
        }

        /// <param name="target">囲み終わったら戻る先。なければ IntPtr.Zero。</param>
        public async void Start(IntPtr target)
        {
            if (_busy) return;
            _busy = true;
            ImageReader reader = null;
            try
            {
                await Task.Delay(120);      // パネルやメニューが画面から消えるのを待つ
                BitmapSource screen = Capture(out Box area);
                // 囲んでいる間に、読み取る準備をしておく
                Task<ImageReader> starting = Task.Run(() => new ImageReader(false));
                var picked = new TaskCompletionSource<BitmapSource>();
                var window = new RegionWindow(screen, area);
                window.Finished += part => picked.TrySetResult(part);
                window.Open();
                BitmapSource region = await picked.Task;
                if (target != IntPtr.Zero && Native.IsWindow(target)) ForegroundWindow.Activate(target);
                reader = await starting;
                if (region == null) return;

                int start = Environment.TickCount;
                Task<string> reading = Task.Run(() => reader.Read(ImageTools.ToPng(region)));
                if (await Task.WhenAny(reading, Task.Delay(2500)) != reading) _notify("読み取っています…", "終わったらお知らせします。");
                string text = await reading;
                if (string.IsNullOrWhiteSpace(text))
                {
                    _notify("文字が見つかりませんでした", "少し広めに囲むか、画面を拡大してからお試しください。");
                    return;
                }
                ClipKind kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
                bool had = _store.HasText(kind, text);
                Clip clip = _store.AddText(kind, text, DateTime.UtcNow);
                await ClipboardWriter.SetAsync(_owner, clip, _store);
                // 間違いに気付いて直せるよう、一覧をもう一度出す。時間がかかって、待つ間に別のことを始めていたら、邪魔をしない
                if ((unchecked(Environment.TickCount - start) < 2500 || !UsedSince(start + 1000)) && _show(target, had ? null : clip)) return;
                _notify(text.Any(char.IsDigit) ? "読み取ってコピーしました（数字は見直してください）" : "読み取ってコピーしました", ClipText.Head(text, 200));
            }
            catch (NoReaderException)
            {
                _notify("文字を読み取れません", "Windows に読み取りの部品が入っていません。Windows の設定の「言語と地域」で、日本語の「光学式文字認識」を追加してください。");
            }
            catch (Exception e)
            {
                Log.Write(e);
                _notify("文字を読み取れませんでした", "もう一度お試しください。");
            }
            finally
            {
                reader?.Dispose();
                _busy = false;
                ImageTools.ReleaseMemoryLater();
            }
        }

        /// <summary>その時刻より後に、キーかマウスを使ったか。</summary>
        private static bool UsedSince(int tick)
        {
            var last = new Native.LASTINPUTINFO { Size = 8 };
            return Native.GetLastInputInfo(ref last) && unchecked(last.Tick - tick) > 0;
        }

        /// <summary>今の画面全体。画面が複数あるときは、全部をまとめた1枚。</summary>
        private static BitmapSource Capture(out Box area)
        {
            int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77);      // SM_XVIRTUALSCREEN から
            int width = Native.GetSystemMetrics(78), height = Native.GetSystemMetrics(79);
            area = new Box(left, top, left + width, top + height);
            IntPtr screen = Native.GetDC(IntPtr.Zero), memory = Native.CreateCompatibleDC(screen), bitmap = Native.CreateCompatibleBitmap(screen, width, height);
            try
            {
                IntPtr old = Native.SelectObject(memory, bitmap);
                bool copied = Native.BitBlt(memory, 0, 0, width, height, screen, left, top, 0x40CC0020);    // SRCCOPY | CAPTUREBLT
                Native.SelectObject(memory, old);
                if (!copied) throw new ExternalException("画面を写せない");
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                Native.DeleteObject(bitmap);
                Native.DeleteDC(memory);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }
}
