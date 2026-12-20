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
    public double CueOutDbfs { get; init; } = DefaultCueOutDbfs;
    public double MixPercent { get; init; } = DefaultMixPercent;
    public bool DetectIntro { get; init; } = true;
    public bool JinglesKeepFadeTail { get; init; }

    public CueThresholds Normalize() => this with
    {
        CueOutDbfs = double.IsFinite(CueOutDbfs) ? Math.Clamp(CueOutDbfs, -100, 0) : DefaultCueOutDbfs,
        MixPercent = double.IsFinite(MixPercent) ? Math.Clamp(MixPercent, 1, 100) : DefaultMixPercent,
    };
}

public static class CueDetector
{
    /// <summary>Quieter than this (about -40 dBFS) counts as silence.</summary>
    const float SilencePeak = 0.01f;
    const float FadeTailPeak = 0.001f; // −60 dBFS

    /// <summary>The Mix point is never put further back than this from Cue Out.</summary>
    const double MaxOverlap = 15;

    /// <summary>
    /// Cue In at the first sound, Cue Out after the last, and Mix where a fade-out has dropped well below the
    /// track's typical level (on a hard ending that is right at Cue Out). Intro and Outro are kept as they are.
    /// </summary>
    public static CuePoints Detect(Waveform w, CuePoints current, CueThresholds? thresholds = null, TrackKind? kind = null)
    {
        var settings = (thresholds ?? new CueThresholds()).Normalize();
        var (first, lastAudible) = SoundRange(w);
        if (first < 0 || lastAudible <= first) return current;
        float outThreshold = (float)Math.Pow(10, settings.CueOutDbfs / 20);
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

    static bool KeepsFadeTail(CueThresholds? settings, TrackKind? kind) =>
        settings?.JinglesKeepFadeTail == true && kind is TrackKind.Jingle or TrackKind.StationId;

    static double FadeTailEnd(Waveform wave, double cueOut)
    {
        int lastQuietPeak = Array.FindLastIndex(wave.Peak, p => p >= FadeTailPeak);
        return Math.Max(cueOut, (lastQuietPeak + 1) / wave.PointsPerSecond);
    }

    static bool HasShortFade(Waveform wave, double mix, double cueOut)
    {
        if (mix >= cueOut - 0.5) return false;
        int first = (int)Math.Round(mix * wave.PointsPerSecond);
        int last = Math.Min(wave.Rms.Length, (int)Math.Round(cueOut * wave.PointsPerSecond));
        int half = (last - first) / 2;
        if (half <= 0) return false;

        // Compare equal windows inside the audible tail. A quiet but flat bed after a cut is not a fade.
        double early = 0, late = 0;
        for (int i = 0; i < half; i++)
        {
            early += wave.Rms[first + i];
            late += wave.Rms[last - half + i];
        }
        return early > 0 && late <= early * 0.75;
    }

    static (int First, int Last) SoundRange(Waveform wave) =>
        (Array.FindIndex(wave.Peak, p => p >= SilencePeak), Array.FindLastIndex(wave.Peak, p => p >= SilencePeak));

    /// <summary>Trim edge silence on a cart, including short jingles, at the standard silence threshold.</summary>
    public static (double Start, double End) CartBounds(Waveform wave)
    {
        var (first, last) = SoundRange(wave);
        if (first < 0) return (0, wave.Duration);
        // Keep a short lead-in before the first peak so a quiet initial consonant survives the trim.
        const double cartLeadIn = 0.06;
        double start = Math.Max(0, first / wave.PointsPerSecond - cartLeadIn);
        double end = (last + 1) / wave.PointsPerSecond;
        return (start > 0.05 ? start : 0, end < wave.Duration - 0.1 ? end : wave.Duration);
    }

    /// <summary>
    /// Auto cue's cue points for a song (<see cref="CuePoints.Auto"/>): only what is worth cutting. Cue In past
    /// silence at the start (up to 10 s of it), Cue Out before silence at the end, and Mix on a fade-out (on a hard
    /// ending none: the station's crossfade, from the new Cue Out). None of them: nothing to cut (and it is not looked
    /// at again).
    /// </summary>
    /// <param name="size">The file's size (bytes), kept with them.</param>
    public static CuePoints Auto(Waveform w, long? size = null, CueThresholds? thresholds = null, TrackKind? kind = null)
    {
        var found = Detect(w, CuePoints.None, thresholds);
        double length = w.Duration;
        double? cueIn = found.CueIn is > 0.05 and < 10 ? found.CueIn : null;
        double start = cueIn ?? 0;
        double? cueOut = found.CueOut is { } o && o < length - 0.1 && o - start > 20 ? o : null;
        double end = cueOut ?? length;
        bool keepFadeTail = KeepsFadeTail(thresholds, kind);
        // For short jingles and IDs, require the quiet section to precede the normal silence cutoff.
        // Silence after a hard ending and the extended portion of the tail cannot qualify it for a Mix marker.
        double? mix = found.Mix is { } m && m < end - 0.5 &&
            (m - start > 20 || keepFadeTail && m > start && found.CueOut is { } standardEnd && HasShortFade(w, m, standardEnd))
            ? m : null;
        // Calculate Mix with the usual Cue Out. Extending the fade tail only changes when the outgoing track stops.
        if (keepFadeTail && found.CueOut is { } standardOut)
        {
            double tailEnd = Math.Round(FadeTailEnd(w, standardOut), 2);
            if (tailEnd > standardOut)
                cueOut = tailEnd < length - 0.1 ? tailEnd : null;
        }
        return new CuePoints(CueIn: cueIn, Mix: mix, CueOut: cueOut, Auto: true, FileSize: size);
    }
}
