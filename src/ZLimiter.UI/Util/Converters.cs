using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ZLimiter.UI.Util;

/// <summary>long bytes/sec -> "1.2 MB/s".</summary>
public sealed class RateConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is long b ? SpeedFormatter.Rate(b) : "—";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>long bytes -> "3.4 GB".</summary>
public sealed class SizeConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is long b ? SpeedFormatter.Size(b) : "0 B";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>bool -> inverted bool (for IsEnabled bindings).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => !(value is true);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => !(value is true);
}

/// <summary>bool -> Visibility (Collapsed when false). Pass "invert" to flip.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool b = value is true;
        if (p as string == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => value is Visibility.Visible;
}

/// <summary>Enum value -> bool (true when it equals the ConverterParameter). Two-way for RadioButtons.</summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value?.ToString() == p?.ToString();

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => value is true && p is not null
            ? Enum.Parse(t, p.ToString()!)
            : Binding.DoNothing;
}

/// <summary>Enum value -> Visibility (Visible when it equals the ConverterParameter).</summary>
public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value?.ToString() == p?.ToString() ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}
