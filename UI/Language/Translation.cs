using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace LightCalcs.UI.Language
{
    /// <summary>
    /// A text of the XAML in the window's language: <c>Text="{t:T 'Read rooms'}"</c>. Read when the window is made. The markup
    /// compiler takes no ' inside the quotation marks, so the XAML has ’ there.
    /// </summary>
    [MarkupExtensionReturnType(typeof(string))]
    public class TExtension : MarkupExtension
    {
        public TExtension() { }
        public TExtension(string text) { Text = text; }

        [ConstructorArgument("text")]
        public string Text { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => UiText.T(Text?.Replace('’', '\''));
    }

    /// <summary>
    /// A text the view model, the engine or the domain wrote in English, in the window's language. ConverterParameter is a pattern
    /// for it, such as "Go to {0}".
    /// </summary>
    public class TranslateConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string text = value?.ToString() ?? "";
            return parameter is string pattern ? UiText.T(pattern, text) : UiText.T(text);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
