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
    static readonly TimeSpan ClaimInterval = TimeSpan.FromMilliseconds(100);
    const int LeaseMs = 5000;
    // If a server connection dropped, allow the old studio's local lease and its maximum output buffer to expire.
    const int UnconfirmedDrainMs = LeaseMs + Playout.Engine.PlayoutEngine.MaxAudioBufferMs + 500;

    readonly LibraryService _library;
    readonly Func<string> _playing;
    readonly Func<bool?> _streaming;
    readonly Func<string> _warnings;
    readonly Func<(bool Auto, int Seconds)> _takeOver;
    readonly Func<bool> _production;
    readonly Func<Task> _drainAudio;
    readonly SemaphoreSlim _wake = new(0, 1);
    readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    StudioAudioLock? _audioLock;
    LibraryDb? _leaseDb;
    long _leaseStation, _readyAfter, _liveUntil;
    bool _armed, _claiming;
    (long Station, long At)? _lastHeartbeat;
    (LibraryDb Db, long Station)? _releaseSelection;
    (LibraryDb Db, long Station)? _productionClaim;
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
        Func<string>? warnings = null, Func<bool>? production = null, Func<Task>? drainAudio = null)
    {
        _warnings = warnings ?? (() => "");
        _library = library;
        _standby = standby;
        _playing = playing;
        _streaming = streaming ?? (() => null);
        _takeOver = takeOver;
        _production = production ?? (() => false);
        _drainAudio = drainAudio ?? (() => Task.FromException(new InvalidOperationException()));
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
                    long started = Environment.TickCount64;
                    Check();
                    var wait = (_claiming ? ClaimInterval : Every) - TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
                    if (_audioLock != null && Environment.TickCount64 < _readyAfter)
                        wait = TimeSpan.FromMilliseconds(Math.Clamp(_readyAfter - Environment.TickCount64, 0, (long)Every.TotalMilliseconds));
                    if (!_stopped && wait > TimeSpan.Zero) _wake.Wait(wait);
                }
            }
            finally
            {
                lock (_gate) DropLease(clean: true);
                _finished.TrySetResult();
            }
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

    public Task<StudioList> ReadStudioSelection(long station) => Task.Run(() =>
    {
        if (_library.Db is not { IsMySql: true } db)
            throw new InvalidOperationException(L.T("The library can't be reached"));
        return db.Studios(station);
    });

    /// <summary>Take on air: this computer goes on air now, the one on air goes standby.</summary>
    public Task<bool> TakeOnAir(string? expectedOwner = null, long? expectedStation = null) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_stopped || _production() && expectedOwner == null) return false;
            if (_library.Db is not { } db) throw new InvalidOperationException(L.T("The library can't be reached"));
            long station = StationStore.Station;
            if (expectedStation is { } expected && expected != station) return false;
            if (!db.TakeOnAir(station, Me, expectedOwner: expectedOwner)) return false;
            if (expectedOwner != null) _productionClaim = (db, station);
            Set(true, "");
            Read(db, station);
            Recheck();
            return true;
        }
    });

    public Task FinishProductionClaim(bool switched) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!switched && _productionClaim is { } claim) _releaseSelection = claim;
            _productionClaim = null;
            Recheck();
        }
    });

    void Check()
    {
        if (!Monitor.TryEnter(_gate)) return; // the last look (or Take on air) isn't over yet
        try
        {
            if (_stopped) return;
            _claiming = false;
            long station = StationStore.Station;
            if (_production())
            {
                if (_audioLock != null && _leaseDb is { } previous) _releaseSelection ??= (previous, _leaseStation);
                DropLease(clean: true);
                if (_releaseSelection is { } selected)
                {
                    selected.Db.ReleaseOnAir(selected.Station, Me);
                    _releaseSelection = null;
                }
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
                    DropLease(clean: true);
                    Studios = null;
                    Set(false, "");
                    _known.TrySetResult();
                }
                else if (!LivePermitted) { DropLease(); Set(true, ""); }
                return;
            }
            if (_audioLock != null && (!ReferenceEquals(db, _leaseDb) || station != _leaseStation))
                DropLease(clean: true);
            var started = DateTime.UtcNow;
            long checkedAt = Environment.TickCount64;
            if (_lastHeartbeat is not { } last || last.Station != station || checkedAt - last.At >= Every.TotalMilliseconds)
            {
                try { db.StudioSeen(station, Me, _playing(), Updates.CurrentText, _streaming(), _warnings()); }
                catch (Exception ex)
                {
                    Note(ex.Message, DateTime.UtcNow - started);
                    throw;
                }
                _lastHeartbeat = (station, checkedAt);
                Note(null, DateTime.UtcNow - started);
            }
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
                DropLease(clean: true);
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
                _claiming = true;
                _audioLock = db.TryLockStudioAudio(station);
                if (_audioLock == null) return;
                _leaseDb = db;
                _leaseStation = station;
                _readyAfter = _audioLock.NeedsDrain() ? Environment.TickCount64 + UnconfirmedDrainMs : 0;
            }
            if (!_audioLock.Held()) { DropLease(); Set(true, ""); return; }
            long now = Environment.TickCount64;
            if (_stopped || _production() || station != StationStore.Station || now < _readyAfter || now >= checkedAt + LeaseMs)
            {
                _claiming = !_stopped && !_production();
                Set(true, "");
                return;
            }
            if (!_armed)
            {
                if (!_audioLock.SetNeedsDrain(true)) { DropLease(); Set(true, ""); return; }
                _armed = true;
            }
            if (Environment.TickCount64 >= checkedAt + LeaseMs) { Set(true, ""); return; }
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

    void DropLease(bool clean = false)
    {
        Interlocked.Exchange(ref _liveUntil, 0);
        var lease = _audioLock;
        bool armed = _armed;
        _audioLock = null;
        _leaseDb = null;
        _armed = false;
        if (lease == null) return;
        try
        {
            if (clean && armed && lease.Held())
            {
                _drainAudio().WaitAsync(TimeSpan.FromSeconds(7)).GetAwaiter().GetResult();
                lease.SetNeedsDrain(false);
            }
        }
        catch { /* The next owner keeps the failover wait if the drain or its confirmation fails. */ }
        finally
        {
            try { lease.Dispose(); }
            catch { /* The disconnected session releases its lock on the server. */ }
        }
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

    public void Recheck()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    public Task StopAsync()
    {
        _stopped = true;
        Interlocked.Exchange(ref _liveUntil, 0);
        Recheck();
        return _thread == null ? Task.CompletedTask : _finished.Task;
    }

    public void Dispose() => _ = StopAsync();
}
