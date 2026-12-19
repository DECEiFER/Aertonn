using Playout.Library;

namespace Playout.App;

/// <summary>
/// Several computers running Aertonn Broadcast for one station (a shared MySQL / MariaDB library): one is on air, the others
/// are standby, ready and silent. Every couple of seconds this computer says it is running (the studios table) and
/// reads which one is on air. The first to start goes on air; a standby goes on air when asked (Take on air) or by
/// itself when the one on air hasn't answered for a while (Settings). A computer that finds another on air in its place
/// goes standby. Shared studios keep the live output muted once their database lease expires. A local library has
/// no shared owner to check.
/// </summary>
sealed class StudioRole : IDisposable
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    const int LeaseMs = 5000;
    // If a server connection dropped, allow the old studio's local lease and its maximum output buffer to expire.
    const int EntryDelayMs = LeaseMs + Playout.Engine.PlayoutEngine.MaxAudioBufferMs + 500;

    readonly LibraryService _library;
    readonly Func<string> _playing;
    readonly Func<bool?> _streaming;
    readonly Func<string> _warnings;
    readonly Func<(bool Auto, int Seconds)> _takeOver;
    readonly Func<bool> _production;
    StudioAudioLock? _audioLock;
    LibraryDb? _leaseDb;
    long _leaseStation, _readyAfter, _liveUntil;
    (LibraryDb Db, long Station)? _releaseSelection;
    Thread? _thread;
    volatile bool _stopped;
    /// <summary>When this computer last told the database it is running (for the log when that was held up).</summary>
    DateTime? _lastSeen;
    DateTime _lastProblemLogged;
    string? _problem;
    /// <summary>How long it had been, at this check, since the one before got through.</summary>
    TimeSpan _gap;
    readonly object _gate = new(); // one look at the database, or one Take on air, at a time
    readonly TaskCompletionSource _known = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StudioRole(LibraryService library, bool standby, Func<string> playing, Func<(bool Auto, int Seconds)> takeOver, Func<bool?>? streaming = null,
        Func<string>? warnings = null, Func<bool>? production = null)
    {
        _warnings = warnings ?? (() => "");
        _library = library;
        _standby = standby;
        _playing = playing;
        _streaming = streaming ?? (() => null);
        _takeOver = takeOver;
        _production = production ?? (() => false);
    }

    /// <summary>
    /// Starts looking (once <see cref="Changed"/> has its handler, so the first answer isn't missed). On a thread of its
    /// own, not the shared pool: nothing else the program does can hold it up long enough for a standby computer to
    /// think this one stopped answering.
    /// </summary>
    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            try
            {
                while (!_stopped)
                {
                    var started = DateTime.UtcNow;
                    Check();
                    var wait = Every - (DateTime.UtcNow - started);
                    if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                }
            }
            finally { lock (_gate) DropLease(); }
        })
        { IsBackground = true, Name = "Studios", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>For the log: how a check went (slow, failing, or back), at most every 30 s while it lasts.</summary>
    void Note(string? problem, TimeSpan took)
    {
        var now = DateTime.UtcNow;
        if (problem == null)
        {
            // The first after starting has nothing to compare with.
            var silent = _gap = _lastSeen is { } last ? now - last : TimeSpan.Zero;
            _lastSeen = now;
            if (_problem != null || silent > TimeSpan.FromSeconds(6))
                AppLog.Write(L.F("Studios: the database knows this computer is running again (it hadn't heard from it for {0:0} s)", silent.TotalSeconds));
            if (took > TimeSpan.FromSeconds(4)) AppLog.Write(L.F("Studios: telling the database this computer is running took {0:0.0} s", took.TotalSeconds));
            _problem = null;
            return;
        }
        if (problem == _problem && now - _lastProblemLogged < TimeSpan.FromSeconds(30)) return;
        _problem = problem;
        _lastProblemLogged = now;
        AppLog.Write(L.F("Studios: can't tell the database this computer is running ({0}); {1:0} s since it last could", problem, (now - (_lastSeen ?? now)).TotalSeconds));
    }

    /// <summary>Done once this computer knows whether it is on air: read from the database, or a library of its own.</summary>
    public Task Known => _known.Task;

    /// <summary>Another computer is on air.</summary>
    volatile bool _standby;
    public bool Standby => _standby;
    public bool LivePermitted => !_stopped && !_production() && Interlocked.Read(ref _leaseStation) == StationStore.Station
        && Environment.TickCount64 < Interlocked.Read(ref _liveUntil);

    /// <summary>The studios as last read (null: none yet, or not shared).</summary>
    public StudioList? Studios { get; private set; }

    /// <summary>This computer goes on air, or standby (with why, for the log); raised off the UI thread.</summary>
    public event Action<bool, string>? Changed;

    /// <summary>The studios were read (for the banner); raised off the UI thread.</summary>
    public event Action? Seen;

    internal static string Me => AppInfo.ComputerName;

    /// <summary>Take on air: this computer goes on air now, the one on air goes standby.</summary>
    public Task TakeOnAir() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_stopped || _production()) return;
            if (_library.Db is not { } db) throw new InvalidOperationException(L.T("The library can't be reached"));
            long station = StationStore.Station;
            db.TakeOnAir(station, Me);
            Set(true, "");
            Read(db, station);
        }
    });

    void Check()
    {
        if (!Monitor.TryEnter(_gate)) return; // the last look (or Take on air) isn't over yet
        try
        {
            if (_stopped) return;
            long station = StationStore.Station;
            if (_production())
            {
                if (_audioLock != null && _leaseDb is { } previous) _releaseSelection = (previous, _leaseStation);
                try
                {
                    if (_releaseSelection is { } selected)
                    {
                        selected.Db.ReleaseOnAir(selected.Station, Me);
                        _releaseSelection = null;
                    }
                }
                finally { DropLease(); }
                Set(true, "");
                _known.TrySetResult();
                return;
            }
            _releaseSelection = null;
            if (_library.Db is not { IsMySql: true } db)
            {
                // A local library has one studio. A shared library gets the remaining time on its confirmed lease.
                if (_library.Db is { IsMySql: false })
                {
                    DropLease();
                    Studios = null;
                    Set(false, "");
                    _known.TrySetResult();
                }
                else if (!LivePermitted) { DropLease(); Set(true, ""); }
                return;
            }
            if (_audioLock != null && (!ReferenceEquals(db, _leaseDb) || station != _leaseStation))
                DropLease();
            var started = DateTime.UtcNow;
            long checkedAt = Environment.TickCount64;
            try { db.StudioSeen(station, Me, _playing(), Updates.CurrentText, _streaming(), _warnings()); }
            catch (Exception ex)
            {
                Note(ex.Message, DateTime.UtcNow - started);
                throw;
            }
            Note(null, DateTime.UtcNow - started);
            var list = Read(db, station);
            var onAir = list.OnAir;
            var (auto, seconds) = _takeOver();
            bool wantsLive = onAir?.Computer == Me;
            if (onAir == null)
            {
                wantsLive = db.TakeOnAir(station, Me, TimeSpan.FromSeconds(Math.Max(5, seconds)));
            }
            else if (!wantsLive && auto && list.Silent(onAir) >= TimeSpan.FromSeconds(Math.Max(5, seconds)))
            {
                wantsLive = db.TakeOnAir(station, Me, TimeSpan.FromSeconds(Math.Max(5, seconds)));
            }
            if (!wantsLive)
            {
                DropLease();
                // Put standby here by another computer while this one was on air: say how long this one had been silent.
                // A long gap: it took over because this one went silent. Otherwise someone put it on air there.
                Set(true, onAir == null ? "" : Standby ? L.F("Standby: {0} is on air", onAir.Computer)
                    : _gap > TimeSpan.FromSeconds(6) ? L.F("Standby: {0} took over; this computer hadn't reached the database for {1:0} s", onAir.Computer, _gap.TotalSeconds)
                    : L.F("Standby: {0} was put on air", onAir.Computer));
                _known.TrySetResult();
                return;
            }
            if (_audioLock == null)
            {
                Set(true, "");
                _audioLock = db.TryLockStudioAudio(station);
                if (_audioLock == null) return;
                _leaseDb = db;
                _leaseStation = station;
                _readyAfter = Environment.TickCount64 + EntryDelayMs;
            }
            if (!_audioLock.Held()) { DropLease(); Set(true, ""); return; }
            long now = Environment.TickCount64;
            if (_stopped || _production() || station != StationStore.Station || now < _readyAfter || now >= checkedAt + LeaseMs)
            {
                Set(true, "");
                return;
            }
            Interlocked.Exchange(ref _liveUntil, checkedAt + LeaseMs);
            Set(false, L.T("This computer was put on air"));
            _known.TrySetResult();
        }
        catch (Exception)
        {
            if (!LivePermitted) { DropLease(); Set(true, ""); }
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    void DropLease()
    {
        Interlocked.Exchange(ref _liveUntil, 0);
        var lease = _audioLock;
        _audioLock = null;
        _leaseDb = null;
        try { lease?.Dispose(); }
        catch { /* The disconnected session releases its lock on the server. */ }
    }

    StudioList Read(LibraryDb db, long station)
    {
        var list = db.Studios(station);
        Studios = list;
        Seen?.Invoke();
        return list;
    }

    void Set(bool standby, string why)
    {
        if (Standby == standby) return;
        _standby = standby;
        Changed?.Invoke(standby, why);
    }

    public void Dispose()
    {
        _stopped = true;
        Interlocked.Exchange(ref _liveUntil, 0);
    }
}
