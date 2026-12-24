using System;
using System.Collections.Generic;
using System.IO;

namespace Coppe.Core
{
    /// <summary>読み終えたコピー1件。履歴に入れるのに要るものが全部そろっている。</summary>
    public sealed class Copied
    {
        public ClipKind Kind;
        public string Text;

        /// <summary>画像のときだけ。Png と Thumb は EncryptImage の結果。1つだけコピーした画像ファイルは Thumb だけを持つ。</summary>
        public string Hash;
        public int Width, Height;
        public byte[] Png, Thumb;

        public DateTime AtUtc;

        /// <summary>読んだときのクリップボードの番号。</summary>
        public uint Sequence;

        /// <summary>コピーされたときの CopyInbox.Round。</summary>
        public int Round;

        /// <summary>初めて保存に失敗した時刻。</summary>
        internal DateTime? FailedUtc;

        public long Size => (Text?.Length ?? 0) * 2L + (Png?.Length ?? 0) + (Thumb?.Length ?? 0);

        internal Clip SaveTo(ClipStore store)
        {
            if (Kind == ClipKind.Image) return store.AddImage(Hash, Width, Height, Png, Thumb, AtUtc);
            if (Thumb != null) return store.AddImageFile(Text, Width, Height, Thumb, AtUtc);
            return store.AddText(Kind, Text, AtUtc);
        }
    }

    /// <summary>
    /// 読み終えて、まだ履歴に入れていないコピー。画面が固まっている間も、読む側はここに入れて次のコピーに備える。
    /// Add と Round はどのスレッドからでも呼べる。ほかは UIスレッドからだけ呼ぶこと。
    /// </summary>
    public sealed class CopyInbox
    {
        /// <summary>保存に失敗したら、初めの失敗からこの時間まではやり直す。</summary>
        private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(3);

        private readonly object _gate = new object();
        private readonly long _maxBytes;
        private List<Copied> _items = new List<Copied>();
        private long _bytes;
        private int _round;

        public CopyInbox(long maxBytes)
        {
            _maxBytes = maxBytes;
        }

        /// <summary>履歴をすべて消すたびに進む。消す前のコピーが、後から履歴に入らないようにするための番号。</summary>
        public int Round { get { lock (_gate) return _round; } }

        /// <summary>入れる。たまりすぎたら、メモリを使いきらないように古いものから捨てて、捨てた数を返す。</summary>
        public int Add(Copied item)
        {
            lock (_gate)
            {
                if (item.Round != _round) return 0;
                _items.Add(item);
                _bytes += item.Size;
                int dropped = 0;
                while (_bytes > _maxBytes && _items.Count > 1)
                {
                    _bytes -= _items[0].Size;
                    _items.RemoveAt(0);
                    dropped++;
                }
                return dropped;
            }
        }

        /// <summary>まだ入れていないものと、読んでいる途中のものを、履歴に入れないことにする。</summary>
        public void Forget()
        {
            lock (_gate)
            {
                _round++;
                _items.Clear();
                _bytes = 0;
            }
        }

        /// <summary>
        /// たまっているものを、コピーした順に履歴へ入れる。ディスクに書けなかったものは残しておき、次に呼ばれたときにやり直す。
        /// 残っている数を返す。
        /// </summary>
        /// <param name="last">もうやり直せないとき（終了するとき）は true。</param>
        public int Save(ClipStore store, DateTime utcNow, bool last, Action<Copied, Clip> saved, Action<Exception> failed)
        {
            List<Copied> items;
            lock (_gate)
            {
                items = _items;
                _items = new List<Copied>();
                _bytes = 0;
            }
            var again = new List<Copied>();
            foreach (Copied item in items)
            {
                Clip clip;
                try { clip = item.SaveTo(store); }
                catch (Exception e)
                {
                    if (item.FailedUtc == null) item.FailedUtc = utcNow;
                    TimeSpan age = utcNow - item.FailedUtc.Value;
                    // 時計が戻されていたら（マイナス）、いつまでもやり直すことになるので、あきらめる
                    if (!last && IsDisk(e) && age >= TimeSpan.Zero && age < GiveUp) again.Add(item);
                    else failed(e);
                    continue;
                }
                saved(item, clip);
            }
            if (again.Count == 0) return 0;
            lock (_gate)
            {
                again.AddRange(_items);
                _items = again;
                _bytes = 0;
                foreach (Copied item in _items) _bytes += item.Size;
            }
            return again.Count;
        }

        public static bool IsDisk(Exception e) => e is IOException || e is UnauthorizedAccessException;
    }
}
