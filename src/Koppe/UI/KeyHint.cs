using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Koppe.UI
{
    /// <summary>キーの形と言葉を並べたボタン。押せるキーがないときは、キーの代わりに絵を出すか、言葉だけにする。</summary>
    public sealed class KeyHint : Button
    {
        public static readonly DependencyProperty CapProperty = DependencyProperty.Register(nameof(Cap), typeof(string), typeof(KeyHint), new PropertyMetadata(""));
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(KeyHint), new PropertyMetadata(""));
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(KeyHint));

        public string Cap
        {
            get => (string)GetValue(CapProperty);
            set => SetValue(CapProperty, value);
        }

        public string Label
        {
            get => (string)GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public Geometry Icon
        {
            get => (Geometry)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }
    }
}
