using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Coppe.UI
{
    /// <summary>
    /// 画面の上に重ねて出す、確かめの小さな枠。Windows の標準の小窓の代わり。
    /// ボタンには押すと起きることを書き、危ないほうは赤くする。Esc は、何もしない方。
    /// </summary>
    internal sealed class AskOverlay : Grid
    {
        private readonly TextBlock _title = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _item = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _itemBox;
        private readonly TextBlock _text = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 0, 0, 16) };
        private readonly Button _keep, _go;
        private Action _yes, _no;
        private IInputElement _before;

        public AskOverlay()
        {
            Background = new SolidColorBrush(Color.FromArgb(0x52, 0x17, 0x20, 0x2B));
            Visibility = Visibility.Collapsed;
            Panel.SetZIndex(this, 100);
            _text.Foreground = new SolidColorBrush(Color.FromRgb(0x3D, 0x48, 0x56));
            _itemBox = new Border
            {
                Background = (Brush)Application.Current.FindResource("Soft"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 12),
                Child = _item,
            };
            _keep = new Button { Style = (Style)Application.Current.FindResource("Plain") };
            _go = new Button { Style = (Style)Application.Current.FindResource("Main"), Margin = new Thickness(10, 0, 0, 0) };
            _keep.Click += (s, e) => Keep();
            _go.Click += (s, e) => Yes();
            var buttons = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(_go, Dock.Right);
            buttons.Children.Add(_keep);
            buttons.Children.Add(_go);

            var stack = new StackPanel();
            stack.Children.Add(_title);
            stack.Children.Add(new Border { Height = 10 });
            stack.Children.Add(_itemBox);
            stack.Children.Add(_text);
            stack.Children.Add(buttons);
            var card = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 18, 20, 16),
                Margin = new Thickness(24),
                MaxWidth = 380,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.28, Color = Color.FromRgb(0x17, 0x20, 0x2B) },
                Child = stack,
            };
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
            Children.Add(card);
        }

        public bool IsOpen => Visibility == Visibility.Visible;

        /// <param name="item">何についての確かめか（消すものの中身など）。なければ null。</param>
        /// <param name="go">する方のボタン。null なら「閉じる」だけの知らせ。</param>
        /// <param name="danger">元に戻せないこと。赤くして、最初は「しない方」を選んでおく。</param>
        public void Show(string title, string text, string item, string keep, string go, bool danger, Action yes, Action no = null)
        {
            _before = Keyboard.FocusedElement;
            _title.Text = title;
            _text.Text = text;
            _item.Text = item ?? "";
            _itemBox.Visibility = string.IsNullOrEmpty(item) ? Visibility.Collapsed : Visibility.Visible;
            _keep.Content = keep;
            _go.Content = go;
            AutomationProperties.SetName(_go, go ?? "");
            _go.Visibility = go == null ? Visibility.Collapsed : Visibility.Visible;
            _go.Background = (Brush)Application.Current.FindResource(danger ? "Danger" : "Brand");
            _yes = yes;
            _no = no;
            Visibility = Visibility.Visible;
            UpdateLayout();
            Button first = danger || go == null ? _keep : _go;      // うっかり Enter を押しても、元に戻せないことは起きない
            first.Focus();
            Keyboard.Focus(first);
        }

        /// <summary>知らせるだけ。</summary>
        public void Tell(string title, string text) => Show(title, text, null, "閉じる", null, false, null);

        /// <summary>しない方（Esc と同じ）。</summary>
        public void Keep()
        {
            if (!IsOpen) return;
            Action no = _no;
            Hide();
            if (no != null) no();
            else if (_before is UIElement before && before.IsVisible) { before.Focus(); Keyboard.Focus(before); }
        }

        /// <summary>何もせずに片付ける（画面ごと閉じるとき）。</summary>
        public void Hide()
        {
            Visibility = Visibility.Collapsed;
            _yes = _no = null;
        }

        private void Yes()
        {
            Action yes = _yes;
            Hide();
            yes?.Invoke();
        }
    }

    /// <summary>終わったことを、その場に小さく出す。OK を押すだけの小窓の代わり。</summary>
    internal sealed class DoneNote : DockPanel
    {
        private readonly TextBlock _text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        public DoneNote()
        {
            Visibility = Visibility.Collapsed;
            var green = new SolidColorBrush(Color.FromRgb(0x2E, 0x6B, 0x3A));
            _text.Foreground = green;
            var check = new Path
            {
                Data = Geometry.Parse("M1,5 L4.5,8.5 L11,1.5"),
                Stroke = green,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 12,
                Height = 10,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform(0, 3),
            };
            SetDock(check, Dock.Left);
            Children.Add(check);
            Children.Add(_text);
        }

        public void Say(string text)
        {
            AutomationProperties.SetAutomationId(_text, Name);
            _text.Text = text.Trim().Replace("。\n", "\n").TrimEnd('。');
            Visibility = Visibility.Visible;
        }
    }
}
