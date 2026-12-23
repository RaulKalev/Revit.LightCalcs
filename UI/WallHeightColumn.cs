using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LightCalcs.Domain;
using LightCalcs.UI.Language;

namespace LightCalcs.UI
{
    /// <summary>
    /// The Height column of the walls table. A height of 0 means that the wall reaches the ceiling, so the cell says
    /// "Full height"; the number itself shows only while the cell is edited.
    /// </summary>
    public class WallHeightColumn : DataGridTextColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            FrameworkElement element = base.GenerateElement(cell, dataItem);
            if (element is TextBlock text && Binding is Binding edited)
                text.SetBinding(TextBlock.TextProperty, new Binding { Path = edited.Path, Mode = BindingMode.OneWay, Converter = new Shown() });
            return element;
        }

        private sealed class Shown : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is double h ? (h > 0 ? NumberInput.Format(h) : UiText.T("Full height")) : "";

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }
    }
}
