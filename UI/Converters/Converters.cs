using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using LightCalcs.Domain;
using LightCalcs.UI.ViewModels;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool flag = value is bool b && b;
            bool invert = parameter is string s && s == "Invert";
            if (invert) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is Visibility v && v == Visibility.Visible;
        }
    }

    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool b && !b;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool b && !b;
        }
    }

    public class EnumToStringConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return "";
            return value.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || targetType == null) return null;
            string str = value.ToString();
            if (Enum.IsDefined(targetType, str))
                return Enum.Parse(targetType, str);
            return null;
        }
    }

    /// <summary>
    /// Converts a <see cref="ResultQuantity"/> to its display name from the quantity registry
    /// for the ComboBox in the Results tab.
    /// </summary>
    public class ResultQuantityToDisplayNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is ResultQuantity q && QuantityRegistry.IsRegistered(q))
                return UiText.T(QuantityRegistry.Get(q).DisplayName);
            return value?.ToString() ?? "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Text of a number field to its value and back (<see cref="NumberInput"/>: a comma and a dot both mark decimals).
    /// Text that is not a number is a conversion error, which the field shows. Bind with UpdateSourceTrigger=LostFocus:
    /// with PropertyChanged WPF rewrites the text after every key, so "0." turns into "0" and "0.5" ends up as "5".
    /// </summary>
    public class NumberFieldConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is double d ? NumberInput.Format(d) : value?.ToString() ?? "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => NumberInput.TryParse(value as string, out double d) ? d : DependencyProperty.UnsetValue;
    }

    /// <summary>Shows a <see cref="MountingType"/> as readable text ("Ceiling", "Wall") in the Luminaires table.</summary>
    public class MountingToDisplayNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is MountingType m)
                return UiText.T(m == MountingType.WallMounted ? "Wall" : "Ceiling");
            return value?.ToString() ?? "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public class SizeToRectConverter : IMultiValueConverter
    {
        public static readonly SizeToRectConverter Instance = new SizeToRectConverter();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length == 2 && values[0] is double w && values[1] is double h)
                return new Rect(0, 0, w, h);
            return new Rect(0, 0, 0, 0);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>Non-null, non-blank string → Visible. ConverterParameter "Invert" flips it.</summary>
    public class NotEmptyToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value != null && !(value is string s && string.IsNullOrWhiteSpace(s));
            if (parameter is string p && p == "Invert") visible = !visible;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Item count above zero → Visible (bind to a collection's Count). ConverterParameter "Invert" shows the
    /// element when the count is zero, for empty states.
    /// </summary>
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value is int n && n > 0;
            if (parameter is string p && p == "Invert") visible = !visible;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
