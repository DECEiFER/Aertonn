using System.Text.Json;
using System.Text.Json.Serialization;
using Playout.Engine;

namespace Playout.App;

/// <summary>Portable appearance settings. Station settings and credentials are outside this format.</summary>
internal sealed class AppearanceTheme
{
    const int CurrentVersion = 1;
    internal const string Extension = "aertonn-theme";

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<TrackKind>(allowIntegerValues: false) },
    };

    public int Version { get; set; }
    public PlaylistColors? PlaylistColors { get; set; }

    internal static string Export(PlaylistColors colors) =>
        JsonSerializer.Serialize(new AppearanceTheme { Version = CurrentVersion, PlaylistColors = colors }, Json);

    internal static async Task<PlaylistColors> ImportAsync(Stream stream)
    {
        var theme = await JsonSerializer.DeserializeAsync<AppearanceTheme>(stream, Json).ConfigureAwait(false);
        if (theme is not { Version: CurrentVersion, PlaylistColors: { } colors }
            || PlaylistLook.Kinds.Any(group => group.Get(colors) is { } value && PlaylistLook.Parse(value) == null)
            || !ValidOverrides(colors.ByType) || !ValidOverrides(colors.OnAirByType))
            throw new JsonException();
        return colors;
    }

    static bool ValidOverrides(Dictionary<TrackKind, string>? colors) =>
        colors != null && colors.All(entry => Enum.IsDefined(entry.Key) && PlaylistLook.Parse(entry.Value) != null);
}
