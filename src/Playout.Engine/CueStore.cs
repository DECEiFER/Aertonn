using System.Text.Json;

namespace Playout.Engine;

/// <summary>
/// Cue points per file, kept in a JSON file (path → markers). The audio files themselves are never written to.
/// With a music library the app also keeps them there (see <see cref="Edited"/> and <see cref="Apply"/>), so
/// studios sharing a library share cue points; the file is this computer's copy for when the library can't be reached.
/// Thread-safe; saving happens off the calling thread.
/// </summary>
public sealed class CueStore
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly string _file;
    readonly Dictionary<string, CuePoints> _cues;
    readonly object _lock = new();

    /// <summary>Raised after <see cref="Set"/> (on the caller's thread): cue points were edited here.</summary>
    public event Action<string, CuePoints>? Edited;

    public CueStore(string file)
    {
        _file = file;
        // Paths are case-insensitive on Windows and (by default) macOS.
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _cues = new Dictionary<string, CuePoints>(comparer);
        // A damaged cue file must never stop the station from starting: then the backup, or no cue points.
        if (SafeFile.Read(file, json => JsonSerializer.Deserialize<Dictionary<string, CuePoints>>(json)) is { } saved)
            foreach (var (path, cues) in saved) _cues[path] = cues;
    }

    /// <summary>The station works with auto cue's cue points: off, <see cref="Get"/> leaves them out.</summary>
    public bool UseAuto { get; set; }

    /// <summary>A file's cue points (auto cue's only while <see cref="UseAuto"/>; never its mark that there is nothing to cut).</summary>
    public CuePoints? Get(string path) => GetAny(path) is { } cues && (!cues.Auto || UseAuto && cues.HasValues) ? cues : null;

    /// <summary>Stores auto cue's cue points only if the file has none (set by hand meanwhile: those stay). Whether it did.</summary>
    public bool SetIfNone(string path, CuePoints cues)
    {
        lock (_lock)
        {
            if (_cues.ContainsKey(path)) return false;
            _cues[path] = cues;
        }
        Task.Run(Save);
        Edited?.Invoke(path, cues);
        return true;
    }

    /// <summary>
    /// Takes out auto cue's cue points for a file (they were made for another file under its name), if they are still
    /// there, so they are made again. Not sent to the library: the new ones go over them there (each studio and Sintoniza
    /// Pro see by the length that the old ones aren't the file's).
    /// </summary>
    public void DropAuto(string path, CuePoints cues)
    {
        lock (_lock)
        {
            if (_cues.GetValueOrDefault(path) != cues) return;
            _cues.Remove(path);
        }
        Task.Run(Save);
    }

    /// <summary>A file's cue points, set by hand or by auto cue (or the mark that auto cue found nothing to cut).</summary>
    public CuePoints? GetAny(string path)
    {
        lock (_lock) return _cues.GetValueOrDefault(path);
    }

    /// <summary>Stores the markers for a file (empty markers remove it) and saves in the background.</summary>
    public void Set(string path, CuePoints cues)
    {
        lock (_lock)
        {
            if (cues.IsEmpty) _cues.Remove(path);
            else _cues[path] = cues;
        }
        Task.Run(Save);
        Edited?.Invoke(path, cues);
    }

    /// <summary>Every file's cue points.</summary>
    public List<(string Path, CuePoints Cues)> All()
    {
        lock (_lock) return _cues.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    /// Takes cue points that were set elsewhere (another studio, via the library); empty ones remove them.
    /// Files in <paramref name="keep"/> (edited here, not saved to the library yet) keep theirs. Returns the files
    /// whose cue points changed.
    /// </summary>
    public List<string> Apply(IEnumerable<(string Path, CuePoints Cues)> changes, ICollection<string> keep)
    {
        var changed = new List<string>();
        lock (_lock)
        {
            foreach (var (path, cues) in changes)
            {
                if (keep.Contains(path)) continue;
                var current = _cues.GetValueOrDefault(path) ?? CuePoints.None;
                if (current == cues) continue;
                if (cues.IsEmpty) _cues.Remove(path);
                else _cues[path] = cues;
                changed.Add(path);
            }
        }
        if (changed.Count > 0) Task.Run(Save);
        return changed;
    }

    readonly object _saveLock = new();

    /// <summary>Writes what is stored now, so saves that run out of order still end with the latest.</summary>
    void Save()
    {
        lock (_saveLock)
        {
            try
            {
                string json;
                lock (_lock) json = JsonSerializer.Serialize(_cues, Json);
                SafeFile.WriteAllText(_file, json);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}

/// <summary>Station settings for automatic cue detection.</summary>
public sealed record CueThresholds
{
    public const double DefaultCueOutDbfs = -40;
    public const double DefaultMixPercent = 18;
    public const double DefaultExplicitCueInDbfs = -25;
    public const double DefaultExplicitMixDbfs = -15;
    public const double DefaultExplicitCueOutDbfs = -28;
    public double CueOutDbfs { get; init; } = DefaultCueOutDbfs;
    public double MixPercent { get; init; } = DefaultMixPercent;
    public bool UseExplicitDbfs { get; init; }
    public double ExplicitCueInDbfs { get; init; } = DefaultExplicitCueInDbfs;
    public double ExplicitMixDbfs { get; init; } = DefaultExplicitMixDbfs;
    public double ExplicitCueOutDbfs { get; init; } = DefaultExplicitCueOutDbfs;
    public bool DetectIntro { get; init; } = true;
    public bool JinglesKeepFadeTail { get; init; }

    public (double In, double Out) SilenceThresholds() => UseExplicitDbfs
        ? (NormalizeDbfs(ExplicitCueInDbfs, DefaultExplicitCueInDbfs), NormalizeDbfs(ExplicitCueOutDbfs, DefaultExplicitCueOutDbfs))
        : (DefaultCueOutDbfs, NormalizeDbfs(CueOutDbfs, DefaultCueOutDbfs));

    public CueThresholds Normalize() => this with
    {
        CueOutDbfs = NormalizeDbfs(CueOutDbfs, DefaultCueOutDbfs),
        MixPercent = double.IsFinite(MixPercent) ? Math.Clamp(MixPercent, 1, 100) : DefaultMixPercent,
        ExplicitCueInDbfs = NormalizeDbfs(ExplicitCueInDbfs, DefaultExplicitCueInDbfs),
        ExplicitMixDbfs = NormalizeDbfs(ExplicitMixDbfs, DefaultExplicitMixDbfs),
        ExplicitCueOutDbfs = NormalizeDbfs(ExplicitCueOutDbfs, DefaultExplicitCueOutDbfs),
    };

    static double NormalizeDbfs(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, -100, 0) : fallback;
}

public static class CueDetector
{
    /// <summary>Quieter than this (about -40 dBFS) counts as silence.</summary>
    const float SilencePeak = 0.01f;
    const float FadeTailPeak = 0.001f; // −60 dBFS

    /// <summary>The Mix point is never put further back than this from Cue Out.</summary>
    const double MaxOverlap = 15;

    /// <summary>
    /// Detects Cue In, Mix and Cue Out using either relative Mix detection or explicit peak levels.
    /// Intro and Outro are kept as they are.
    /// </summary>
    public static CuePoints Detect(Waveform w, CuePoints current, CueThresholds? thresholds = null, TrackKind? kind = null)
    {
        var settings = (thresholds ?? new CueThresholds()).Normalize();
        if (settings.UseExplicitDbfs) return DetectExplicit(w, current, settings, kind);
        var (first, lastAudible) = SoundRange(w);
        if (first < 0 || lastAudible <= first) return current;
        float outThreshold = PeakAtDbfs(settings.CueOutDbfs);
        int last = outThreshold == SilencePeak ? lastAudible : Array.FindLastIndex(w.Peak, p => p >= outThreshold);
        // A quiet file may never reach the chosen threshold. Keep its tail in that case.
        if (last <= first) last = w.Peak.Length - 1;

        double pps = w.PointsPerSecond;
        double cueIn = first / pps;
        double cueOut = (last + 1) / pps;

        var sorted = w.Rms[first..(last + 1)].Order().ToArray();
        float threshold = sorted[sorted.Length / 2] * (float)(settings.MixPercent / 100);
        int loud = last;
        while (loud > first && w.Rms[loud] < threshold) loud--;
        double mix = Math.Max((loud + 1) / pps, cueOut - MaxOverlap);

        return current with
        {
            CueIn = Math.Round(cueIn, 2),
            CueOut = Math.Round(KeepsFadeTail(settings, kind) ? FadeTailEnd(w, cueOut) : cueOut, 2),
            Mix = Math.Round(Math.Clamp(mix, cueIn, cueOut), 2),
        };
    }

    static float PeakAtDbfs(double dbfs) => (float)Math.Pow(10, dbfs / 20);

    static CuePoints DetectExplicit(Waveform wave, CuePoints current, CueThresholds settings, TrackKind? kind)
    {
        if (wave.Peak.Length == 0) return current;

        float inPeak = PeakAtDbfs(settings.ExplicitCueInDbfs);
        float mixPeak = PeakAtDbfs(settings.ExplicitMixDbfs);
        float outPeak = PeakAtDbfs(settings.ExplicitCueOutDbfs);
        int first = Array.FindIndex(wave.Peak, p => p >= inPeak);
        int start = Math.Max(first, 0);
        int last = Array.FindLastIndex(wave.Peak, p => p >= outPeak);
        // If the ending threshold cannot be reached in the playable part, let the file play out.
        if (last < start) last = wave.Peak.Length - 1;
        int lastLoud = Array.FindLastIndex(wave.Peak, last, last - start + 1, p => p >= mixPeak);
        double pps = wave.PointsPerSecond;
        double cueOut = (last + 1) / pps;

        return current with
        {
            CueIn = first >= 0 ? Math.Round(first / pps, 2) : null,
            Mix = lastLoud >= start && lastLoud < last ? Math.Round((lastLoud + 1) / pps, 2) : null,
            CueOut = Math.Round(KeepsFadeTail(settings, kind) ? FadeTailEnd(wave, cueOut) : cueOut, 2),
        };
    }

    static bool KeepsFadeTail(CueThresholds? settings, TrackKind? kind) =>
        settings?.JinglesKeepFadeTail == true && kind is TrackKind.Jingle or TrackKind.StationId;

    static double FadeTailEnd(Waveform wave, double cueOut)
    {
        int lastQuietPeak = Array.FindLastIndex(wave.Peak, p => p >= FadeTailPeak);
        return Math.Max(cueOut, (lastQuietPeak + 1) / wave.PointsPerSecond);
    }

    static bool HasShortFade(Waveform wave, double mix, double cueOut, double tailEnd)
    {
        if (mix >= cueOut) return false;
        int first = (int)Math.Round(mix * wave.PointsPerSecond);
        int last = Math.Min(wave.Rms.Length, (int)Math.Round(cueOut * wave.PointsPerSecond));
        if (mix < cueOut - 0.5) return RmsFalls(wave.Rms, first, last);

        // A higher Cue Out threshold can cut through a reverb decay while it is still falling.
        // Count the retained tail only when it falls on both sides of that threshold. A cut
        // followed by a flat quiet section, or quiet room noise, is not a fade.
        if (mix >= tailEnd - 0.5) return false;
        int tail = Math.Min(wave.Rms.Length, (int)Math.Round(tailEnd * wave.PointsPerSecond));
        return RmsFalls(wave.Rms, first, last) && RmsFalls(wave.Rms, last, tail);
    }

    static bool RmsFalls(float[] rms, int first, int last)
    {
        int half = (last - first) / 2;
        if (half <= 0) return false;

        double early = 0, late = 0;
        for (int i = 0; i < half; i++)
        {
            early += rms[first + i];
            late += rms[last - half + i];
        }
        return early > 0 && late <= early * 0.75;
    }

    /// <summary>Classifies the audible ending itself, independently of any cue markers or playback fades.</summary>
    internal static bool? EndingFades(Waveform tail)
    {
        if (tail.Peak.Length == 0) return null;
        float loudest = tail.Peak.Max();
        if (loudest < FadeTailPeak) return null;
        int end = Array.FindLastIndex(tail.Peak, p => p > loudest * 0.01f) + 1;
        int lastPoints = Math.Min(end, Math.Max(1, (int)Math.Round(0.1 * tail.PointsPerSecond)));
        double lastLevel = 0;
        for (int i = end - lastPoints; i < end; i++) lastLevel += tail.Rms[i];
        if (lastLevel > lastPoints * loudest * 0.1f) return false;
        foreach (double seconds in new[] { 0.6, 1.2, 2.4, 4.8, 9.6 })
        {
            int third = (int)Math.Round(seconds * tail.PointsPerSecond / 3);
            int start = end - 3 * third;
            if (third < 2 || start < 0) continue;
            // A genuine fade falls through successive parts of its tail. A hard cut with silence or flat
            // room noise after it, and an isolated last dip, cannot supply that sustained decline.
            if (RmsFalls(tail.Rms, start, start + third) &&
                RmsFalls(tail.Rms, start + third, start + 2 * third) &&
                RmsFalls(tail.Rms, start + 2 * third, end)) return true;
        }
        return false;
    }

    static (int First, int Last) SoundRange(Waveform wave) =>
        (Array.FindIndex(wave.Peak, p => p >= SilencePeak), Array.FindLastIndex(wave.Peak, p => p >= SilencePeak));

    /// <summary>Trim edge silence on a cart using the station's Cue In and Cue Out levels.</summary>
    public static (double Start, double End) CartBounds(Waveform wave, CueThresholds? thresholds = null)
    {
        var (inDbfs, outDbfs) = (thresholds ?? new()).SilenceThresholds();
        float inPeak = PeakAtDbfs(inDbfs);
        float outPeak = PeakAtDbfs(outDbfs);
        int first = Math.Max(0, Array.FindIndex(wave.Peak, p => p >= inPeak));
        int last = Array.FindLastIndex(wave.Peak, p => p >= outPeak);
        if (last < first) last = wave.Peak.Length - 1;
        // Keep a short lead-in before the first peak so a quiet initial consonant survives the trim.
        const double cartLeadIn = 0.06;
        double start = Math.Max(0, first / wave.PointsPerSecond - cartLeadIn);
        double end = (last + 1) / wave.PointsPerSecond;
        return (start > 0.05 ? start : 0, end < wave.Duration - 0.1 ? end : wave.Duration);
    }

    /// <summary>
    /// Auto cue's cue points for a file (<see cref="CuePoints.Auto"/>): Cue In past leading silence, Cue Out before
    /// trailing silence, and Mix before a fade finishes. Relative mode retains its duration rules for generated cues.
    /// </summary>
    /// <param name="size">The file's size (bytes), kept with them.</param>
    public static CuePoints Auto(Waveform w, long? size = null, CueThresholds? thresholds = null, TrackKind? kind = null)
    {
        var found = Detect(w, CuePoints.None, thresholds);
        bool explicitDbfs = thresholds?.UseExplicitDbfs == true;
        double length = w.Duration;
        double? cueIn = found.CueIn is { } i && i > 0.05 && (explicitDbfs || i < 10) ? i : null;
        double start = cueIn ?? 0;
        double? cueOut = found.CueOut is { } o && o < length - 0.1 && o > start &&
            (explicitDbfs || o - start > 20) ? o : null;
        double end = cueOut ?? length;
        bool keepFadeTail = KeepsFadeTail(thresholds, kind);
        double? tailEnd = keepFadeTail && found.CueOut is { } standardOut
            ? Math.Round(FadeTailEnd(w, standardOut), 2) : null;
        // The usual detector picks Mix. For a short jingle, require evidence of a real decay around that candidate.
        bool allowShortMix = keepFadeTail
            ? found.Mix is { } fade && fade - start <= 20 && found.CueOut is { } standardEnd &&
                tailEnd is { } tail && HasShortFade(w, fade, standardEnd, tail)
            : explicitDbfs;
        double? mix = found.Mix is { } m && m > start && m < end - (explicitDbfs ? 0.01 : 0.5) &&
            (m - start > 20 || allowShortMix)
            ? m : null;
        // Keep the normal detector's Mix position and let the outgoing tail play to its quieter cutoff.
        if (tailEnd is { } extendedEnd)
            cueOut = extendedEnd > start && extendedEnd < length - 0.1 ? extendedEnd : null;
        return new CuePoints(CueIn: cueIn, Mix: mix, CueOut: cueOut, Auto: true, FileSize: size);
    }
}
