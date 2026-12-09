using System.Globalization;
using System.Text.Json.Serialization;

namespace Playout.App;

public enum ClockTimeFormat { System, TwelveHour, TwentyFourHour, Custom }
// The numeric values are stored in workstation settings.
public enum ClockDateFormat { System, DayFirst, MonthFirst, Iso, Long, Custom, SystemShort, LongMonthFirst }

public sealed class ClockFormats
{
    public const string DefaultTimePattern = "h:mm:ss tt";
    public const string DefaultLongDatePattern = "dddd, d MMMM yyyy";
    public const string DefaultShortDatePattern = "d MMM yyyy";

    public ClockTimeFormat TimeFormat { get; set; }
    public string CustomTime { get; set; } = DefaultTimePattern;
    public ClockDateFormat LongDateFormat { get; set; }
    public ClockDateFormat ShortDateFormat { get; set; }
    public string CustomLongDate { get; set; } = DefaultLongDatePattern;
    public string CustomShortDate { get; set; } = DefaultShortDatePattern;
    public bool UseShortDateOnClock { get; set; }

    // The test builds with a single date setting stored these names.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClockDateFormat? DateFormat { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomDate { get; set; }

    internal void MigrateDateFormats()
    {
        switch (DateFormat)
        {
            case ClockDateFormat.SystemShort:
                UseShortDateOnClock = true;
                break;
            case ClockDateFormat.DayFirst or ClockDateFormat.MonthFirst or ClockDateFormat.Iso:
                ShortDateFormat = DateFormat.Value;
                UseShortDateOnClock = true;
                break;
            case ClockDateFormat.Long or ClockDateFormat.Custom:
                LongDateFormat = DateFormat.Value;
                break;
        }
        if (CustomDate != null) CustomLongDate = CustomDate;
        DateFormat = null;
        CustomDate = null;
    }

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

    public string DateForClock(DateTime value) => UseShortDateOnClock ? ShortDate(value) : LongDate(value);

    public string LongDate(DateTime value)
    {
        var (pattern, culture) = DatePattern(value, LongDateFormat, CustomLongDate, "D");
        return value.ToString(pattern, culture);
    }

    public string ShortDate(DateTime value)
    {
        var (pattern, culture) = ShortDatePattern(value);
        return value.ToString(pattern, culture);
    }

    internal (string Pattern, CultureInfo Culture) ShortDatePattern(DateTime example) =>
        DatePattern(example, ShortDateFormat, CustomShortDate, "d");

    static (string Pattern, CultureInfo Culture) DatePattern(DateTime example, ClockDateFormat format, string custom, string system) => format switch
    {
        ClockDateFormat.DayFirst => ("dd'/'MM'/'yyyy", Localization.SystemCulture),
        ClockDateFormat.MonthFirst => ("MM'/'dd'/'yyyy", Localization.SystemCulture),
        ClockDateFormat.Iso => ("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ClockDateFormat.Long => (DefaultLongDatePattern, Localization.SystemCulture),
        ClockDateFormat.LongMonthFirst => ("dddd, MMMM d, yyyy", Localization.SystemCulture),
        ClockDateFormat.Custom when TryCustom(example, custom, out _) => (custom, Localization.SystemCulture),
        _ => (system, Localization.SystemCulture),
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
