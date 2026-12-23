using System.Collections.Generic;

namespace Coppe.Core
{
    /// <summary>一覧の行をつかんで動かすときの計算。どこへ置くかと、ほかの行がどれだけよけるか。</summary>
    public static class RowLift
    {
        /// <summary>
        /// 置く場所（この番号の行の前。一番後ろなら行の数）。from か from + 1 なら、今と同じ場所。
        /// rows は、部品のある行の、よける前の上端と高さ。first はその先頭の番号。
        /// 動かしている行の端が、よその行の真ん中を越えたら入れ替わる。よける前の位置で決めるので、境目で行ったり来たりしない。
        /// </summary>
        public static int DropIndex(int from, int first, IReadOnlyList<(double Top, double Height)> rows, double liftedTop, double liftedBottom)
        {
            // つかんだ行が、スクロールで部品のある範囲より上に出ていったとき
            int drop = first > from ? first : from;
            for (int k = 0; k < rows.Count; k++)
                if (first + k > from && liftedBottom > rows[k].Top + rows[k].Height / 2) drop = first + k + 1;
            if (drop > from) return drop;
            int end = first + rows.Count;
            if (rows.Count > 0 && end <= from) drop = end;
            for (int k = rows.Count - 1; k >= 0; k--)
                if (first + k < from && liftedTop < rows[k].Top + rows[k].Height / 2) drop = first + k;
            return drop;
        }

        /// <summary>その行が、縦にどれだけよけるか。動かしている行の高さの分だけ、空いた所へ詰める。</summary>
        public static double Shift(int index, int from, int drop, double height) =>
            index > from && index < drop ? -height : index < from && index >= drop ? height : 0;
    }
}
