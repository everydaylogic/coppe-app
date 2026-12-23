using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Coppe.Core;

namespace Coppe.UI
{
    /// <summary>
    /// 「画像を直す」の画像。上をドラッグして、四角や矢印を描いたり、切り抜く範囲を決めたりする。
    ///
    /// 座標は3つある。元の画像（ImageEdit が持つ）、回した後の画像、この部品の上（見た目）。
    /// マウスの位置は「回した後」に直して考え、しまうときに「元の画像」へ直す。
    /// 画像・描いたもの・暗い所・つまみは別々の層で、動かしている間は変わった層だけを描き直す。
    /// </summary>
    internal sealed class MarkCanvas : FrameworkElement
    {
        /// <summary>まわりの余白。画像の端にあるつまみが切れないように。</summary>
        private const double Pad = 6;
        /// <summary>これより短いドラッグは、手ぶれか、押しただけとみる。</summary>
        private const double Least = 8;
        /// <summary>線や角から、これだけ離れた所までつかめる。</summary>
        private const double Reach = 8;
        private const double CrossSize = 10;

        private static readonly Brush Shade = Solid(0x99, 0x0A, 0x0E, 0x14), Guide = Solid(0xFF, 0x1F, 0x5F, 0xBF), Dark = Solid(0xFF, 0x17, 0x20, 0x2B);

        private readonly DrawingVisual _picture = new DrawingVisual(), _marks = new DrawingVisual(), _shade = new DrawingVisual(), _handles = new DrawingVisual();
        private readonly VisualCollection _layers;

        private ImageEdit _edit;
        private BitmapSource _source, _turned, _fitted;
        private int _turnedBy;
        private Rect _view;             // 画像が見えている所
        private double _scale = 1;      // 画像の1点が、何 px に見えているか
        private double _dots = 1;       // 1px が、画面の何点か
        private MarkTool _tool;
        private MarkColor _color;
        private Mark _selected;
        private Drag _drag;

        /// <summary>していることが変わった（描いた、動かした、消した、切り抜いた）。動かしている途中にも呼ぶ。</summary>
        public event Action Edited;

        /// <summary>選んでいるものが変わった。</summary>
        public event Action Picked;

        /// <summary>つかんで動かしている間のこと。やめたときに戻せるよう、始める前の形も持つ。</summary>
        private sealed class Drag
        {
            public Point From;          // 押した所（見た目の座標）
            public Spot Start;          // 押した所（回した後の座標）
            public bool Moved;
            public Mark Mark;           // 動かしている四角か矢印。描き始めなら、できるまで null
            public Mark Before;         // 始める前の形（元の画像の座標）。やめたときに、これに戻す
            public Spot A, B;           // 始める前の形（回した後の座標）
            public Frame? Crop;         // 始める前の切り抜き（元の画像の座標）
            public Frame Old;           // 始める前の切り抜き（回した後の座標）
            public int X, Y;            // どちらの端を動かしているか。-1 は左（上）、1 は右（下）、0 は動かさない
            public bool Whole;          // 全体を動かしている
            public bool New;            // 新しく描いている、切り抜きを引き直している
        }

        public MarkCanvas()
        {
            _layers = new VisualCollection(this) { _picture, _marks, _shade, _handles };
            Focusable = true;
            FocusVisualStyle = null;
            KeyboardNavigation.SetIsTabStop(this, false);
            SnapsToDevicePixels = true;
        }

        protected override int VisualChildrenCount => _layers.Count;
        protected override Visual GetVisualChild(int index) => _layers[index];
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer : FrameworkElementAutomationPeer
        {
            public Peer(MarkCanvas owner) : base(owner) { }
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
            protected override string GetClassNameCore() => nameof(MarkCanvas);
        }

        private static Brush Solid(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>つかんで動かしている途中か。</summary>
        public bool Dragging => _drag != null;

        public Mark Selected => _selected;

        public MarkTool Tool
        {
            get => _tool;
            set
            {
                CancelDrag();
                _tool = value;
                Select(null);
                DrawShade();
                DrawHandles();
            }
        }

        /// <summary>これから描く色。選んでいるものがあれば、その色も変える。</summary>
        public MarkColor MarkColor
        {
            get => _color;
            set
            {
                _color = value;
                if (_selected == null || _selected.Color == value) return;
                _selected.Color = value;
                Changed();
            }
        }

        /// <summary>直す画像を入れる。preview は、画面で見せるために縮めたもの。null で空にする。</summary>
        public void Open(ImageEdit edit, BitmapSource preview)
        {
            _drag = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            _selected = null;
            _edit = edit;
            _source = preview;
            _turned = _fitted = null;
            _tool = MarkTool.Box;
            _color = MarkColor.Red;
            Fit();
        }

        /// <summary>回したときに、向きを合わせて描き直す。</summary>
        public void Refresh()
        {
            CancelDrag();
            Fit();
        }

        /// <summary>取り消したときなど、直した中身が入れ替わったので、選ぶのをやめて描き直す。</summary>
        public void Reload()
        {
            Select(null);
            Fit();
        }

        public void ClearCrop()
        {
            if (_edit?.Crop == null) return;
            CancelDrag();
            _edit.SetCrop(null);
            Changed();
        }

        /// <summary>選んでいるものを消す。なければ false。</summary>
        public bool DeleteSelected()
        {
            if (_selected == null || _drag != null) return false;
            _edit.Marks.Remove(_selected);
            Select(null);
            Changed();
            return true;
        }

        /// <summary>動かしているのをやめて、始める前に戻す。動かしていなければ false。</summary>
        public bool CancelDrag()
        {
            Drag drag = _drag;
            if (drag == null) return false;
            _drag = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (drag.Mark != null)
            {
                if (drag.New) _edit.Marks.Remove(drag.Mark);
                else { drag.Mark.A = drag.Before.A; drag.Mark.B = drag.Before.B; }      // 座標を回して戻すと、ごくわずかにずれて、変えたことになってしまう
            }
            else if (_tool == MarkTool.Crop) _edit.SetCrop(drag.Crop);
            Changed();
            ShowCursor(Mouse.GetPosition(this));
            return true;
        }

        // ---- 見せる ----

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            Fit();
        }

        protected override void OnDpiChanged(DpiScale before, DpiScale after)
        {
            base.OnDpiChanged(before, after);
            _fitted = null;
            Fit();
        }

        protected override void OnRender(DrawingContext dc)
        {
            // どこを押しても、この部品が受け取れるように
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        }

        /// <summary>画像を、見えている広さに合わせる。小さい画像は引き伸ばさない。</summary>
        private void Fit()
        {
            if (_edit == null || _source == null || ActualWidth <= Pad * 2 || ActualHeight <= Pad * 2)
            {
                using (_picture.RenderOpen()) { }
                using (_marks.RenderOpen()) { }
                using (_shade.RenderOpen()) { }
                using (_handles.RenderOpen()) { }
                return;
            }
            double wide = ActualWidth - Pad * 2, high = ActualHeight - Pad * 2, w = _edit.TurnedWidth, h = _edit.TurnedHeight;
            _scale = Math.Min(1, Math.Min(wide / w, high / h));
            // 画面の点の境目にそろえて、にじまないようにする
            double dots = _dots = Dots();
            double Snap(double v) => Math.Round(v * dots) / dots;
            double vw = Math.Max(1 / dots, Snap(w * _scale)), vh = Math.Max(1 / dots, Snap(h * _scale));
            _view = new Rect(Snap((ActualWidth - vw) / 2), Snap((ActualHeight - vh) / 2), vw, vh);

            if (_turned == null || _turnedBy != _edit.Turn)
            {
                _turned = _source;
                if (_edit.Turn != 0)
                {
                    _turned = new TransformedBitmap(_source, new RotateTransform(_edit.Turn));
                    _turned.Freeze();
                }
                _turnedBy = _edit.Turn;
                _fitted = null;
            }
            // 見せる大きさちょうどの画像にしておく。大きいままだと、線を動かすたびに縮め直しになる
            int pw = Math.Max(1, (int)Math.Round(vw * dots)), ph = Math.Max(1, (int)Math.Round(vh * dots));
            if (_fitted == null || _fitted.PixelWidth != pw || _fitted.PixelHeight != ph)
            {
                BitmapSource fitted = _turned;
                if (pw < fitted.PixelWidth || ph < fitted.PixelHeight)
                {
                    fitted = new TransformedBitmap(_turned, new ScaleTransform((double)pw / _turned.PixelWidth, (double)ph / _turned.PixelHeight));
                    fitted = new CachedBitmap(fitted, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    fitted.Freeze();
                }
                _fitted = fitted;
            }
            using (DrawingContext dc = _picture.RenderOpen())
            {
                // 白い画像が、パネルの白に溶けないように
                Rect line = _view;
                line.Inflate(0.5 / dots, 0.5 / dots);
                dc.DrawRectangle(null, new Pen((Brush)FindResource("Rule"), 1 / dots), line);
                dc.DrawImage(_fitted, _view);
            }
            DrawMarks();
            DrawShade();
            DrawHandles();
        }

        /// <summary>1px が、画面の何点か。画面の拡大率と、文字の大きさの設定を合わせたもの。</summary>
        private double Dots()
        {
            double dots = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (PresentationSource.FromVisual(this)?.RootVisual is Visual root && root != this && root.IsAncestorOf(this)
                && TransformToAncestor(root) is MatrixTransform m) dots *= Math.Abs(m.Matrix.M11);
            return dots > 0 ? dots : 1;
        }

        private Point See(Spot turned) => new Point(_view.X + turned.X * _view.Width / _edit.TurnedWidth, _view.Y + turned.Y * _view.Height / _edit.TurnedHeight);
        private Rect See(Frame turned) => new Rect(See(turned.TopLeft), See(turned.BottomRight));

        /// <summary>見た目の座標を、回した後の画像の座標に。画像の外なら、いちばん近い端。</summary>
        private Spot Read(Point p) => new Spot(
            ImageEdit.Clamp((p.X - _view.X) * _edit.TurnedWidth / _view.Width, 0, _edit.TurnedWidth),
            ImageEdit.Clamp((p.Y - _view.Y) * _edit.TurnedHeight / _view.Height, 0, _edit.TurnedHeight));

        private void Put(Mark mark, Spot a, Spot b)
        {
            mark.A = _edit.FromTurned(a);
            mark.B = _edit.FromTurned(b);
        }

        private void DrawMarks()
        {
            using (DrawingContext dc = _marks.RenderOpen())
            {
                if (_edit == null) return;
                dc.PushClip(new RectangleGeometry(_view));
                foreach (Mark m in _edit.Marks)
                    MarkPainter.Draw(dc, m.Kind, m.Color, See(_edit.ToTurned(m.A)), See(_edit.ToTurned(m.B)), _edit.Unit * _scale);
                dc.Pop();
            }
        }

        /// <summary>切り抜きの外側を暗くする。四角や矢印に切り替えても残して、どこが切れるか分かるようにする。</summary>
        private void DrawShade()
        {
            using (DrawingContext dc = _shade.RenderOpen())
            {
                if (_edit?.Crop == null) return;
                Rect c = See(_edit.TurnedCrop), v = _view;
                // 境目を画面の点にそろえる。半端だと、4枚の継ぎ目に細い線が見える
                double Snap(double at) => Math.Round(at * _dots) / _dots;
                c = new Rect(new Point(Snap(c.Left), Snap(c.Top)), new Point(Snap(c.Right), Snap(c.Bottom)));
                void Fill(double left, double top, double right, double bottom)
                {
                    if (right > left && bottom > top) dc.DrawRectangle(Shade, null, new Rect(left, top, right - left, bottom - top));
                }
                Fill(v.Left, v.Top, v.Right, c.Top);
                Fill(v.Left, c.Bottom, v.Right, v.Bottom);
                Fill(v.Left, c.Top, c.Left, c.Bottom);
                Fill(c.Right, c.Top, v.Right, c.Bottom);
                dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), c);
            }
        }

        private void DrawHandles()
        {
            using (DrawingContext dc = _handles.RenderOpen())
            {
                if (_edit == null) return;
                var ring = new Pen(Guide, 2);
                if (_tool == MarkTool.Crop)
                {
                    if (_edit.Crop != null)
                        foreach (Point p in Corners(See(_edit.TurnedCrop))) dc.DrawEllipse(Brushes.White, ring, p, 5, 5);
                    return;
                }
                if (_selected == null) return;
                Rect box = Around(_selected);
                dc.DrawRectangle(null, new Pen(Brushes.White, 3), box);
                dc.DrawRectangle(null, new Pen(Guide, 1.5) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }, box);
                foreach (Point p in Ends(_selected)) dc.DrawEllipse(Brushes.White, ring, p, 4.5, 4.5);
                if (_drag != null) return;      // 動かしている間は、× を出さない
                Point x = Cross(_selected);
                dc.DrawEllipse(Dark, new Pen(Brushes.White, 1.5), x, CrossSize, CrossSize);
                var stroke = new Pen(Brushes.White, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(stroke, new Point(x.X - 3.5, x.Y - 3.5), new Point(x.X + 3.5, x.Y + 3.5));
                dc.DrawLine(stroke, new Point(x.X + 3.5, x.Y - 3.5), new Point(x.X - 3.5, x.Y + 3.5));
            }
        }

        private static IEnumerable<Point> Corners(Rect r) => new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft };

        private IEnumerable<Point> Ends(Mark m)
        {
            Point a = See(_edit.ToTurned(m.A)), b = See(_edit.ToTurned(m.B));
            return m.Kind == MarkTool.Box ? Corners(new Rect(a, b)) : new[] { a, b };
        }

        /// <summary>選んだものを囲む点線。この部品からはみ出さない所まで。</summary>
        private Rect Around(Mark m)
        {
            var box = new Rect(See(_edit.ToTurned(m.A)), See(_edit.ToTurned(m.B)));
            box.Inflate(10, 10);
            box.Intersect(new Rect(1, 1, Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 2)));
            return box;
        }

        /// <summary>消す × の場所。点線の右上。画像の端にあるときは、切れて押せなくならないよう内側へ寄せる。</summary>
        private Point Cross(Mark m)
        {
            Rect box = Around(m);
            double edge = CrossSize + 2;
            return new Point(ImageEdit.Clamp(box.Right, edge, Math.Max(edge, ActualWidth - edge)), ImageEdit.Clamp(box.Top, edge, Math.Max(edge, ActualHeight - edge)));
        }

        private void Changed()
        {
            if (_tool != MarkTool.Crop) DrawMarks();
            DrawShade();
            DrawHandles();
            Edited?.Invoke();
        }

        private void Select(Mark mark)
        {
            if (_selected == mark) return;
            _selected = mark;
            if (mark != null) _color = mark.Color;
            DrawHandles();
            Picked?.Invoke();
        }

        // ---- さわる ----

        private static double Far(Point a, Point b) => (a - b).Length;

        /// <summary>p にある四角か矢印。重なっていれば、後から描いた方。四角は線の上だけで、中では新しく描ける。</summary>
        private Mark Hit(Point p)
        {
            var at = new Spot(p.X, p.Y);
            for (int i = _edit.Marks.Count - 1; i >= 0; i--)
            {
                Mark m = _edit.Marks[i];
                Spot[] line = Ends(m).Select(e => new Spot(e.X, e.Y)).ToArray();
                if (m.Kind == MarkTool.Arrow) { if (ImageEdit.Distance(at, line[0], line[1]) <= Reach) return m; }
                else if (Enumerable.Range(0, 4).Any(k => ImageEdit.Distance(at, line[k], line[(k + 1) % 4]) <= Reach)) return m;
            }
            return null;
        }

        /// <summary>四角い枠の、どの端をつかむか。角なら両方、辺なら片方。どちらでもなければ false。</summary>
        private static bool Side(Rect r, Point p, out int x, out int y)
        {
            x = y = 0;
            if (p.X < r.Left - Reach || p.X > r.Right + Reach || p.Y < r.Top - Reach || p.Y > r.Bottom + Reach) return false;
            // 小さな枠でも、近い方の端をつかむ
            if (Math.Min(Math.Abs(p.X - r.Left), Math.Abs(p.X - r.Right)) <= Reach) x = Math.Abs(p.X - r.Left) < Math.Abs(p.X - r.Right) ? -1 : 1;
            if (Math.Min(Math.Abs(p.Y - r.Top), Math.Abs(p.Y - r.Bottom)) <= Reach) y = Math.Abs(p.Y - r.Top) < Math.Abs(p.Y - r.Bottom) ? -1 : 1;
            return x != 0 || y != 0;
        }

        private static Cursor SizeCursor(int x, int y) => x == 0 ? Cursors.SizeNS : y == 0 ? Cursors.SizeWE : x == y ? Cursors.SizeNWSE : Cursors.SizeNESW;

        /// <summary>
        /// そこで何ができるかを、カーソルで見せる。描ける所は十字、つかめるものの上は矢印で、動かしている間は握った手。
        /// </summary>
        private void ShowCursor(Point p)
        {
            Cursor = _edit == null ? null : CursorAt(p);
        }

        private Cursor CursorAt(Point p)
        {
            if (_drag != null)
                return _drag.Whole ? GrabCursor.Closed : _drag.New || _drag.Mark?.Kind == MarkTool.Arrow ? Cursors.Cross : SizeCursor(_drag.X, _drag.Y);
            bool inside = _view.Contains(p);
            if (_tool == MarkTool.Crop)
            {
                if (_edit.Crop != null)
                {
                    Rect c = See(_edit.TurnedCrop);
                    if (Side(c, p, out int x, out int y)) return SizeCursor(x, y);
                    if (c.Contains(p)) return Cursors.Arrow;
                }
                return inside ? Cursors.Cross : Cursors.Arrow;
            }
            if (_selected != null)
            {
                if (Far(p, Cross(_selected)) <= CrossSize + 2) return Cursors.Arrow;
                if (GrabEnd(p, out int x, out int y)) return _selected.Kind == MarkTool.Box ? SizeCursor(x, y) : Cursors.Cross;
            }
            return Hit(p) != null || !inside ? Cursors.Arrow : Cursors.Cross;
        }

        /// <summary>選んでいるものの丸をつかんだか。四角は x と y、矢印は x が 1 なら先、-1 なら根元。</summary>
        private bool GrabEnd(Point p, out int x, out int y)
        {
            x = y = 0;
            Point[] ends = Ends(_selected).ToArray();
            int near = -1;
            for (int i = 0; i < ends.Length; i++)
                if (Far(p, ends[i]) <= Reach && (near < 0 || Far(p, ends[i]) < Far(p, ends[near]))) near = i;
            if (near < 0) return false;
            if (_selected.Kind == MarkTool.Arrow) { x = near == 0 ? 1 : -1; return true; }
            x = near == 1 || near == 2 ? 1 : -1;
            y = near >= 2 ? 1 : -1;
            return true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_edit == null || _drag != null) return;
            e.Handled = true;
            Focus();        // 幅の欄などから離れて、Delete で消せるように
            Point p = e.GetPosition(this);
            var drag = new Drag { From = p, Start = Read(p) };
            if (_tool == MarkTool.Crop)
            {
                drag.Crop = _edit.Crop;
                drag.Old = _edit.TurnedCrop;
                Rect c = See(drag.Old);
                if (_edit.Crop != null && Side(c, p, out drag.X, out drag.Y)) { }
                else if (_edit.Crop != null && c.Contains(p)) drag.Whole = true;
                else if (_view.Contains(p)) drag.New = true;
                else return;
            }
            else
            {
                if (_selected != null && Far(p, Cross(_selected)) <= CrossSize + 2) { DeleteSelected(); ShowCursor(p); return; }
                if (_selected != null && GrabEnd(p, out drag.X, out drag.Y)) drag.Mark = _selected;
                else if (Hit(p) is Mark hit)
                {
                    Select(hit);
                    drag.Mark = hit;
                    drag.Whole = true;
                }
                else
                {
                    Select(null);
                    if (!_view.Contains(p)) return;
                    drag.New = true;
                }
                if (drag.Mark != null) { drag.Before = drag.Mark.Copy(); drag.A = _edit.ToTurned(drag.Mark.A); drag.B = _edit.ToTurned(drag.Mark.B); }
            }
            if (!CaptureMouse()) return;
            _drag = drag;
            DrawHandles();
            ShowCursor(p);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point p = e.GetPosition(this);
            if (_drag != null)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { CancelDrag(); return; }
                Follow(p);
            }
            ShowCursor(p);
        }

        /// <summary>つかんだものを、マウスに合わせる。</summary>
        private void Follow(Point p)
        {
            Drag d = _drag;
            // 選ぶつもりで押しただけのときに、ずれないように。端をつかんだときは、細かく直せるようすぐ動かす
            if (!d.Moved && (d.New || d.Whole) && Math.Abs(p.X - d.From.X) < (d.New ? Least : 3) && Math.Abs(p.Y - d.From.Y) < (d.New ? Least : 3)) return;
            if (!d.Moved && p == d.From) return;
            d.Moved = true;
            Spot at = Read(p);
            // 画像の外へ出ても、つかんだ所からの動きで決める
            double dx = (p.X - d.From.X) * _edit.TurnedWidth / _view.Width, dy = (p.Y - d.From.Y) * _edit.TurnedHeight / _view.Height;
            if (_tool == MarkTool.Crop)
            {
                Frame f = d.Old;
                if (d.New) f = new Frame(d.Start, at);
                else if (d.Whole)
                {
                    Spot by = ImageEdit.KeepInside(f, dx, dy, _edit.TurnedWidth, _edit.TurnedHeight);
                    f = new Frame(f.Left + by.X, f.Top + by.Y, f.Right + by.X, f.Bottom + by.Y);
                }
                else
                {
                    // 反対の端を越えない。小さくなりすぎて、つかめなくならない所で止める
                    double least = Least / _scale;
                    if (d.X < 0) f.Left = ImageEdit.Clamp(f.Left + dx, 0, Math.Max(0, f.Right - least));
                    if (d.X > 0) f.Right = ImageEdit.Clamp(f.Right + dx, Math.Min(_edit.TurnedWidth, f.Left + least), _edit.TurnedWidth);
                    if (d.Y < 0) f.Top = ImageEdit.Clamp(f.Top + dy, 0, Math.Max(0, f.Bottom - least));
                    if (d.Y > 0) f.Bottom = ImageEdit.Clamp(f.Bottom + dy, Math.Min(_edit.TurnedHeight, f.Top + least), _edit.TurnedHeight);
                }
                _edit.SetCrop(new Frame(_edit.FromTurned(f.TopLeft), _edit.FromTurned(f.BottomRight)));
            }
            else if (d.New)
            {
                if (d.Mark == null)
                {
                    d.Mark = new Mark { Kind = _tool, Color = _color };
                    _edit.Marks.Add(d.Mark);
                }
                Put(d.Mark, d.Start, at);       // 矢印は、押した所が矢の先
            }
            else if (d.Whole)
            {
                Spot by = ImageEdit.KeepInside(new Frame(d.A, d.B), dx, dy, _edit.TurnedWidth, _edit.TurnedHeight);
                Put(d.Mark, new Spot(d.A.X + by.X, d.A.Y + by.Y), new Spot(d.B.X + by.X, d.B.Y + by.Y));
            }
            else if (d.Mark.Kind == MarkTool.Arrow) Put(d.Mark, d.X > 0 ? at : d.A, d.X > 0 ? d.B : at);
            else
            {
                var f = new Frame(d.A, d.B);
                Put(d.Mark, new Spot(d.X < 0 ? f.Right : f.Left, d.Y < 0 ? f.Bottom : f.Top), at);
            }
            Changed();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_drag == null) return;
            e.Handled = true;
            Point p = e.GetPosition(this);
            Follow(p);
            Drag drag = _drag;
            // 引き直した切り抜きが小さすぎるときは、手ぶれとみて元に戻す。細い範囲は、後から端をつかんで作れる
            if (_tool == MarkTool.Crop && drag.New && drag.Moved)
            {
                Rect c = _edit.Crop != null ? See(_edit.TurnedCrop) : _view;
                if (c.Width < Least || c.Height < Least) { CancelDrag(); return; }
            }
            _drag = null;
            ReleaseMouseCapture();
            DrawHandles();
            Edited?.Invoke();
            ShowCursor(p);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            CancelDrag();       // 離したときは、先に _drag を空にしている。ここへ来るのは、よそに取られたとき
        }
    }
}
