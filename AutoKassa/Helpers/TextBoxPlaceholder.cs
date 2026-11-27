using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AutoKassa.Helpers
{
    public static class TextBoxPlaceholder
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(TextBoxPlaceholder), new PropertyMetadata(null, OnTextChanged));

        public static void SetText(DependencyObject element, string value) => element.SetValue(TextProperty, value);
        public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);

        private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not TextBox textBox)
                return;

            textBox.Loaded -= OnLoaded;
            textBox.Loaded += OnLoaded;
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            var textBox = (TextBox)sender;
            var adorner = new PlaceholderAdorner(textBox, GetText(textBox));
            AdornerLayer.GetAdornerLayer(textBox)?.Add(adorner);
        }

        private sealed class PlaceholderAdorner : Adorner
        {
            private readonly TextBox _textBox;
            private readonly string _text;

            public PlaceholderAdorner(TextBox textBox, string text) : base(textBox)
            {
                _textBox = textBox;
                _text = text;
                IsHitTestVisible = false;
                _textBox.TextChanged += OnStateChanged;
                _textBox.GotKeyboardFocus += OnStateChanged;
                _textBox.LostKeyboardFocus += OnStateChanged;
                _textBox.Unloaded += OnUnloaded;
            }

            private void OnStateChanged(object sender, RoutedEventArgs e) => InvalidateVisual();

            private void OnUnloaded(object sender, RoutedEventArgs e)
            {
                _textBox.TextChanged -= OnStateChanged;
                _textBox.GotKeyboardFocus -= OnStateChanged;
                _textBox.LostKeyboardFocus -= OnStateChanged;
                _textBox.Unloaded -= OnUnloaded;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                if (_textBox.IsKeyboardFocusWithin || !string.IsNullOrEmpty(_textBox.Text) || string.IsNullOrEmpty(_text))
                    return;

                var formattedText = new FormattedText(
                    _text,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(_textBox.FontFamily, _textBox.FontStyle, _textBox.FontWeight, _textBox.FontStretch),
                    _textBox.FontSize,
                    new SolidColorBrush(Color.FromRgb(0x98, 0xA2, 0xB3)),
                    VisualTreeHelper.GetDpi(_textBox).PixelsPerDip);
                var point = new Point(
                    _textBox.Padding.Left + _textBox.BorderThickness.Left,
                    (_textBox.ActualHeight - formattedText.Height) / 2);
                drawingContext.DrawText(formattedText, point);
            }
        }
    }
}
