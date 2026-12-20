using System.Windows;
using System.Windows.Media;

namespace Coppe.UI
{
    /// <summary>タブに付けるアイコン。お試しの設定で、出すか、色を付けるかを切り替える。</summary>
    public static class Look
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
            "Icon", typeof(Geometry), typeof(Look), new PropertyMetadata(null));

        /// <summary>アイコンの色。色なしのときは null で、文字と同じ色になる。</summary>
        public static readonly DependencyProperty IconBrushProperty = DependencyProperty.RegisterAttached(
            "IconBrush", typeof(Brush), typeof(Look), new PropertyMetadata(null));

        /// <summary>0 出さない、1 色なし、2 色付き。</summary>
        public static readonly DependencyProperty IconModeProperty = DependencyProperty.RegisterAttached(
            "IconMode", typeof(int), typeof(Look), new PropertyMetadata(0));

        public static Geometry GetIcon(DependencyObject d) => (Geometry)d.GetValue(IconProperty);
        public static void SetIcon(DependencyObject d, Geometry value) => d.SetValue(IconProperty, value);
        public static Brush GetIconBrush(DependencyObject d) => (Brush)d.GetValue(IconBrushProperty);
        public static void SetIconBrush(DependencyObject d, Brush value) => d.SetValue(IconBrushProperty, value);
        public static int GetIconMode(DependencyObject d) => (int)d.GetValue(IconModeProperty);
        public static void SetIconMode(DependencyObject d, int value) => d.SetValue(IconModeProperty, value);
    }
}
