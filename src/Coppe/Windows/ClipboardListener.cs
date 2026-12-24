using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Coppe.Core;

namespace Coppe.Windows
{
    /// <summary>
    /// コピーを見張って、中身を読む。クリップボードには最新の1件しかないので、読むのが遅れると前のコピーは取り戻せない。
    /// ディスクが待たされるなどして画面が固まっていても読めるように、専用のスレッドで動かし、読んだものは CopyInbox に入れる。
    /// こちらから UIスレッドを待つことはない（お互いに待つと固まるため）。
    /// </summary>
    internal sealed class ClipboardListener
    {
        // パスワード管理アプリなどが付ける「記録しないで」の目印と、coppe が置いたものの目印
        private static readonly uint[] SkipFormats =
        {
            Native.RegisterClipboardFormat(ClipboardWriter.OwnFormat),
            Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
            Native.RegisterClipboardFormat("Clipboard Viewer Ignore"),
        };

        private readonly CopyInbox _inbox;
        private readonly Settings _settings;
        private readonly Func<byte[], byte[]> _encrypt;
        private readonly Action _arrived;
        private Thread _thread;
        private Dispatcher _dispatcher;

        // ここから下は、専用のスレッドだけが触る
        private DispatcherTimer _timer;
        private IntPtr _hwnd;
        private int _waitStart, _round;

        /// <param name="encrypt">どのスレッドからでも呼べること。</param>
        /// <param name="arrived">inbox に入れた後に呼ぶ。どのスレッドから呼ばれるかは決まっていない。</param>
        public ClipboardListener(CopyInbox inbox, Settings settings, Func<byte[], byte[]> encrypt, Action arrived)
        {
            _inbox = inbox;
            _settings = settings;
            _encrypt = encrypt;
            _arrived = arrived;
        }

        /// <summary>見張り始める。見張れなければ false。</summary>
        public bool Start()
        {
            bool listening = false;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                try
                {
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    _dispatcher.UnhandledException += (s, e) => { Log.Write(e.Exception); e.Handled = true; };     // 1回の失敗で coppe を終わらせない
                    _timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
                    _timer.Tick += (s, e) => Capture();
                    var window = new HwndSource(new HwndSourceParameters("coppe コピー") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) });     // HWND_MESSAGE
                    window.AddHook(OnMessage);
                    _hwnd = window.Handle;
                    listening = Native.AddClipboardFormatListener(_hwnd);
                }
                catch (Exception e) { Log.Write(e); }
                finally { ready.Set(); }
                if (!listening) return;
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Warm));
                Dispatcher.Run();       // 終わるときに、見えないウィンドウも片付く
            }) { IsBackground = true, Name = "coppe copies" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();
            return listening;
        }

        /// <summary>
        /// まだ読んでいないコピーがあれば、すぐに読む。コピー元の返事が遅いと読み終わらないので、待つのは milliseconds まで。
        /// 間に合わなくても、読めたときに arrived が呼ばれる。
        /// </summary>
        public void ReadNow(int milliseconds)
        {
            if (_dispatcher == null) return;    // 始める前
            // コピーの知らせは先に届いているので、それより後に動く
            _dispatcher.InvokeAsync(() => { if (_timer.IsEnabled) Capture(); }, DispatcherPriority.Send).Wait(TimeSpan.FromMilliseconds(milliseconds));
        }

        /// <summary>見張りをやめる。読んでいる途中でも、milliseconds より長くは待たない。</summary>
        public void Stop(int milliseconds)
        {
            if (_dispatcher == null) return;
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            _thread.Join(milliseconds);
        }

        private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_CLIPBOARDUPDATE) OnChanged();
            return IntPtr.Zero;
        }

        private void OnChanged()
        {
            _timer.Stop();
            // 記録しないものは、中身を読む前にここで弾く。前面のアプリは変わっていくので、後回しにしない
            if (Skip()) return;
            if (_settings.IsExcluded(ProcessName(Native.GetClipboardOwner()))) return;
            if (_settings.IsExcluded(ProcessName(Native.GetForegroundWindow()))) return;

            // 少し待ってから読む。1回のコピーで何度か通知が来るアプリがあるため。
            // 早く読みすぎると、まだ書き終えていないコピー元のアプリの邪魔をしてしまう（20ミリ秒では実際に起きた）。
            _round = _inbox.Round;
            _waitStart = Environment.TickCount;
            Later(50);
        }

        private static bool Skip()
        {
            foreach (uint format in SkipFormats)
                if (Native.IsClipboardFormatAvailable(format)) return true;
            return false;
        }

        private void Later(int milliseconds)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            _timer.Start();
        }

        /// <summary>
        /// 読む手順を一度通しておく。初回は準備に時間がかかり、その間に次のコピーがあると、
        /// 起動して最初の1件を取りこぼすため。読んだ内容は記録しない。
        /// </summary>
        private void Warm()
        {
            // 暗号化と、同じ内容かどうかの計算も、初回は準備に時間がかかる
            _encrypt(new byte[1]);
            ClipStore.HashBytes(new byte[1]);
            try
            {
                ClipText.IsUrl(ClipboardReader.Read(_hwnd).Text ?? "");
                ProcessName(Native.GetForegroundWindow());
            }
            catch (ExternalException) { }   // 準備なので、読めなくても構わない
        }

        private void Capture()
        {
            _timer.Stop();
            // 待っている間に、記録しないものに変わったかもしれない
            if (Skip()) return;
            int waited = unchecked(Environment.TickCount - _waitStart);
            try
            {
                Take(ClipboardReader.Read(_hwnd));
            }
            catch (ExternalException e)
            {
                // 他のアプリが使っている。次のコピーで上書きされる前に読めるよう、初めは短い間隔でやり直す
                if (waited < 10000) Later(waited < 1000 ? 30 : 200);
                else Log.Write(e);
            }
            catch (Exception e) when (e is OutOfMemoryException || e is OverflowException || e is NotSupportedException || e is ArgumentException)
            {
                if (waited < 3000) Later(200);
                else Log.Write(e);
            }
        }

        private void Take(ClipboardReader found)
        {
            var item = new Copied { AtUtc = DateTime.UtcNow, Sequence = found.Sequence, Round = _round };
            if (found.Png != null || found.Bitmap != null)
            {
                item.Kind = ClipKind.Image;
                // 大きな画像は時間がかかる。待たずに次のコピーに備える
                Task.Run(() => AddImage(item, found.Png, found.Bitmap));
            }
            else if (found.Files != null)
            {
                if (found.Files.Length == 0) return;
                item.Kind = ClipKind.Files;
                item.Text = string.Join("\n", found.Files);
                if (found.Files.Length == 1 && Clip.LooksLikeImageFile(found.Files[0])) Task.Run(() => AddImageFile(item));
                else Add(item);
            }
            else if (!string.IsNullOrWhiteSpace(found.Text) && found.Text.Length <= ClipStore.MaxTextLength)
            {
                item.Kind = ClipText.IsUrl(found.Text) ? ClipKind.Url : ClipKind.Text;
                item.Text = found.Text;
                Add(item);
            }
        }

        private void Add(Copied item)
        {
            int dropped = _inbox.Add(item);
            if (dropped > 0) Log.Write(new InvalidOperationException("保存が追いつかず、古いコピーを " + dropped + " 件あきらめた"));
            _arrived();
        }

        private void AddImage(Copied item, byte[] png, BitmapSource bitmap)
        {
            try
            {
                if (png == null) png = ImageTools.ToPng(bitmap);
                else bitmap = ImageTools.FromPng(png);
                item.Hash = ImageTools.PixelHash(bitmap);
                item.Width = bitmap.PixelWidth;
                item.Height = bitmap.PixelHeight;
                item.Png = _encrypt(png);
                item.Thumb = _encrypt(ImageTools.ToPng(ImageTools.Shrink(bitmap, 240, 160)));
                Add(item);
            }
            catch (Exception e) { Log.Write(e); }
            finally { ImageTools.ReleaseMemoryLater(); }
        }

        /// <summary>
        /// 1つだけコピーした画像ファイル。サムネイルを作って、画像タブにも出す。中身は元の場所から読むので、保存しない。
        /// 大きすぎる、読めないなど、サムネイルを作れなければ、ふつうのファイルとして入れる。
        /// </summary>
        private void AddImageFile(Copied item)
        {
            try
            {
                var info = new FileInfo(item.Text);
                if (info.Exists && info.Length > 0 && info.Length <= Clip.MaxImageFileBytes)
                {
                    BitmapSource thumb = ImageTools.ThumbFromFile(item.Text, 240, 160, out int width, out int height);
                    byte[] data = _encrypt(ImageTools.ToPng(thumb));
                    item.Width = width;
                    item.Height = height;
                    item.Thumb = data;
                }
            }
            catch (Exception e) { Log.Write(e); }       // 壊れた画像や、対応していない形式
            finally { ImageTools.ReleaseMemoryLater(); }
            Add(item);
        }

        private static string ProcessName(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            try
            {
                using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is Win32Exception)
            {
                return null;    // すでに終了している
            }
        }
    }
}
