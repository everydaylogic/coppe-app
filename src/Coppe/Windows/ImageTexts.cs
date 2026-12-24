using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>履歴の画像の中の文字を、裏で1枚ずつ読み取って検索できるようにする。</summary>
    internal sealed class ImageTexts
    {
        /// <summary>続けて読むと読み取り側のメモリが増えていくので、この枚数ごとに開き直す。</summary>
        private const int PerReader = 20;

        private readonly ClipStore _store;
        private readonly DispatcherTimer _timer;
        private readonly HashSet<Guid> _failed = new HashSet<Guid>();
        private bool _running, _noReader;

        public ImageTexts(ClipStore store, ClipboardWatcher watcher, Dispatcher dispatcher)
        {
            _store = store;
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
            _timer.Tick += (s, e) => Run();
            // コピーした直後は使っている最中なので、少し間を置く
            watcher.Added += clips => Later(1.5);
        }

        /// <summary>起動が落ち着いてから、前からある画像も読む。</summary>
        public void Begin() => Later(10);

        private void Later(double seconds)
        {
            if (_running || _noReader || Next() == null) return;
            _timer.Stop();
            _timer.Interval = TimeSpan.FromSeconds(seconds);
            _timer.Start();
        }

        private Clip Next() => _store.NextUnreadImage(c => _failed.Contains(c.Id));

        private async void Run()
        {
            _timer.Stop();
            if (_running) return;
            _running = true;
            ImageReader reader = null;
            int count = 0;
            try
            {
                for (Clip clip; (clip = Next()) != null; count++)
                {
                    if (count % PerReader == 0) { reader?.Dispose(); reader = null; }
                    try
                    {
                        Clip current = clip;
                        ImageReader with = reader ?? (reader = await Task.Run(() => new ImageReader(true)));
                        _store.SetImageText(clip, await Task.Run(() => with.Read(_store.ReadImage(current))));
                    }
                    catch (NoReaderException) { _noReader = true; return; }
                    catch (Exception e)
                    {
                        // 読めない画像があっても、ほかの画像は読む。次に起動したときにもう一度試す
                        Log.Write(e);
                        _failed.Add(clip.Id);
                        reader?.Dispose();
                        reader = null;
                    }
                }
            }
            finally
            {
                reader?.Dispose();
                _running = false;
            }
        }
    }
}
