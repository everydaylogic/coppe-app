using System.Windows;
using System.Windows.Media;

namespace Koppe.UI
{
    /// <summary>ボタンに重ねる色。マウスを乗せたときと、押している間。地の色が違っても同じ手応えになる。</summary>
    public static class Press
    {
        public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached("Hover", typeof(Brush), typeof(Press));
        public static readonly DependencyProperty DownProperty = DependencyProperty.RegisterAttached("Down", typeof(Brush), typeof(Press));

        public static Brush GetHover(DependencyObject d) => (Brush)d.GetValue(HoverProperty);
        public static void SetHover(DependencyObject d, Brush value) => d.SetValue(HoverProperty, value);
        public static Brush GetDown(DependencyObject d) => (Brush)d.GetValue(DownProperty);
        public static void SetDown(DependencyObject d, Brush value) => d.SetValue(DownProperty, value);
    }
}
