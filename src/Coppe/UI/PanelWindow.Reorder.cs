using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Coppe.Core;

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
    /// 登録したものの並べ替え。行の左のつまみをつかんでドラッグするか、Ctrl+↑↓、右クリックの「上へ」「下へ」。
    /// ふつうのモードの「登録済み」タブで、検索していないときだけ。カテゴリで絞っているときは、その中で動かす。
    /// </summary>
    internal partial class PanelWindow
    {
        private const double AutoScrollEdge = 28;

        private ClipRow _gripRow;
        private Point _gripStart;
        private bool _reordering;
        private int _dropIndex = -1;
        private Point _lastDragPoint;
        private DispatcherTimer _autoScroll;
        private UIElement _holder;

        /// <summary>今、並べ替えられるか。</summary>
        private bool CanReorder => !_easy && _filter == ClipFilter.Snippets && SearchBox.Text.Trim().Length == 0
            && (_mode == Mode.Open || _mode == Mode.Hold) && _rows.Count > 1;

        /// <summary>つまみを出すかどうかを、一覧に知らせる。一覧を作り直したときと、検索が変わったときに呼ぶ。</summary>
        private void UpdateReorder()
        {
            Reorder.SetEnabled(Items, CanReorder);
        }

        /// <summary>行の左のつまみを押した。動かしたらドラッグを始める。</summary>
        private void OnGripPress(object sender, MouseButtonEventArgs e)
        {
            if (!CanReorder || !(((FrameworkElement)sender).DataContext is ClipRow row) || !row.Clip.IsSnippet) return;
            _gripRow = row;
            _gripStart = e.GetPosition(Items);
        }

        /// <summary>一覧の上でマウスが動いた。ドラッグを始めたり、置く場所を決めたりする。動かしていれば true。</summary>
        private bool ReorderMove(MouseEventArgs e)
        {
            if (_gripRow == null) return false;
            if (e.LeftButton != MouseButtonState.Pressed) { StopReorder(false); return false; }
            Point at = e.GetPosition(Items);
            if (!_reordering)
            {
                Vector moved = at - _gripStart;
                if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
                StartReorder();
                if (!_reordering) return false;
            }
            _lastDragPoint = at;
            ShowDrop(at);
            return true;
        }

        private void StartReorder()
        {
            // Alt を押しながらのときも、離して貼り付かないように、開いたままにする
            if (_mode == Mode.Hold) KeepOpen();
            // 先につかみ直す。つまみ（ボタン）が離したことを知らせてくるので、それで止めないように。
            // 一覧（ListBox）そのものにつかませると、外へ出たときに勝手にスクロールして選び直すので、中のスクロール部分につかませる
            _holder = (UIElement)Scroller ?? Items;
            _holder.CaptureMouse();
            _reordering = true;
            Items.SelectedItem = _gripRow;
            if (_autoScroll == null)
            {
                _autoScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
                _autoScroll.Tick += (s, a) => AutoScroll();
            }
            _autoScroll.Start();
        }

        /// <summary>一覧の上端・下端に近づけている間は、その向きにスクロールする。下の方のものを一番上へ運べるように。</summary>
        private void AutoScroll()
        {
            ScrollViewer scroller = Scroller;
            if (!_reordering || scroller == null) return;
            double y = _lastDragPoint.Y, height = Items.ActualHeight;
            double step = y < AutoScrollEdge ? -(AutoScrollEdge - y) / 2 - 2 : y > height - AutoScrollEdge ? (y - (height - AutoScrollEdge)) / 2 + 2 : 0;
            if (step == 0) return;
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + step);
            Items.UpdateLayout();
            ShowDrop(_lastDragPoint);
        }

        /// <summary>置く場所（行と行の間）を決めて、線を出す。今と同じ場所なら線は出さない。</summary>
        private void ShowDrop(Point at)
        {
            if (_gripRow == null) return;
            int from = _rows.IndexOf(_gripRow);
            _dropIndex = _rows.Count;
            double lineY = double.NaN;
            ListBoxItem last = null;
            int lastIndex = -1;
            DimDragged();
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!(Items.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem item) || !item.IsVisible) continue;
                double top = item.TranslatePoint(new Point(), Items).Y;
                if (top + item.ActualHeight < 0) continue;
                if (at.Y < top + item.ActualHeight / 2) { _dropIndex = i; lineY = top; break; }
                last = item;
                lastIndex = i;
            }
            // 見つからなければ、線を出した行（見えている最後の行）のすぐ後ろ。本当の最後の行なら、一覧の一番最後と同じ
            if (double.IsNaN(lineY) && last != null)
            {
                lineY = last.TranslatePoint(new Point(), Items).Y + last.ActualHeight;
                _dropIndex = lastIndex + 1;
            }
            bool same = _dropIndex == from || _dropIndex == from + 1 || double.IsNaN(lineY);
            DropLine.Visibility = same ? Visibility.Collapsed : Visibility.Visible;
            if (!same) DropLine.Margin = new Thickness(14, Math.Max(0, Math.Min(Items.ActualHeight - 2, lineY - 1)), 14, 0);
        }

        private void OnItemsMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_gripRow == null) return;
            bool was = _reordering;
            Point at = e.GetPosition(Items);
            bool inside = at.X >= 0 && at.Y >= 0 && at.X <= Items.ActualWidth && at.Y <= Items.ActualHeight;
            StopReorder(was && inside);
            if (was) e.Handled = true;      // 行の上で離しても、選んだり貼ったりしない
        }

        private void OnItemsLostCapture(object sender, MouseEventArgs e)
        {
            // 中のつまみが離したときの知らせも、ここへ上がってくる。一覧そのものが離したときだけ止める
            if (_reordering && e.OriginalSource == _holder) StopReorder(false);
        }

        /// <summary>動かしている行を薄くする。行の部品は使い回されるので、そのたびに付け直す。</summary>
        private void DimDragged()
        {
            foreach (object row in _rows)
                if (Items.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
                    item.Opacity = _reordering && row == _gripRow ? 0.4 : 1;
        }

        /// <summary>ドラッグを終える。apply なら、決めた場所へ動かす。そうでなければ元のまま。</summary>
        private void StopReorder(bool apply)
        {
            ClipRow row = _gripRow;
            int drop = _dropIndex;
            bool was = _reordering;
            _gripRow = null;
            _reordering = false;
            _dropIndex = -1;
            _autoScroll?.Stop();
            DropLine.Visibility = Visibility.Collapsed;
            if (was) DimDragged();
            UIElement holder = _holder;
            _holder = null;
            if (holder != null && holder.IsMouseCaptured) holder.ReleaseMouseCapture();
            if (!apply || row == null) return;
            int from = _rows.IndexOf(row);
            if (from < 0 || drop < 0 || drop == from || drop == from + 1) return;
            bool moved = drop < _rows.Count
                ? _store.MoveSnippet(row.Clip, _rows[drop].Clip, false)
                : _store.MoveSnippet(row.Clip, _rows[_rows.Count - 1].Clip, true);
            if (moved) ShowMoved(row.Clip);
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
