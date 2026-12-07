using Avalonia.Threading;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>The station's settings (Aertonn Pro): read from the database at start and when they change.</summary>
public partial class MainWindow
{
    long _stationVersion = -1;
    /// <summary>After the date: the station's time zone, when its time isn't this computer's.</summary>
    internal static string ZoneSuffix => StationTime.IsComputers ? "" : " · " + StationTime.Name;

    /// <summary>The station's time zone changed in Pro: said until Broadcast starts again with it.</summary>
    string? _zoneNote;
    DateTime _nextStationCheck;
    bool _stationBusy;
    bool _stationSyncClosed;
    LibraryDb? _stationDb;
    long _stationId;
    StationChangeFeed? _stationChanges;

    void ListenForStationChanges()
    {
        var db = _library.Db;
        long station = CurrentStation.Id;
        if (_stationSyncClosed || (ReferenceEquals(db, _stationDb) && station == _stationId)) return;
        _stationChanges?.Dispose();
        _stationChanges = null;
        _stationDb = db;
        _stationId = station;
        _stationVersion = -1;
        _nextStationCheck = DateTime.MinValue;
        if (db == null) return;

        try
        {
            _stationChanges = new StationChangeFeed(db, station, () => Dispatcher.UIThread.Post(() =>
            {
                if (_stationSyncClosed || !ReferenceEquals(db, _stationDb) || station != _stationId) return;
                _nextStationCheck = DateTime.MinValue;
                SyncStationSettings(DateTime.UtcNow);
            }));
        }
        catch (Exception ex) { AppLog.Write($"Station settings notifications unavailable: {ex.Message}"); }
        SyncStationSettings(DateTime.UtcNow);
    }

    void StopStationSettingsSync()
    {
        _stationSyncClosed = true;
        _stationChanges?.Dispose();
    }

    /// <summary>
    /// Read on notification or at start. The periodic check renews the subscription and recovers missed changes.
    /// A database that has no settings yet gets this computer's (the first studio after the upgrade).
    /// </summary>
    void SyncStationSettings(DateTime now)
    {
        if (_stationSyncClosed || now < _nextStationCheck || _stationBusy || _stationDb is not { } db) return;
        _nextStationCheck = now.AddSeconds(30);
        _stationBusy = true;
        long known = _stationVersion;
        long stationId = _stationId;
        var changes = _stationChanges;
        var mine = _settings;
        Task.Run(() =>
        {
            try { changes?.Renew(); }
            catch (Exception ex) { AppLog.Write($"Station settings subscription not renewed: {ex.Message}"); }
            var store = new StationStore(db, stationId);
            long version = store.Version();
            if (version == known) return ((StationSettings?)null, version);
            if (version == 0)
                try { return (null, store.Save(StationSettings.From(mine), 0, $"{Environment.UserName}@{Environment.MachineName}")); }
                catch (ScheduleStore.ChangedException) { /* another studio published theirs meanwhile: read those */ }
            return store.Load();
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _stationBusy = false;
            if (_stationSyncClosed || !ReferenceEquals(db, _stationDb) || stationId != _stationId) return;
            if (!t.IsCompletedSuccessfully)
            {
                AppLog.Write($"Station settings not read: {t.Exception?.GetBaseException().Message}");
                return;
            }
            var (station, version) = t.Result;
            _stationVersion = version;
            _settings.StationSettingsStation = stationId; // the copy is this station's now
            if (station == null) { StartHeldStream(); ApplyListeners(); return; }
            bool first = known < 0;
            station.ApplyTo(_settings);
            // Another time zone for the station: not halfway through the day on air (every time would jump), from the
            // next start.
            string zone = _settings.TimeZone.Trim();
            if (zone == StationTime.Name) _zoneNote = null; // set back as it is: nothing to say
            else
            {
                string text = StationTime.Find(zone) == null
                    ? L.F("The station's time zone ({0}) isn't known on this computer: its own clock is used", zone)
                    : L.F("The station's time zone is now {0}: Aertonn Broadcast goes by it when it starts again", zone.Length > 0 ? zone : L.T("this computer's"));
                AppLog.Write(text);
                _zoneNote = text;
            }
            _settings.Save(); // this computer's copy, for when the database can't be reached
            ApplyStationSettings();
            if (!first) LastLog.Text = L.T("The station's settings changed (Aertonn Pro)");
            if (_zoneNote != null) LastLog.Text = _zoneNote;
            StartHeldStream();
        }));
    }

    /// <summary>
    /// This computer's copy of the station's settings is this station's (not the one it was on air for before the
    /// station was changed in Settings): only then does the stream start with them, never to another station's server.
    /// </summary>
    bool StationCopyIsOurs => _settings.StationSettingsStation == CurrentStation.Id || _settings.StationSettingsStation == 0 && CurrentStation.Id <= 1;

    /// <summary>The stream waits for this station's settings (just switched station, the database away at start).</summary>
    bool _streamHeld;

    void StartHeldStream()
    {
        if (!_streamHeld || !StationCopyIsOurs || IsStandby || _engine is not { } engine) return;
        _streamHeld = false;
        if (_settings.StreamingOn && _settings.UsesStreaming && !string.IsNullOrWhiteSpace(_settings.StreamHost)
            && engine.GetStatus().Stream is StreamState.Off or StreamState.Failed) ToggleStreaming();
    }

    /// <summary>Whether the stream may start now; if not (the settings copy is another station's), it waits for them.</summary>
    bool MayStream()
    {
        if (StationCopyIsOurs) return true;
        if (!_streamHeld) AppLog.Write("Stream: waiting for this station's settings (the copy here is another station's)");
        _streamHeld = true;
        return false;
    }

    /// <summary>Applies what the station's settings change (after Pro saved them, or this computer's Settings).</summary>
    void ApplyStationSettings()
    {
        PlaylistLook.Apply(_settings.PlaylistColors);
        ShowRows(_order); // how much of the next hour shows may have changed
        if (_engine != null)
        {
            _engine.CrossfadeSeconds = _settings.Crossfade;
            _engine.OtherCrossfadeSeconds = _settings.OtherCrossfade;
            _engine.ConfigureTimeSignal(_settings.TimeSignal);
            _takes.Settings = _settings.Takes ?? new();
            ApplySafety();
            ApplyRds();
            ApplyLoudness();
        }
        ApplyWebNowPlaying();
        ApplyListeners();
        ApplyAutoScan();
        ApplyStationBranding();
        ShowStationType();
        // The cartwalls: the one shown, or the first when it is gone.
        if (_settings.Cartwalls.Count > 0)
        {
            var name = _settings.Cartwalls.Any(c => c.Name == _settings.ActiveCartwall) ? _settings.ActiveCartwall! : _settings.Cartwalls[0].Name;
            ShowCartwall(name);
        }
    }
}
