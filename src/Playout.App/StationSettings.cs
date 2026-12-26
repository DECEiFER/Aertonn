using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// The station's settings, the same in every studio: kept in the database (station_settings) and edited in Aertonn
/// Pro. A playout's own Settings only has what belongs to that computer (sound cards, microphone, the database
/// login, keys…); these are put over its settings when it starts and whenever Pro saves them.
/// </summary>
public sealed class StationSettings
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public string StationName { get; set; } = "";
    /// <summary>Where the station is on air (IANA, e.g. "Atlantic/Azores"); "" = each computer's own (see <see cref="StationTime"/>).</summary>
    public string TimeZone { get; set; } = "";
    public string StationGenre { get; set; } = "Various";
    public string StationUrl { get; set; } = "";
    public string CurrencySign { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StationType StationType { get; set; } = StationType.Fm;
    /// <summary>The logo (PNG or JPEG bytes, base64); null = none.</summary>
    public string? Logo { get; set; }

    public double Crossfade { get; set; } = 5;
    public double OtherCrossfade { get; set; }
    public PlaylistColors PlaylistColors { get; set; } = new();
    public int PlanDaysAhead { get; set; } = 2;

    public TimeSignalSettings TimeSignal { get; set; } = new();
    public LoudnessSettings Loudness { get; set; } = new();
    public ProgramProcessingSettings ProgramProcessing { get; set; } = new();
    public SilenceSettings Silence { get; set; } = new();
    public bool FillEnabled { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FillSource FillSource { get; set; } = FillSource.Folder;
    public List<long> FillCategories { get; set; } = new();
    public double FillSongHours { get; set; } = 3;
    public int FillArtistMinutes { get; set; } = 60;
    public string FillFolder { get; set; } = "";

    /// <summary>What the RDS encoder is sent (how it is reached is each computer's).</summary>
    public string RdsPs { get; set; } = "";
    public string RdsTemplate { get; set; } = "{artist} - {title}";
    public string RdsDefaultText { get; set; } = "{station}";
    public bool RdsDefaultForJingles { get; set; } = true;
    public bool RdsRtPlus { get; set; }

    public WebNowPlayingSettings WebNowPlaying { get; set; } = new();
    public AlertSettings Alerts { get; set; } = new();

    public string StreamHost { get; set; } = "localhost";
    public int StreamPort { get; set; } = 8000;
    public string StreamMount { get; set; } = "/live";
    public string StreamPassword { get; set; } = "";
    public int StreamFormat { get; set; }
    public int StreamBitrateIndex { get; set; } = 2;
    public bool Shoutcast { get; set; }
    /// <summary>Files fetched again and again, such as the news (Aertonn Production → Station → Downloads).</summary>
    public List<DownloadSettings> Downloads { get; set; } = new();
    /// <summary>Auto cue: songs with no cue points get them from their sound.</summary>
    public bool AutoCue { get; set; }
    public CueThresholds CueThresholds { get; set; } = new();
    /// <summary>Sent on the stream while a studio's sound card has stopped (empty: silence), after so many seconds.</summary>
    public string StreamFallback { get; set; } = "";
    public double StreamFallbackSeconds { get; set; } = 10;
    /// <summary>How many listen to the stream, read from the server every minute.</summary>
    public ListenerSettings Listeners { get; set; } = new();

    /// <summary>The cartwalls every studio has (the host picks one and fires its carts).</summary>
    public List<CartwallPage> Cartwalls { get; set; } = new();

    /// <summary>Folders the library scans besides the categories' own (their songs have no category until given one).</summary>
    public List<string> LibraryFolders { get; set; } = new();

    /// <summary>Where voice tracks are recorded to: a folder every studio can reach. Empty: asked the first time.</summary>
    public string VoiceTrackFolder { get; set; } = "";

    /// <summary>The takes (the time, the temperature): their folder and where the station is.</summary>
    public TakesSettings Takes { get; set; } = new();

    /// <summary>A gap before a break that ends at its time up to this long is filled from the Fillers category.</summary>
    public double FillerGapSeconds { get; set; } = 120;

    /// <summary>The programme service's name at the ERC (ALIAS in its file); empty: the station's name.</summary>
    public string ErcAlias { get; set; } = "";

    /// <summary>The countries songs' performers are from, with the ERC's code for each and whether it is in the EU.</summary>
    public List<ErcCountry> ErcCountries { get; set; } = Erc.DefaultCountries();

    /// <summary>The daily playlists are made to meet the ERC quotas (with the songs classified).</summary>
    public bool ErcPlan { get; set; } = true;

    /// <summary>This computer's settings as the station's (the first studio after the upgrade publishes its own).</summary>
    public static StationSettings From(AppSettings s)
    {
        string? logo = null;
        try { if (s.LogoPath is { } path && File.Exists(path)) logo = Convert.ToBase64String(File.ReadAllBytes(path)); }
        catch { /* no logo */ }
        return new StationSettings
        {
            StationName = s.StationName, TimeZone = s.TimeZone, StationGenre = s.StationGenre, StationUrl = s.StationUrl, CurrencySign = s.CurrencySign,
            StationType = s.StationType, Logo = logo,
            Crossfade = s.Crossfade, OtherCrossfade = s.OtherCrossfade, PlaylistColors = s.PlaylistColors, PlanDaysAhead = s.PlanDaysAhead,
            TimeSignal = s.TimeSignal, Loudness = s.Loudness, ProgramProcessing = s.ProgramProcessing, Silence = s.Silence,
            FillEnabled = s.FillEnabled, FillSource = s.FillSource, FillCategories = s.FillCategories.ToList(), FillSongHours = s.FillSongHours,
            FillArtistMinutes = s.FillArtistMinutes, FillFolder = s.FillFolder,
            RdsPs = s.Rds.Ps, RdsTemplate = s.Rds.Template, RdsDefaultText = s.Rds.DefaultText, RdsDefaultForJingles = s.Rds.DefaultForJingles,
            RdsRtPlus = s.Rds.RtPlus,
            WebNowPlaying = s.WebNowPlaying, Alerts = s.Alerts,
            StreamHost = s.StreamHost, StreamPort = s.StreamPort, StreamMount = s.StreamMount, StreamPassword = s.StreamPassword,
            StreamFormat = s.StreamFormat, StreamBitrateIndex = s.StreamBitrateIndex, Shoutcast = s.Shoutcast, Listeners = s.Listeners.Clone(),
            StreamFallback = s.StreamFallback, StreamFallbackSeconds = s.StreamFallbackSeconds, AutoCue = s.AutoCue,
            CueThresholds = s.CueThresholds,
            Downloads = s.Downloads.Select(d => d.Clone()).ToList(),
            Cartwalls = s.Cartwalls, LibraryFolders = s.Library.Folders.ToList(), VoiceTrackFolder = s.VoiceTrackFolder, Takes = s.Takes, FillerGapSeconds = s.FillerGapSeconds,
        };
    }

    /// <summary>Puts the station's settings over this computer's (in memory; the caller saves them as its copy).</summary>
    public void ApplyTo(AppSettings s)
    {
        s.StationName = StationName; s.TimeZone = TimeZone ?? ""; s.StationGenre = StationGenre; s.StationUrl = StationUrl; s.CurrencySign = CurrencySign;
        s.StationType = StationType;
        s.LogoPath = SaveLogo();
        s.Crossfade = Crossfade; s.OtherCrossfade = OtherCrossfade; s.PlaylistColors = PlaylistColors ?? new(); s.PlanDaysAhead = PlanDaysAhead;
        s.TimeSignal = TimeSignal ?? new(); s.Loudness = Loudness ?? new(); s.Silence = Silence ?? new();
        s.ProgramProcessing = ProgramProcessing?.Normalize() ?? new();
        s.FillEnabled = FillEnabled; s.FillSource = FillSource; s.FillCategories = FillCategories?.ToList() ?? new();
        s.FillSongHours = FillSongHours; s.FillArtistMinutes = FillArtistMinutes; s.FillFolder = FillFolder ?? "";
        s.Rds.Ps = RdsPs; s.Rds.Template = RdsTemplate; s.Rds.DefaultText = RdsDefaultText; s.Rds.DefaultForJingles = RdsDefaultForJingles;
        s.Rds.RtPlus = RdsRtPlus;
        s.WebNowPlaying = WebNowPlaying ?? new(); s.Alerts = Alerts ?? new();
        s.StreamHost = StreamHost; s.StreamPort = StreamPort; s.StreamMount = StreamMount; s.StreamPassword = StreamPassword;
        s.StreamFormat = StreamFormat; s.StreamBitrateIndex = StreamBitrateIndex; s.Shoutcast = Shoutcast;
        s.StreamFallback = StreamFallback ?? ""; s.StreamFallbackSeconds = StreamFallbackSeconds;
        s.AutoCue = AutoCue;
        s.CueThresholds = CueThresholds?.Normalize() ?? new();
        s.Downloads = Downloads?.Select(d => d.Clone()).ToList() ?? new();
        s.Listeners = Listeners?.Clone() ?? new();
        s.Cartwalls = Cartwalls is { Count: > 0 } pages ? pages : s.Cartwalls;
        s.NormalizeCartwalls();
        s.Library.Folders = LibraryFolders?.ToList() ?? new();
        s.Takes = Takes ?? new();
        s.FillerGapSeconds = FillerGapSeconds;
        s.VoiceTrackFolder = VoiceTrackFolder ?? "";
    }

    /// <summary>The logo as a file of this computer (for the screen); null if there is none.</summary>
    string? SaveLogo()
    {
        if (string.IsNullOrEmpty(Logo)) return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(Logo);
            string file = Path.Combine(AppSettings.DataFolder, "station-logo.png");
            if (!File.Exists(file) || !File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(file, bytes);
            return file;
        }
        catch { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static StationSettings? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<StationSettings>(json, Json); }
        catch (JsonException) { return null; }
    }

    public StationSettings Clone() => FromJson(ToJson())!;
}

/// <summary>The station's settings in the database: read, saved as a new version (a save over a newer one is refused).</summary>
public sealed class StationStore(LibraryDb db, long? station = null)
{
    /// <summary>The station whose settings these are: this computer's (<see cref="CurrentStation"/>).</summary>
    public static long Station => CurrentStation.Id;

    long StationId => station ?? Station;

    public LibraryDb Db => db;

    /// <summary>The saved version (0 = never saved).</summary>
    public long Version()
    {
        using var c = db.Connect();
        return c.ExecuteScalar<long?>("SELECT version FROM station_settings WHERE station_id = @Station", new { Station = StationId }) ?? 0;
    }

    /// <summary>The settings and their version; null when they were never saved.</summary>
    public (StationSettings? Settings, long Version) Load()
    {
        using var c = db.Connect();
        var row = c.QueryFirstOrDefault<(string Settings, long Version)>("SELECT settings, version FROM station_settings WHERE station_id = @Station", new { Station = StationId });
        return row.Settings == null ? (null, 0) : (StationSettings.FromJson(row.Settings), row.Version);
    }

    /// <summary>Edits one cart file, preserving concurrent edits to other slots and station settings.</summary>
    public bool SetCartFile(string wall, int index, string? before, string? path, StationSettings fallback, string by) =>
        UpdateCart(wall, index, fallback, by, cart =>
        {
            if (cart.Path != before) return false;
            cart.Path = path;
            cart.Marker = null;
            return true;
        });

    public bool SetCartMarker(string wall, int index, string path, string? before, string? marker, StationSettings fallback, string by) =>
        UpdateCart(wall, index, fallback, by, cart =>
        {
            if (cart.Path != path || cart.Marker != before) return false;
            cart.Marker = marker;
            return true;
        });

    public bool SetCartAppearance(string wall, int index, bool icon, string? before, string? value, StationSettings fallback, string by) =>
        UpdateCart(wall, index, fallback, by, cart =>
        {
            if ((icon ? cart.Icon : cart.Color) != before) return false;
            if (icon) cart.Icon = value;
            else cart.Color = value;
            return true;
        });

    bool UpdateCart(string wall, int index, StationSettings fallback, string by, Func<CartItem, bool> update)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var (settings, version) = Load();
            settings ??= fallback.Clone();
            var cart = settings.Cartwalls.FirstOrDefault(p => p.Name == wall)?.Carts.ElementAtOrDefault(index);
            if (cart == null || !update(cart)) return false;
            try { Save(settings, version, by); return true; }
            catch (ScheduleStore.ChangedException) { /* Reload before retrying against the newer version. */ }
        }
        return false;
    }

    /// <summary>
    /// Saves them as a new version. With <paramref name="expected"/>: only if nobody saved since that version was read
    /// (else <see cref="ScheduleStore.ChangedException"/>); with 0, only if they were never saved. Returns the new version.
    /// </summary>
    public long Save(StationSettings settings, long? expected, string by)
    {
        long stationId = StationId;
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        var current = c.QueryFirstOrDefault<(long Version, string UpdatedAt, string UpdatedBy)?>(
            "SELECT version, updated_at, updated_by FROM station_settings WHERE station_id = @Station" + db.ForUpdate, new { Station = stationId }, tx);
        if (expected is { } want && (current?.Version ?? 0) != want)
            throw new ScheduleStore.ChangedException(
                DateTime.TryParse(current?.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? StationTime.FromUtc(at) : StationTime.Now,
                current?.UpdatedBy ?? "");
        long version = (current?.Version ?? 0) + 1;
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        c.Execute(current == null
                ? "INSERT INTO station_settings (station_id, settings, version, updated_at, updated_by) VALUES (@Station, @json, @version, @now, @by)"
                : "UPDATE station_settings SET settings = @json, version = @version, updated_at = @now, updated_by = @by WHERE station_id = @Station",
            new { Station = stationId, json = settings.ToJson(), version, now, by }, tx);
        tx.Commit();
        _ = Task.Run(async () =>
        {
            try { await StationChangeFeed.Publish(db, stationId).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Write($"Station settings notification not sent: {ex.Message}"); }
        });
        // The stations list (the station pickers) goes by the name in its settings.
        try { db.RenameStation(stationId, settings.StationName); }
        catch (Exception) { /* a name another station has: the list keeps the one it had */ }
        try { db.SetStationTimeZone(stationId, settings.TimeZone ?? ""); }
        catch (Exception) { /* only the list's copy: the settings, saved, are what counts */ }
        return version;
    }

    /// <summary>
    /// A new station in the library, with a copy of this one's settings under its own name and nothing in its schedule
    /// yet; its number. What goes out of the station is left blank (the stream server, the RDS encoder's PS, now playing
    /// for the website, the listener counts), so it never streams, sends RDS or posts as this one before those are set for it.
    /// </summary>
    public long AddStation(string name)
    {
        var (settings, _) = Load();
        return db.AddStation(name, settings == null ? null : (_, unique) =>
        {
            settings.StationName = unique;
            settings.StreamHost = "";
            settings.StreamMount = "/live";
            settings.StreamPassword = "";
            settings.RdsPs = "";
            settings.WebNowPlaying = new();
            settings.Listeners = new();
            return settings.ToJson();
        });
    }
}
