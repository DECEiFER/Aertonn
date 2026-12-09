using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Playout.Engine;

namespace Playout.App.Controls;

internal sealed class ShortDatePickerConverter(ClockFormats formats) : IValueConverter
{
    public static void Apply(ClockFormats formats, params CalendarDatePicker[] pickers)
    {
        var converter = new ShortDatePickerConverter(formats);
        var (pattern, culture) = formats.ShortDatePattern(StationTime.Today);
        foreach (var picker in pickers)
        {
            picker.TextConverter = converter;
            picker.CustomDateFormatString = pattern == "d" ? culture.DateTimeFormat.ShortDatePattern : pattern;
            picker.SelectedDateFormat = CalendarDatePickerFormat.Custom;
            if (picker.SelectedDate is { } date)
                picker.SetCurrentValue(CalendarDatePicker.TextProperty, formats.ShortDate(date));
        }
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTime date ? formats.ShortDate(date) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text || string.IsNullOrWhiteSpace(text)) return null;
        var (pattern, dateCulture) = formats.ShortDatePattern(StationTime.Today);
        if (DateTime.TryParseExact(text, pattern, dateCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
            return date.Date;
        // Preserve the preset's day/month order even for abbreviated input such as 4/5/26.
        var dateFormat = dateCulture.DateTimeFormat;
        if (formats.ShortDateFormat is ClockDateFormat.DayFirst or ClockDateFormat.MonthFirst)
        {
            dateFormat = (DateTimeFormatInfo)dateFormat.Clone();
            dateFormat.ShortDatePattern = pattern;
        }
        return DateTime.Parse(text, dateFormat, DateTimeStyles.AllowWhiteSpaces).Date;
    }
}
