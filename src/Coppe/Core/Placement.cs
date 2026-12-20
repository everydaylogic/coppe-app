using System;

namespace Coppe.Core
{
    /// <summary>パネルを出す場所の設定。</summary>
    public enum PanelPosition
    {
        Auto,       // 文字カーソルの近く。分からなければマウスの近く
        Mouse,
        Center,     // 画面の中央
    }

    /// <summary>目安にする点が、何の位置か。</summary>
    public enum Anchor
    {
        Caret,      // 文字カーソル。書いている文字を隠さないようにする
        Mouse,
        Center,     // この点が真ん中に来るように出す
    }

    public enum PanelSize
    {
        Normal,
        Large,      // 一覧のまま、それぞれの続きまで見せる
        Easy,       // かんたんモード
        EasyLarge,  // かんたんモードの「もっと大きい」
    }

    public struct Box
    {
        public int Left, Top, Right, Bottom;

        public Box(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }

        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public bool Contains(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    /// <summary>パネルをどこに、どの大きさで出すかの計算。</summary>
    public static class Placement
    {
        public const int Width = 440, Height = 470, MinHeight = 320;

        /// <summary>タブにアイコンを出すときに広げる幅。タブが窮屈にならないように。</summary>
        public const int WideExtra = 30;

        private const int LargeWidth = 600, LargeHeight = 660, EasyWidth = 540, EasyHeight = 556;

        /// <summary>かんたんモードの「もっと大きい」で、文字も画面も何倍にするか。</summary>
        public const double EasyLargeScale = 1.25;

        /// <summary>設定の「文字の大きさ：大きい」で、文字も画面も何倍にするか。14px の文字が 17px になる。</summary>
        public const double BigTextScale = 1.2;

        /// <param name="at">目安にする場所</param>
        /// <param name="area">タスクバーを除いた画面</param>
        /// <param name="scale">画面の拡大率。1.25 など</param>
        /// <param name="bigText">文字を大きくしているか。かんたんモードには効かない（かんたんモードには、別の大きさの設定がある）</param>
        /// <param name="wide">タブにアイコンを出していて、いつもの大きさを少し広げるか</param>
        public static Box Place(Box at, Anchor kind, Box area, double scale, PanelSize size = PanelSize.Normal, bool bigText = false, bool wide = false)
        {
            bool easy = size == PanelSize.Easy || size == PanelSize.EasyLarge;
            double more = size == PanelSize.EasyLarge ? scale * EasyLargeScale : !easy && bigText ? scale * BigTextScale : scale;
            int normal = Width + (wide ? WideExtra : 0);
            int width = (int)Math.Round((size == PanelSize.Large ? LargeWidth : easy ? EasyWidth : normal) * more), gap = (int)(6 * scale);
            int height = (int)Math.Round((size == PanelSize.Large ? LargeHeight : easy ? EasyHeight : Height) * more);
            int below = area.Bottom - (at.Bottom + gap), above = at.Top - gap - area.Top;

            int x = at.Left, y;
            if (kind == Anchor.Center)
            {
                x = (at.Left + at.Right - width) / 2;
                y = (at.Top + at.Bottom - height) / 2;
            }
            else if (below >= height) y = at.Bottom + gap;
            else if (above >= height) y = at.Top - gap - height;
            else if (kind == Anchor.Caret && Math.Max(below, above) >= MinHeight * scale)
            {
                // どちらにも入りきらなければ、書いている文字を隠さないよう、広いほうに合わせて縮める
                height = Math.Max(below, above);
                y = below >= above ? at.Bottom + gap : area.Top;
            }
            else y = area.Bottom - height;

            width = Math.Min(width, area.Width);
            height = Math.Min(height, area.Height);
            x = Math.Max(area.Left, Math.Min(x, area.Right - width));
            y = Math.Max(area.Top, Math.Min(y, area.Bottom - height));
            return new Box(x, y, x + width, y + height);
        }
    }
}
