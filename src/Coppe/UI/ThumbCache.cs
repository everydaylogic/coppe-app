using System;
using System.Collections.Generic;
using System.Windows.Media;
using Coppe.Core;

namespace Coppe.UI
{
    /// <summary>
    /// パネルを開いている間だけ、読んだサムネイルを取っておく。
    /// 一覧を作り直すたびや、スクロールで行の部品が使い回されるたびに、ファイルを読んで復号して絵にし直さないように。
    /// 閉じたら捨てる（開いていない間にメモリを持ち続けないように）。
    /// サムネイルは一覧の読み込み（別のスレッド）から呼ばれるので、鍵をかけて使う。
    /// </summary>
    internal static class ThumbCache
    {
        private static readonly Dictionary<string, ImageSource> Thumbs = new Dictionary<string, ImageSource>();
        private static readonly object Gate = new object();

        /// <summary>捨てるたびに1つ進む。読んでいる途中で捨てられたら、読み終えた絵はしまわない（閉じた後に残さない）。</summary>
        private static int _generation;

        public static ImageSource Get(Clip clip, Func<ImageSource> read)
        {
            // 画像を直して上書きすると Hash が変わる。画像ファイルは Hash が場所で決まるので、
            // 中身を書き換えてコピーし直したときのために、コピーした時刻も入れる
            string key = clip.Id.ToString("N") + ":" + clip.Hash + ":" + clip.CopiedUtc.Ticks;
            int generation;
            lock (Gate)
            {
                if (Thumbs.TryGetValue(key, out ImageSource found)) return found;
                generation = _generation;
            }
            ImageSource made = read();
            if (made == null) return null;
            if (made.CanFreeze && !made.IsFrozen) made.Freeze();
            lock (Gate) if (generation == _generation) Thumbs[key] = made;
            return made;
        }

        public static void Clear()
        {
            lock (Gate)
            {
                Thumbs.Clear();
                _generation++;
            }
        }
    }
}
