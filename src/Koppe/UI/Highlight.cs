using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Koppe.Core;

namespace Koppe.UI
{
    /// <summary>検索で当たった所に線を引いて表示する。TextBlock に付けて使う。</summary>
    public static class Highlight
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(Highlight), new PropertyMetadata(null, OnChanged));

        public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
            "Terms", typeof(string[]), typeof(Highlight), new PropertyMetadata(null, OnChanged));

        public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
        public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);
        public static string[] GetTerms(DependencyObject d) => (string[])d.GetValue(TermsProperty);
        public static void SetTerms(DependencyObject d, string[] value) => d.SetValue(TermsProperty, value);

        private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var block = (TextBlock)d;
            string text = GetText(d) ?? "";
            string[] terms = GetTerms(d);
            block.Inlines.Clear();
            if (terms == null || terms.Length == 0)
            {
                block.Text = text;
                return;
            }

            int position = 0;
            foreach (KeyValuePair<int, int> hit in ClipText.Matches(text, terms))
            {
                if (hit.Key > position) block.Inlines.Add(new Run(text.Substring(position, hit.Key - position)));
                block.Inlines.Add(new Run(text.Substring(hit.Key, hit.Value - hit.Key))
                {
                    FontWeight = FontWeights.Bold, TextDecorations = TextDecorations.Underline,
                });
                position = hit.Value;
            }
            if (position < text.Length) block.Inlines.Add(new Run(text.Substring(position)));
        }
    }
}
