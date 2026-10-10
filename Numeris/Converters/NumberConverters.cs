using System;
using System.Globalization;
using Microsoft.UI.Xaml.Data;
using Numeris.Helpers;

namespace Numeris.Converters;

// Ohuet XAML-sovittimet; varsinainen muotoilu on DisplayFormat-luokassa.

public sealed partial class NumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        long number => DisplayFormat.Number(number),
        int number => DisplayFormat.Number(number),
        double number => DisplayFormat.Number(number),
        _ => DisplayFormat.Missing,
    };

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class PercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is double ratio ? DisplayFormat.Percent(ratio) : DisplayFormat.Percent(0);

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class OneDecimalConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is double d)
        {
            return d.ToString("0.0", CultureInfo.InvariantCulture);
        }
        if (value is float f)
        {
            return f.ToString("0.0", CultureInfo.InvariantCulture);
        }
        return value?.ToString() ?? DisplayFormat.Missing;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class IsoDateTimeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.Timestamp(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class RelativeTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var text = value?.ToString();
        return string.IsNullOrWhiteSpace(text) ? "never" : DisplayFormat.Relative(text);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class StatusTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var text = value?.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Unknown";
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.Replace('_', ' ').ToLowerInvariant());
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class MillisecondsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value switch
        {
            long ms => DisplayFormat.Milliseconds(ms),
            int ms => DisplayFormat.Milliseconds(ms),
            _ => DisplayFormat.Missing,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class UrlPathConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.PathFromUrl(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class UrlWithoutSchemeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.UrlWithoutScheme(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class ShortIdConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.ShortId(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class MetricLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.MetricLabel(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class DeviceLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.DeviceLabel(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class HumanizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var text = value?.ToString();
        return string.IsNullOrWhiteSpace(text) ? DisplayFormat.Missing : DisplayFormat.Humanize(text);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class DomainLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.DomainLabel(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed partial class BingMethodLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => DisplayFormat.BingMethodLabel(value?.ToString());

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}
