using System;
using System.Collections.Generic;
using System.Linq;

namespace Coppe.Core
{
    /// <summary>画像の上で使う道具。</summary>
    public enum MarkTool { Box, Arrow, Crop }

    /// <summary>印の色。</summary>
    public enum MarkColor { Red, Black, White }

    /// <summary>
    /// 画像に描いた四角か矢印。位置は、回す前・切り抜く前の元の画像の座標で持つ。
    /// 見た目に合わせて書き換えないので、何度回しても、大きさを変えても、ずれがたまらない。
    /// 四角は向かい合う2つの角。矢印は、1 が矢の先（指す所）、2 が根元。
    /// </summary>
    public sealed class Mark
    {
        public MarkTool Kind;
        public MarkColor Color;
        public Spot A, B;

        public Mark Copy() => (Mark)MemberwiseClone();
    }

    public struct Spot
    {
        public double X, Y;
        public Spot(double x, double y) { X = x; Y = y; }
    }

    /// <summary>四角い範囲。必ず、左上が Left と Top。</summary>
    public struct Frame
    {
        public double Left, Top, Right, Bottom;

        /// <summary>向かい合う2点から。どちらが左上でもよい。</summary>
        public Frame(Spot a, Spot b)
        {
            Left = Math.Min(a.X, b.X);
            Top = Math.Min(a.Y, b.Y);
            Right = Math.Max(a.X, b.X);
            Bottom = Math.Max(a.Y, b.Y);
        }

        public Frame(double left, double top, double right, double bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }

        public double Width => Right - Left;
        public double Height => Bottom - Top;
        public Spot TopLeft => new Spot(Left, Top);
        public Spot BottomRight => new Spot(Right, Bottom);
    }

    /// <summary>「画像を直す」で決めた、回す・切り抜く・縮める・描く、のすべて。画像そのものは持たない。</summary>
    public sealed class ImageEdit
    {
        /// <summary>元の画像の大きさ。</summary>
        public readonly int Width, Height;

        /// <summary>右回りに回した角度。0、90、180、270。</summary>
        public int Turn { get; private set; }

        /// <summary>縮める割合。1 で、切り抜いた後の実寸。元より大きくはしない。</summary>
        public double Shrink { get; private set; } = 1;

        /// <summary>切り抜く範囲（元の画像の座標）。なければ全体。</summary>
        public Frame? Crop { get; private set; }

        public readonly List<Mark> Marks = new List<Mark>();

        public ImageEdit(int width, int height)
        {
            Width = width;
            Height = height;
            _last = new State(this);
        }

        // ---- 取り消す・やり直す ----

        /// <summary>ある時点の、直した中身の控え。画像は入っていないので軽い。</summary>
        private sealed class State
        {
            private readonly int _turn;
            private readonly double _shrink;
            private readonly Frame? _crop;
            private readonly List<Mark> _marks;

            public State(ImageEdit e)
            {
                _turn = e.Turn;
                _shrink = e.Shrink;
                _crop = e.Crop;
                _marks = e.Marks.Select(m => m.Copy()).ToList();
            }

            public void Restore(ImageEdit e)
            {
                e.Turn = _turn;
                e.Shrink = _shrink;
                e.Crop = _crop;
                e.Marks.Clear();
                e.Marks.AddRange(_marks.Select(m => m.Copy()));
            }

            public bool Same(ImageEdit e) => _turn == e.Turn && _shrink == e.Shrink && Same(_crop, e.Crop) && _marks.Count == e.Marks.Count
                && _marks.Zip(e.Marks, (a, b) => a.Kind == b.Kind && a.Color == b.Color && Same(a.A, b.A) && Same(a.B, b.B)).All(same => same);

            private static bool Same(Frame? a, Frame? b) =>
                a is Frame x && b is Frame y ? Same(x.TopLeft, y.TopLeft) && Same(x.BottomRight, y.BottomRight) : a == null && b == null;
            private static bool Same(Spot a, Spot b) => a.X == b.X && a.Y == b.Y;
        }

        private readonly Stack<State> _undo = new Stack<State>(), _redo = new Stack<State>();
        private State _last;        // いちばん新しい区切り

        /// <summary>
        /// ここまでを1回分として区切る。つかんで離したときや、ボタンを押したときに呼ぶ。
        /// 前の区切りから何も変わっていなければ、何もしない（押しただけ、やめたとき）。
        /// </summary>
        public void Commit()
        {
            if (_last.Same(this)) return;
            _undo.Push(_last);
            _redo.Clear();
            _last = new State(this);
        }

        public bool CanUndo => _undo.Count > 0 || !_last.Same(this);
        public bool CanRedo => _redo.Count > 0 && _last.Same(this);

        /// <summary>1回分戻す。区切っていない分（打っている途中の数字など）があれば、それも1回と数える。</summary>
        public bool Undo()
        {
            Commit();
            return Step(_undo, _redo);
        }

        public bool Redo()
        {
            Commit();
            return Step(_redo, _undo);
        }

        private bool Step(Stack<State> from, Stack<State> to)
        {
            if (from.Count == 0) return false;
            to.Push(_last);
            _last = from.Pop();
            _last.Restore(this);
            return true;
        }

        /// <summary>回した後の、切り抜く前の大きさ。</summary>
        public int TurnedWidth => Turn % 180 == 0 ? Width : Height;
        public int TurnedHeight => Turn % 180 == 0 ? Height : Width;

        /// <summary>回して切り抜いた後の、縮める前の大きさ。「大きさ」の 100%。</summary>
        public int FullWidth => (int)TurnedCrop.Width;
        public int FullHeight => (int)TurnedCrop.Height;

        /// <summary>できあがりの大きさ。</summary>
        public int OutWidth => Math.Max(1, (int)Math.Round(FullWidth * Shrink));
        public int OutHeight => Math.Max(1, (int)Math.Round(FullHeight * Shrink));

        /// <summary>何か変えたか。描いて消した、切り抜いて全体に戻した、のように元どおりなら false。</summary>
        public bool Changed => Turn != 0 || Crop != null || Marks.Count > 0 || Resized;

        public bool Resized => OutWidth != FullWidth || OutHeight != FullHeight;

        /// <summary>回す。切り抜きも描いたものも、元の画像の座標なのでそのまま付いてくる。</summary>
        public void Rotate(int degrees) { Turn = ((Turn + degrees) % 360 + 360) % 360; }

        public void SetShrink(double shrink) { Shrink = Math.Max(0, Math.Min(1, shrink)); }

        /// <summary>切り抜く範囲を決める。画像の点の境目にそろえる。全体と同じなら、切り抜いていないことにする。</summary>
        public void SetCrop(Frame? crop)
        {
            if (!(crop is Frame c)) { Crop = null; return; }
            double left = Clamp(Math.Round(c.Left), 0, Width - 1), top = Clamp(Math.Round(c.Top), 0, Height - 1);
            var frame = new Frame(left, top, Clamp(Math.Round(c.Right), left + 1, Width), Clamp(Math.Round(c.Bottom), top + 1, Height));
            Crop = frame.Width == Width && frame.Height == Height ? (Frame?)null : frame;
        }

        /// <summary>切り抜く範囲を、回した後の座標で。切り抜いていなければ全体。</summary>
        public Frame TurnedCrop
        {
            get
            {
                Frame c = Crop ?? new Frame(0, 0, Width, Height);
                return new Frame(ToTurned(c.TopLeft), ToTurned(c.BottomRight));
            }
        }

        /// <summary>元の画像の座標を、回した後の座標に。</summary>
        public Spot ToTurned(Spot p)
        {
            switch (Turn)
            {
                case 90: return new Spot(Height - p.Y, p.X);
                case 180: return new Spot(Width - p.X, Height - p.Y);
                case 270: return new Spot(p.Y, Width - p.X);
                default: return p;
            }
        }

        /// <summary>回した後の座標を、元の画像の座標に。</summary>
        public Spot FromTurned(Spot p)
        {
            switch (Turn)
            {
                case 90: return new Spot(p.Y, Height - p.X);
                case 180: return new Spot(Width - p.X, Height - p.Y);
                case 270: return new Spot(Width - p.Y, p.X);
                default: return p;
            }
        }

        /// <summary>
        /// 線の太さなどの基準。画像の何点分が、広げたパネルで見たときの 1px にあたるか。
        /// 大きな画像ほど太く描いて、画面で見る太さをそろえる。小さい画像は引き伸ばさずに見せるので 1。
        /// </summary>
        public double Unit => Math.Max(1, Math.Max(TurnedWidth / 664.0, TurnedHeight / 374.0));

        /// <summary>点から線分までの距離。線をつかんだかを見るのに使う。</summary>
        public static double Distance(Spot p, Spot a, Spot b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
            double x = p.X - a.X - t * dx, y = p.Y - a.Y - t * dy;
            return Math.Sqrt(x * x + y * y);
        }

        /// <summary>矢印の形。先から根元まで、線の太さは同じ。unit は線の太さの基準。</summary>
        public static Spot[] ArrowShape(Spot tip, Spot tail, double unit)
        {
            double dx = tail.X - tip.X, dy = tail.Y - tip.Y, length = Math.Max(0.001, Math.Sqrt(dx * dx + dy * dy));
            double u = dx / length, v = dy / length, head = Math.Min(14 * unit, length * 0.7), wide = Math.Min(7 * unit, head * 0.5), thin = Math.Min(1.5 * unit, wide);
            Spot At(double along, double side) => new Spot(tip.X + u * along - v * side, tip.Y + v * along + u * side);
            return new[] { tip, At(head, wide), At(head, thin), At(length, thin), At(length, -thin), At(head, -thin), At(head, -wide) };
        }

        /// <summary>frame を (dx, dy) だけ動かす。画像からはみ出さない所で止める。</summary>
        public static Spot KeepInside(Frame frame, double dx, double dy, double width, double height) => new Spot(
            Clamp(dx, -frame.Left, Math.Max(-frame.Left, width - frame.Right)),
            Clamp(dy, -frame.Top, Math.Max(-frame.Top, height - frame.Bottom)));

        public static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(max, value));
    }
}
