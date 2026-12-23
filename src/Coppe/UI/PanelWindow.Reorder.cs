using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>一覧に付ける印。登録したものを並べ替えられる間は true。行の左のアイコンが、つまみに変わる。</summary>
    public static class Reorder
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(Reorder), new PropertyMetadata(false));

        public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
        public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
    }

    /// <summary>
    /// 登録したものの並べ替え。行をつかんでドラッグするか、Ctrl+↑↓、右クリックの「上へ」「下へ」。
    /// ふつうのモードの「登録済み」タブで、検索していないときだけ。カテゴリで絞っているときは、その中で動かす。
    ///
    /// つかんだ行は絵にして一覧の上に浮かせ、ほかの行は RenderTransform でずらしてよけさせる（並びを変えるのは離したとき）。
    /// 行の部品は、スクロールすると別の行に使い回される。ずらした量は部品ごとに _shifted に控えて毎回合わせ直し、終わるときに全部戻す。
    /// </summary>
    internal partial class PanelWindow
    {
        private const double AutoScrollEdge = 28;
        /// <summary>行のつまみ以外は、選ぶつもりの手ぶれと間違えないよう、これだけ動かしてから始める。</summary>
        private const double RowGrip = 8;
        /// <summary>一覧からこれ以上はみ出したら「外」。そこで離すと元に戻す。</summary>
        private const double OutsideX = 24, OutsideY = 40;
        private const int ShiftTime = 170, LandTime = 120;

        /// <summary>部品が今どの行に使われていて、どこまでずらしてあるか。</summary>
        private sealed class Shifted
        {
            public object Row;
            public double To;
            public int Seen;
        }

        private readonly Dictionary<ListBoxItem, Shifted> _shifted = new Dictionary<ListBoxItem, Shifted>();
        private int _pass;

        private ClipRow _gripRow;
        private Point _gripStart;
        private Size _gripSlack;
        private bool _starting;
        private bool _reordering;
        private int _dropIndex = -1;
        private Point _lastDragPoint;
        private bool _outside;
        /// <summary>Windows の「アニメーション効果」が入っているか。切っている人には、動きを付けずにすぐ動かす。</summary>
        private bool _moving;
        private bool _scrolling;
        private DispatcherTimer _autoScroll;
        private FrameworkElement _holder;

        private double _liftHeight;
        private double _liftHold;
        private double _liftTop;
        private double _liftPad;
        private double _liftLeft;
        private double _liftScale = 1;
        private int _landing;

        /// <summary>今、並べ替えられるか。</summary>
        private bool CanReorder => !_easy && _filter == ClipFilter.Snippets && SearchBox.Text.Trim().Length == 0
            && (_mode == Mode.Open || _mode == Mode.Hold) && _rows.Count > 1;

        /// <summary>つまみを出すかどうかを、一覧に知らせる。一覧を作り直したときと、検索が変わったときに呼ぶ。</summary>
        private void UpdateReorder()
        {
            Reorder.SetEnabled(Items, CanReorder);
        }

        /// <summary>行の左のつまみを押した。ここは並べ替えのための場所なので、少し動かしただけで始める。</summary>
        private void OnGripPress(object sender, MouseButtonEventArgs e)
        {
            Grip(((FrameworkElement)sender).DataContext as ClipRow, e, new Size(SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance));
        }

        /// <summary>行を押した。slack より動かしたらドラッグを始める。</summary>
        private void Grip(ClipRow row, MouseEventArgs e, Size slack)
        {
            SettleRows();
            if (!CanReorder || row == null || !row.Clip.IsSnippet) return;
            _gripRow = row;
            _gripStart = e.GetPosition(Items);
            _gripSlack = slack;
        }

        /// <summary>一覧の上でマウスが動いた。ドラッグを始めたり、置く場所を決めたりする。動かしていれば true。</summary>
        private bool ReorderMove(MouseEventArgs e)
        {
            if (_gripRow == null) return false;
            if (_starting) return true;
            if (e.LeftButton != MouseButtonState.Pressed) { StopReorder(false); return false; }
            Point at = e.GetPosition(Items);
            if (!_reordering)
            {
                Vector moved = at - _gripStart;
                if (Math.Abs(moved.X) < _gripSlack.Width && Math.Abs(moved.Y) < _gripSlack.Height) return false;
                _lastDragPoint = at;
                // つかみ直した瞬間や並べ直した瞬間に、「動いた」の知らせが割り込んでくることがある。始め終わるまでは受け取らない
                _starting = true;
                try { StartReorder(_gripRow); }
                finally { _starting = false; }
                if (!_reordering) return false;
            }
            // 描き直すたびに、マウスが止まっていても「動いた」が来る。何もしない（また描き直すと、いつまでも続く）
            else if (at == _lastDragPoint) return true;
            _lastDragPoint = at;
            ShowDrop(!_scrolling);
            return true;
        }

        private void StartReorder(ClipRow grip)
        {
            // Alt を押しながらのときも、離して貼り付かないように、開いたままにする
            if (_mode == Mode.Hold) KeepOpen();
            // 動かした後に離しても、押したことにはしない（ダブルクリックの2回目で動かしたときも、貼り付けない）
            _pressedRow = null;
            _clickedRow = null;
            Items.SelectedItem = grip;
            // 先につかみ直す。つまみ（ボタン）が離したことを知らせてくるので、それで止めないように。
            // 一覧（ListBox）そのものにつかませると、外へ出たときに勝手にスクロールして選び直すので、中のスクロール部分につかませる
            _holder = (FrameworkElement)Scroller ?? Items;
            _holder.CaptureMouse();
            Items.UpdateLayout();
            var item = Items.ItemContainerGenerator.ContainerFromItem(grip) as ListBoxItem;
            if (item == null || _gripRow != grip) { StopReorder(false); return; }
            _liftHeight = item.ActualHeight;
            _liftHold = Math.Max(0, Math.Min(_liftHeight, _gripStart.Y - Laid(item).Y));
            Lift(item);
            _moving = Native.AnimationsOn();
            _reordering = true;
            _outside = _scrolling = false;
            // 今見えている行を、ずれていないものとして控える。ここから先のずれは、動きを付けて見せる
            _pass++;
            for (int i = 0; i < _rows.Count; i++)
                if (Items.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem shown) Shift(shown, _rows[i], 0, false);
            _holder.Cursor = GrabCursor.Closed;
            Mouse.UpdateCursor();
            Items.LayoutUpdated += OnLiftLayout;
            if (_autoScroll == null)
            {
                _autoScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
                _autoScroll.Tick += (s, a) => AutoScroll();
            }
        }

        /// <summary>一覧の上端・下端に近づけている間は、その向きにスクロールする。下の方のものを一番上へ運べるように。近いほど速い。</summary>
        private double ScrollStep()
        {
            double y = _lastDragPoint.Y, bottom = Items.ActualHeight - AutoScrollEdge;
            return _outside ? 0 : y < AutoScrollEdge ? -(AutoScrollEdge - y) / 2 - 2 : y > bottom ? (y - bottom) / 2 + 2 : 0;
        }

        private void AutoScroll()
        {
            ScrollViewer scroller = Scroller;
            if (!_reordering || scroller == null) return;
            double to = Math.Max(0, Math.Min(scroller.ScrollableHeight, scroller.VerticalOffset + ScrollStep()));
            _scrolling = Math.Abs(to - scroller.VerticalOffset) > 0.01;
            // 端まで来たら休む。マウスが動けば、ShowDrop がまた始める
            if (!_scrolling) { _autoScroll.Stop(); return; }
            scroller.ScrollToVerticalOffset(to);
            Items.UpdateLayout();       // ずれは OnLiftLayout が合わせ直す
        }

        /// <summary>
        /// 一覧の並べ直しが済んだところ（画面に出る前）。スクロールで部品が別の行に使い回されていたら、ずれを合わせ直す。
        /// ずれは RenderTransform なので、直しても並べ直しは起きず、ここへ戻ってくることはない。
        /// </summary>
        private void OnLiftLayout(object sender, EventArgs e)
        {
            if (_reordering) ShowDrop(false);
        }

        /// <summary>行の左上の、一覧の中での位置。よけている分は含まない。</summary>
        private Point Laid(ListBoxItem item)
        {
            return VisualTreeHelper.GetParent(item) is Visual panel
                ? panel.TransformToVisual(Items).Transform(new Point()) + VisualTreeHelper.GetOffset(item) : new Point();
        }

        /// <summary>浮かせた行をマウスに合わせ、置く場所を決めて、ほかの行をよけさせる。animate でなければ、すぐに動かす。</summary>
        private void ShowDrop(bool animate)
        {
            int from = _gripRow == null ? -1 : _rows.IndexOf(_gripRow);
            if (from < 0) return;
            Point at = _lastDragPoint;
            double height = Items.ActualHeight;
            _outside = at.X < -OutsideX || at.Y < -OutsideY || at.X > Items.ActualWidth + OutsideX || at.Y > height + OutsideY;

            // 上と下の端で止める。一覧より背の高い行なら、行の端が一覧の端に届くまで
            double end = height - _liftHeight;
            _liftTop = Math.Max(Math.Min(0, end), Math.Min(Math.Max(0, end), at.Y - _liftHold));

            var shown = new List<ListBoxItem>();
            var places = new List<(double, double)>();
            int first = -1;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (Items.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem item)
                {
                    if (first < 0) first = i;
                    shown.Add(item);
                    places.Add((Laid(item).Y, item.ActualHeight));
                }
                else if (first >= 0) break;
            }
            if (first < 0) return;
            _dropIndex = _outside ? from : RowLift.DropIndex(from, first, places, _liftTop, _liftTop + _liftHeight);

            _pass++;
            for (int k = 0; k < shown.Count; k++)
                Shift(shown[k], _rows[first + k], RowLift.Shift(first + k, from, _dropIndex, _liftHeight), animate);
            // 今はどの行にも使われていない部品は、ずれたまま次に使われないよう、ここで戻す
            foreach (ListBoxItem idle in _shifted.Where(s => s.Value.Seen != _pass).Select(s => s.Key).ToList()) Unshift(idle);

            MoveLifted(_liftTop);
            double shade = _outside ? 0.5 : 1;
            if (Lifted.Opacity != shade) Lifted.Opacity = shade;

            // 端にいる間だけ動かす。つかんだまま止まっている間に、何もしていないのに CPU を使わないように
            if (ScrollStep() == 0) { _autoScroll.Stop(); _scrolling = false; }
            else if (!_autoScroll.IsEnabled) _autoScroll.Start();
        }

        /// <summary>行を to までずらす。動かしている行そのものは隠す（浮かせた絵の方を見せる）。</summary>
        private void Shift(ListBoxItem item, object row, double to, bool animate)
        {
            double opacity = row == _gripRow ? 0 : 1;
            if (item.Opacity != opacity) item.Opacity = opacity;
            bool same = _shifted.TryGetValue(item, out Shifted now) && now.Row == row;
            if (now == null) _shifted[item] = now = new Shifted();
            now.Seen = _pass;
            if (same && now.To == to) return;
            now.Row = row;
            now.To = to;
            if (!(item.RenderTransform is TranslateTransform place)) item.RenderTransform = place = new TranslateTransform();
            // 別の行に使い回された部品は、前の行のずれから動いて見えないよう、すぐに合わせる
            if (animate && same && _moving) place.BeginAnimation(TranslateTransform.YProperty, Glide(to, ShiftTime));
            else
            {
                place.BeginAnimation(TranslateTransform.YProperty, null);
                place.Y = to;
            }
        }

        private void Unshift(ListBoxItem item)
        {
            item.ClearValue(RenderTransformProperty);
            item.ClearValue(OpacityProperty);
            _shifted.Remove(item);
        }

        private static DoubleAnimation Glide(double to, int time) =>
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(time)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };

        /// <summary>つかんだ行を、影の付いた1枚の絵にして一覧の上に出す。動かしている間は、この絵の位置だけを変える。</summary>
        private void Lift(ListBoxItem item)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double pad = Math.Ceiling(16 * dpi.DpiScaleX) / dpi.DpiScaleX, width = item.ActualWidth, height = item.ActualHeight;
            var whole = new Rect(0, 0, width, height);
            Rect box = item.Template.FindName("Box", item) is FrameworkElement b ? b.TransformToAncestor(item).TransformBounds(new Rect(b.RenderSize)) : whole;
            var drawing = new DrawingVisual();
            using (DrawingContext dc = drawing.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(pad, pad));
                // ぼかし（Effect）は動かすたびに計算し直しになって重いので、薄い角丸を重ねて影に見せる
                var shade = new SolidColorBrush(Color.FromArgb((byte)(Theme.IsDark ? 20 : 9), 0, 0, 0));
                for (int k = 6; k >= 1; k--)
                {
                    Rect wide = box;
                    wide.Inflate(k * 1.6, k * 1.6);
                    wide.Offset(0, 3);
                    dc.DrawRoundedRectangle(shade, null, wide, 7 + k * 1.6, 7 + k * 1.6);
                }
                dc.DrawRoundedRectangle((Brush)FindResource("Paper"), null, box, 7, 7);
                // VisualBrush の座標は、行の親（一覧の中身）から見た位置になる
                var place = new Rect((Point)VisualTreeHelper.GetOffset(item), whole.Size);
                dc.DrawRectangle(new VisualBrush(item) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = place, Stretch = Stretch.Fill }, null, whole);
                Rect line = box;
                line.Inflate(-0.5, -0.5);
                dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Edge"), 1), line, 6.5, 6.5);
                dc.Pop();
            }
            var image = new RenderTargetBitmap((int)Math.Ceiling((width + pad * 2) * dpi.DpiScaleX), (int)Math.Ceiling((height + pad * 2) * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            image.Render(drawing);
            image.Freeze();
            _liftPad = pad;
            _liftLeft = Laid(item).X;
            _liftScale = dpi.DpiScaleY;
            ShowLifted(image);
        }

        private void ShowLifted(BitmapSource image)
        {
            Lifted.Source = image;
            Lifted.Width = image.Width;
            Lifted.Height = image.Height;
            Lifted.Opacity = 1;
            Canvas.SetLeft(Lifted, _liftLeft - _liftPad);
            Canvas.SetTop(Lifted, -_liftPad);
            LiftLayer.Visibility = Visibility.Visible;
        }

        /// <summary>浮かせた絵の位置。画面の点に合わせて、にじまないようにする。</summary>
        private void MoveLifted(double top)
        {
            var place = (TranslateTransform)Lifted.RenderTransform;
            double y = Math.Round(top * _liftScale) / _liftScale;
            if (!place.HasAnimatedProperties && place.Y == y) return;
            place.BeginAnimation(TranslateTransform.YProperty, null);
            place.Y = y;
        }

        private void OnItemsMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_gripRow == null) return;
            bool was = _reordering;
            if (was)
            {
                _lastDragPoint = e.GetPosition(Items);
                ShowDrop(false);
            }
            StopReorder(was && !_outside);
            if (was) e.Handled = true;      // 行の上で離しても、選んだり貼ったりしない
        }

        private void OnItemsLostCapture(object sender, MouseEventArgs e)
        {
            // 中のつまみが離したときの知らせも、ここへ上がってくる。一覧そのものが離したときだけ止める
            if (_reordering && e.OriginalSource == _holder) StopReorder(false);
        }

        /// <summary>ドラッグを終える。apply なら、決めた場所へ動かす。そうでなければ元のまま。どちらも、浮かせた行を置く所まで滑らせる。</summary>
        private void StopReorder(bool apply)
        {
            ClipRow row = _gripRow;
            int drop = _dropIndex;
            bool was = _reordering;
            _gripRow = null;
            _reordering = false;
            _dropIndex = -1;
            FrameworkElement holder = _holder;
            _holder = null;
            if (!was)
            {
                // 始められなかったとき。つかんだままにすると、どこを押してもここへ来てしまう
                if (holder != null && holder.IsMouseCaptured) holder.ReleaseMouseCapture();
                return;
            }
            _autoScroll.Stop();
            Items.LayoutUpdated -= OnLiftLayout;
            holder.ClearValue(CursorProperty);
            if (holder.IsMouseCaptured) holder.ReleaseMouseCapture();
            Mouse.UpdateCursor();

            int from = _rows.IndexOf(row);
            var image = (BitmapSource)Lifted.Source;
            if (apply && from >= 0 && drop >= 0 && drop != from && drop != from + 1)
            {
                bool moved = drop < _rows.Count
                    ? _store.MoveSnippet(row.Clip, _rows[drop].Clip, false)
                    : _store.MoveSnippet(row.Clip, _rows[_rows.Count - 1].Clip, true);
                SettleRows();
                if (!moved) return;
                ShowMoved(row.Clip);
                Items.UpdateLayout();
                Land(Items.SelectedItem, image, LandTime);
                return;
            }
            // 動かさないとき。よけていた行も、一緒に元の場所へ戻す
            foreach (KeyValuePair<ListBoxItem, Shifted> s in _shifted)
                if (s.Value.Row != row) Shift(s.Key, s.Value.Row, 0, true);
            Land(row, image, ShiftTime);
        }

        /// <summary>浮かせた行を、置く場所まで滑らせてから消す。動きを切っているときと、置く場所が見えていないときは、すぐに消す。</summary>
        private void Land(object row, BitmapSource image, int time)
        {
            if (image == null || !_moving || !(Items.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)) { SettleRows(); return; }
            if (!_shifted.ContainsKey(item)) _shifted[item] = new Shifted { Row = row };
            item.Opacity = 0;
            ShowLifted(image);
            MoveLifted(_liftTop);
            int landing = ++_landing;
            DoubleAnimation glide = Glide(Laid(item).Y, time);
            glide.Completed += (s, e) => { if (landing == _landing) SettleRows(); };
            ((TranslateTransform)Lifted.RenderTransform).BeginAnimation(TranslateTransform.YProperty, glide);
        }

        /// <summary>
        /// 並べ替えで付けたずれと透明を、控えてある部品すべてから外し、浮かせた絵を消す。
        /// ドラッグが終わる道は、どれも最後にここを通る。滑っている途中に次の操作が来たときも、ここですぐに終わらせる。
        /// </summary>
        private void SettleRows()
        {
            if (_reordering) return;
            _landing++;
            foreach (ListBoxItem item in _shifted.Keys.ToList()) Unshift(item);
            if (LiftLayer.Visibility != Visibility.Visible) return;
            LiftLayer.Visibility = Visibility.Collapsed;
            MoveLifted(0);
            Lifted.Source = null;
        }

        /// <summary>ドラッグしていればやめて、動きも付けずにすぐ元に戻す。一覧を作り直すとき、閉じるとき、画面の拡大率が変わったとき。</summary>
        private void DropReorder()
        {
            StopReorder(false);
            SettleRows();
        }

        /// <summary>選んでいる登録を、1つ上（step=-1）か下（+1）へ動かす。Ctrl+↑↓ と、右クリックの「上へ」「下へ」。</summary>
        private void MoveSelectedSnippet(int step)
        {
            if (!CanReorder || !(Items.SelectedItem is ClipRow row) || !row.Clip.IsSnippet) return;
            int from = _rows.IndexOf(row), to = from + step;
            if (from < 0 || to < 0 || to >= _rows.Count) return;
            if (_store.MoveSnippet(row.Clip, _rows[to].Clip, step > 0)) ShowMoved(row.Clip);
        }

        /// <summary>動かした後の一覧。動かしたものを選んだまま、見える所に出す。</summary>
        private void ShowMoved(Clip moved)
        {
            ScrollViewer scroller = Scroller;
            double offset = scroller?.VerticalOffset ?? 0;
            Reload(_filter, moved);
            scroller = Scroller;
            if (scroller == null) return;
            // 一覧が飛ばないよう、前のスクロール位置に戻してから、動かしたものが見えるようにする
            scroller.ScrollToVerticalOffset(offset);
            Items.UpdateLayout();
            Items.ScrollIntoView(Items.SelectedItem);
        }
    }
}
