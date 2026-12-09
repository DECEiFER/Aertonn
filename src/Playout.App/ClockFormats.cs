using System.Globalization;

namespace Playout.App;

public enum ClockTimeFormat { System, TwelveHour, TwentyFourHour, Custom }
// The numeric values are stored in workstation settings.
public enum ClockDateFormat { System, DayFirst, MonthFirst, Iso, Long, Custom, SystemShort }

public sealed class ClockFormats
{
    public const string DefaultTimePattern = "h:mm:ss tt";
    public const string DefaultDatePattern = "d MMM yyyy";

    public ClockTimeFormat TimeFormat { get; set; }
    public ClockDateFormat DateFormat { get; set; }
    public string CustomTime { get; set; } = DefaultTimePattern;
    public string CustomDate { get; set; } = DefaultDatePattern;

    public string Time(DateTime value, bool seconds = true)
    {
        var culture = Localization.SystemCulture;
        switch (TimeFormat)
        {
            case ClockTimeFormat.TwelveHour:
                // Some regional formats do not supply AM/PM designators.
                if (string.IsNullOrEmpty(culture.DateTimeFormat.AMDesignator) ||
                    string.IsNullOrEmpty(culture.DateTimeFormat.PMDesignator))
                    culture = CultureInfo.InvariantCulture;
                return value.ToString(seconds ? "h:mm:ss tt" : "h:mm tt", culture);
            case ClockTimeFormat.TwentyFourHour:
                return value.ToString(seconds ? "HH:mm:ss" : "HH:mm", culture);
            case ClockTimeFormat.Custom when TryCustom(value, CustomTime, out var custom):
                return custom;
            default:
                return value.ToString(seconds ? "T" : "t", culture);
        }
    }

    public string Date(DateTime value) => DateFormat switch
    {
        ClockDateFormat.SystemShort => value.ToString("d", Localization.SystemCulture),
        ClockDateFormat.DayFirst => value.ToString("dd'/'MM'/'yyyy", Localization.SystemCulture),
        ClockDateFormat.MonthFirst => value.ToString("MM'/'dd'/'yyyy", Localization.SystemCulture),
        ClockDateFormat.Iso => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ClockDateFormat.Long => value.ToString("dddd, d MMMM yyyy", Localization.SystemCulture),
        ClockDateFormat.Custom when TryCustom(value, CustomDate, out var custom) => custom,
        _ => value.ToString("D", Localization.SystemCulture),
    };

    internal static bool TryCustom(DateTime value, string? format, out string text)
    {
        text = "";
        if (string.IsNullOrWhiteSpace(format)) return false;
        try { text = value.ToString(format, Localization.SystemCulture); }
        catch (FormatException) { return false; }
        return !string.IsNullOrWhiteSpace(text);
    }
}
