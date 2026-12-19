using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>
    /// 画面の一部を四角く囲んでもらう。止めた画面を全体に出し、その上で囲む。
    /// 動いているもの（動画やすぐ消える案内）の文字も読めるように。
    /// </summary>
    internal sealed class RegionWindow : Window
    {
        private const int MinSize = 6;

        private readonly BitmapSource _screen;
        private readonly Box _area;
        private readonly IntPtr _hwnd;
        private readonly Canvas _canvas = new Canvas();
        private readonly Image _image;
        private readonly Path _shade = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
        private readonly Rectangle _frame = new Rectangle { StrokeThickness = 2, Visibility = Visibility.Collapsed };
        private readonly Border _hint;
        private Native.POINT? _start;
        private bool _done;

        /// <summary>囲み終わった。やめたときは null。</summary>
        public event Action<BitmapSource> Finished;

        public RegionWindow(BitmapSource screen, Box area)
        {
            _screen = screen;
            _area = area;
            Title = "coppe 読み取る所を囲む";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            FontFamily = (FontFamily)FindResource("UiFont");
            AutomationProperties.SetName(this, "読み取りたい所を囲んでください");

            _image = new Image { Source = screen, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
            _frame.Stroke = (Brush)FindResource("Crust");
            var words = new TextBlock { FontSize = 16 };
            words.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            words.Inlines.Add(new Run("読み取りたい所を囲む　　"));
            words.Inlines.Add(new Run("Esc ") { FontWeight = FontWeights.Bold });
            words.Inlines.Add(new Run("やめる"));
            _hint = new Border { Padding = new Thickness(18, 10, 18, 10), CornerRadius = new CornerRadius(6), Child = words, IsHitTestVisible = false };
            _hint.SetResourceReference(Border.BackgroundProperty, "Paper");
            _canvas.Children.Add(_image);
            _canvas.Children.Add(_shade);
            _canvas.Children.Add(_frame);
            _canvas.Children.Add(_hint);
            Content = _canvas;

            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            int none = 1;
            Native.DwmSetWindowAttribute(_hwnd, 3, ref none, sizeof(int));      // 出るときの動きを付けない
            Cover();
            SizeChanged += (s, e) => Arrange();
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(() => { Cover(); Arrange(); }));
            Deactivated += (s, e) => Finish(null);
            PreviewKeyDown += OnKey;
            PreviewKeyUp += (s, e) => { if (e.Key == Key.System) e.Handled = true; };   // Alt を離してもメニューに移らない
            MouseLeftButtonDown += OnPress;
            MouseMove += (s, e) => { if (_start != null) Arrange(); };
            MouseLeftButtonUp += OnRelease;
            MouseRightButtonUp += (s, e) => Finish(null);
        }

        public void Open()
        {
            Show();
            Cover();
            Arrange();
            ForegroundWindow.Activate(_hwnd);
            Activate();
            Focus();
        }

        private void Cover()
        {
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _area.Left, _area.Top, _area.Width, _area.Height, Native.SWP_NOACTIVATE);
        }

        /// <summary>画面の1ドットが、この窓の中でいくつになるか。</summary>
        private double Unit => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.M11 ?? 1;

        /// <summary>囲んでいる範囲。止めた画面の左上から数えたドット。</summary>
        private Int32Rect Selected()
        {
            Native.GetCursorPos(out Native.POINT now);
            return Selected(now);
        }

        private Int32Rect Selected(Native.POINT now)
        {
            if (_start == null) return Int32Rect.Empty;
            int left = Math.Max(_area.Left, Math.Min(now.X, _start.Value.X)), right = Math.Min(_area.Right, Math.Max(now.X, _start.Value.X));
            int top = Math.Max(_area.Top, Math.Min(now.Y, _start.Value.Y)), bottom = Math.Min(_area.Bottom, Math.Max(now.Y, _start.Value.Y));
            return new Int32Rect(left - _area.Left, top - _area.Top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }

        private void Arrange()
        {
            double unit = Unit;
            _image.Width = _area.Width * unit;
            _image.Height = _area.Height * unit;
            Int32Rect s = Selected();
            var hole = new Rect(s.X * unit, s.Y * unit, s.Width * unit, s.Height * unit);
            var shade = new GeometryGroup { FillRule = FillRule.EvenOdd };
            shade.Children.Add(new RectangleGeometry(new Rect(0, 0, _image.Width, _image.Height)));
            if (s.Width > 0 && s.Height > 0) shade.Children.Add(new RectangleGeometry(hole));
            _shade.Data = shade;

            _frame.Visibility = _start != null ? Visibility.Visible : Visibility.Collapsed;
            _hint.Visibility = _start == null ? Visibility.Visible : Visibility.Collapsed;
            if (_start != null)
            {
                Canvas.SetLeft(_frame, hole.X - 2);
                Canvas.SetTop(_frame, hole.Y - 2);
                _frame.Width = hole.Width + 4;
                _frame.Height = hole.Height + 4;
                return;
            }
            // 案内は、マウスのある画面の上の方に出す
            Native.GetCursorPos(out Native.POINT mouse);
            Box screen = ForegroundWindow.WorkArea(new Box(mouse.X, mouse.Y, mouse.X, mouse.Y), out _);
            _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_hint, ((screen.Left + screen.Right) / 2.0 - _area.Left) * unit - _hint.DesiredSize.Width / 2);
            Canvas.SetTop(_hint, (screen.Top - _area.Top) * unit + 40);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (e.Key == Key.Escape || (e.Key == Key.System && (e.SystemKey == Key.Escape || e.SystemKey == Key.F4))) Finish(null);
        }

        /// <summary>ボタンを押した（離した）ときの場所。動きが遅れている間に、マウスは先へ進んでいることがある。</summary>
        private static Native.POINT ClickedAt()
        {
            int at = Native.GetMessagePos();
            return new Native.POINT { X = (short)(at & 0xFFFF), Y = (short)(at >> 16) };
        }

        private void OnPress(object sender, MouseButtonEventArgs e)
        {
            _start = ClickedAt();
            CaptureMouse();
            Arrange();
        }

        private void OnRelease(object sender, MouseButtonEventArgs e)
        {
            if (_start == null) return;
            Int32Rect s = Selected(ClickedAt());
            _start = null;
            ReleaseMouseCapture();
            // 押しただけのときは、囲み直せるように待つ
            if (s.Width < MinSize || s.Height < MinSize) { Arrange(); return; }
            var part = new CroppedBitmap(_screen, s);
            part.Freeze();
            Finish(part);
        }

        private void Finish(BitmapSource part)
        {
            if (_done) return;
            _done = true;
            Hide();
            Finished?.Invoke(part);
            _image.Source = null;
            Close();
        }
    }
}
