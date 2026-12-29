using ManagedBass;
using ManagedBass.Mix;

namespace Playout.Engine;

/// <summary>
/// Pre-listens one file on the Preview output, e.g. while setting cue points. Never goes to the stream.
/// Call from one thread (the UI); dispose when done.
/// </summary>
public sealed class PreviewPlayer : IDisposable
{
    readonly AudioGraph _graph;
    readonly SyncProcedure _cueStop;
    int _handle;
    int _cueStopSync;
    double? _rangeEnd;
    bool _reachedCueOut;

    internal PreviewPlayer(AudioGraph graph, int handle)
    {
        _graph = graph;
        _handle = handle;
        Length = Bass.ChannelBytes2Seconds(handle, Bass.ChannelGetLength(handle, PositionFlags.Bytes));
        _cueStop = (sync, channel, _, _) =>
        {
            if (sync != Volatile.Read(ref _cueStopSync)) return;
            BassMix.ChannelAddFlag(channel, BassFlags.MixerChanPause);
            if (sync == Volatile.Read(ref _cueStopSync)) Volatile.Write(ref _reachedCueOut, true);
        };
    }

    public double Length { get; }

    public bool IsPlaying =>
        _handle != 0 && !Volatile.Read(ref _reachedCueOut) && !BassMix.ChannelHasFlag(_handle, BassFlags.MixerChanPause)
        && Bass.ChannelIsActive(_handle) == PlaybackState.Playing;

    public bool IsAtEnd => _handle != 0 && (Volatile.Read(ref _reachedCueOut) || Bass.ChannelIsActive(_handle) == PlaybackState.Stopped);

    /// <summary>What is audible now, corrected for output latency.</summary>
    public double Position
    {
        get
        {
            if (_handle == 0) return 0;
            if (Volatile.Read(ref _reachedCueOut) && _rangeEnd is { } end) return end;
            long p = BassMix.ChannelGetPosition(_handle, PositionFlags.Bytes, _graph.PreviewDelay);
            return p < 0 ? 0 : Bass.ChannelBytes2Seconds(_handle, p);
        }
    }

    public void Play()
    {
        if (_handle == 0) return;
        ClearPlaybackRange();
        // Pressing Play at the end starts again from the top.
        if (Bass.ChannelIsActive(_handle) == PlaybackState.Stopped) Seek(0);
        BassMix.ChannelRemoveFlag(_handle, BassFlags.MixerChanPause);
    }

    public void Pause()
    {
        if (_handle != 0) BassMix.ChannelAddFlag(_handle, BassFlags.MixerChanPause);
    }

    /// <summary>Seeks and starts playback at this point, even when restarting a preview that ran to the end.</summary>
    public bool PlayFrom(double seconds)
    {
        if (_handle == 0 || !double.IsFinite(seconds) || seconds < 0 || seconds >= Length) return false;
        ClearPlaybackRange();
        if (!SetPosition(seconds)) return false;
        BassMix.ChannelRemoveFlag(_handle, BassFlags.MixerChanPause);
        return true;
    }

    /// <summary>Plays within the cue points, ending with the same fade as a playout deck that plays out.</summary>
    public bool PlayRange(double position, double cueIn, double cueOut)
    {
        if (_handle == 0 || !double.IsFinite(position) || !double.IsFinite(cueIn) || !double.IsFinite(cueOut) ||
            cueIn < 0 || position < cueIn || position >= cueOut || cueOut > Length) return false;

        Pause();
        ClearPlaybackRange();
        if (!SetPosition(position) || !PlayoutEngine.ConfigureTerminalFade(_handle, _graph.PreviewBus, cueIn, cueOut)) return false;
        _rangeEnd = cueOut;
        if (cueOut < Length)
        {
            int sync = BassMix.ChannelSetSync(_handle, SyncFlags.Position | SyncFlags.Mixtime,
                Bass.ChannelSeconds2Bytes(_handle, cueOut), _cueStop);
            if (sync == 0)
            {
                ClearPlaybackRange();
                return false;
            }
            Volatile.Write(ref _cueStopSync, sync);
        }
        BassMix.ChannelRemoveFlag(_handle, BassFlags.MixerChanPause);
        return true;
    }

    public void Seek(double seconds)
    {
        if (_handle == 0) return;
        ClearPlaybackRange();
        seconds = Math.Clamp(seconds, 0, Math.Max(0, Length - 0.01));
        // Moving a decoder off EOF makes it active again. Keep it paused until Play is pressed.
        if (Bass.ChannelIsActive(_handle) == PlaybackState.Stopped) Pause();
        SetPosition(seconds);
    }

    bool SetPosition(double seconds) =>
        BassMix.ChannelSetPosition(_handle, Bass.ChannelSeconds2Bytes(_handle, seconds), PositionFlags.Bytes | PositionFlags.MixerReset);

    void ClearPlaybackRange()
    {
        if (_rangeEnd == null) return;
        int sync = Interlocked.Exchange(ref _cueStopSync, 0);
        if (sync != 0) BassMix.ChannelRemoveSync(_handle, sync);
        BassMix.ChannelSetEnvelope(_handle, MixEnvelope.Volume, [], 0);
        Volatile.Write(ref _reachedCueOut, false);
        _rangeEnd = null;
    }

    readonly List<int> _syncs = new();
    // Kept alive while BASS may call them.
    readonly List<SyncProcedure> _procedures = new();

    /// <summary>
    /// A join as on air (the segue editor): when this reaches <paramref name="at"/> seconds, <paramref name="next"/>
    /// starts (sample-accurate), and this fades out over <paramref name="fadeOut"/> (null: plays on unfaded); at
    /// <paramref name="stopAt"/> (its Cue Out) it stops. Replaces an earlier join; Play this one to hear it.
    /// </summary>
    public void Join(double at, PreviewPlayer next, double? fadeOut, double stopAt)
    {
        if (_handle == 0) return;
        ClearJoin();
        int h = _handle;
        SyncProcedure start = (_, _, _, _) =>
        {
            if (next._handle != 0) BassMix.ChannelRemoveFlag(next._handle, BassFlags.MixerChanPause);
            if (fadeOut is > 0) Bass.ChannelSlideAttribute(h, ChannelAttribute.Volume, 0, (int)(fadeOut.Value * 1000));
        };
        SyncProcedure stop = (_, _, _, _) => Bass.ChannelSlideAttribute(h, ChannelAttribute.Volume, 0, 40);
        _procedures.Add(start);
        _procedures.Add(stop);
        _syncs.Add(BassMix.ChannelSetSync(h, SyncFlags.Position | SyncFlags.Mixtime | SyncFlags.Onetime, Bass.ChannelSeconds2Bytes(h, at), start));
        if (stopAt < Length - 0.01)
            _syncs.Add(BassMix.ChannelSetSync(h, SyncFlags.Position | SyncFlags.Mixtime | SyncFlags.Onetime, Bass.ChannelSeconds2Bytes(h, stopAt), stop));
    }

    /// <summary>Takes away a join, at full volume again.</summary>
    public void ClearJoin()
    {
        if (_handle == 0) return;
        foreach (int sync in _syncs) BassMix.ChannelRemoveSync(_handle, sync);
        _syncs.Clear();
        _procedures.Clear();
        Bass.ChannelSetAttribute(_handle, ChannelAttribute.Volume, 1);
    }

    public void Dispose()
    {
        int h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) Bass.StreamFree(h);
    }
}
