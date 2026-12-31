using ManagedBass;

namespace Playout.Engine;

/// <summary>
/// Amplitude envelope of a file: per-slice peak and RMS (0..1, both channels combined),
/// at <see cref="PointsPerSecond"/> slices per second.
/// </summary>
public sealed record Waveform(float[] Peak, float[] Rms, double PointsPerSecond)
{
    public double Duration => Peak.Length / PointsPerSecond;
}

/// <summary>Builds waveforms by decoding files on a background thread (never on the on-air path), with a small cache.</summary>
public sealed class WaveformLoader
{
    public const int PointsPerSecond = 50;
    const int CacheSize = 16;

    public readonly record struct FileVersion(string LocalPath, long Length, DateTime Written, DateTime Created);
    readonly Dictionary<string, (FileVersion Version, Task<Waveform?> Load)> _cache = new();
    readonly LinkedList<string> _order = new();
    readonly object _lock = new();

    public static FileVersion? GetFileVersion(string path)
    {
        try
        {
            var file = new FileInfo(SharedPaths.ToLocal(path));
            return file.Exists ? new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public async Task<Waveform?> LoadAsync(string path)
    {
        if (await Task.Run(() => GetFileVersion(path)).ConfigureAwait(false) is not { } version) return null;
        var load = Load(path, version);
        var wave = await load.ConfigureAwait(false);
        if (wave != null) return wave;
        lock (_lock)
        {
            if (_cache.TryGetValue(path, out var cached) && cached.Load == load)
            {
                _cache.Remove(path);
                _order.Remove(path);
            }
        }
        return null;
    }

    internal Waveform? Ready(string path)
    {
        lock (_lock)
            return _cache.TryGetValue(path, out var cached) && cached.Load.IsCompletedSuccessfully
                ? cached.Load.Result : null;
    }

    Task<Waveform?> Load(string path, FileVersion version)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(path, out var cached) && cached.Version == version) return cached.Load;
            _order.Remove(path);
            var task = Task.Run(() => Decode(version.LocalPath));
            _cache[path] = (version, task);
            _order.AddLast(path);
            if (_order.Count > CacheSize)
            {
                _cache.Remove(_order.First!.Value);
                _order.RemoveFirst();
            }
            return task;
        }
    }

    /// <summary>Forgets a file's waveform (the file was replaced): read again next time.</summary>
    public void Forget(string path)
    {
        lock (_lock)
            if (_cache.Remove(path)) _order.Remove(path);
    }

    internal static Waveform? Build(string path) => Decode(SharedPaths.ToLocal(path));

    /// <summary>Reads the final 24 seconds for ending classification without decoding the rest of the track.</summary>
    public static bool? EndingFades(FileVersion file, CancellationToken cancellationToken = default) =>
        Decode(file.LocalPath, tailSeconds: 24, cancellationToken) is { } tail ? CueDetector.EndingFades(tail) : null;

    static Waveform? Decode(string localPath, double? tailSeconds = null, CancellationToken cancellationToken = default)
    {
        var flags = BassFlags.Decode | BassFlags.Float;
        if (tailSeconds != null) flags |= BassFlags.Prescan; // accurate tail seek for variable-bit-rate MP3s
        int h = Bass.CreateStream(localPath, 0, 0, flags);
        if (h == 0) return null;
        try
        {
            if (tailSeconds is { } seconds)
            {
                var length = Bass.ChannelGetLength(h);
                if (length <= 0) return null;
                long start = length - Bass.ChannelSeconds2Bytes(h, seconds);
                if (start > 0 && !Bass.ChannelSetPosition(h, start)) return null;
            }
            var info = Bass.ChannelGetInfo(h);
            int channels = Math.Max(1, info.Channels);
            int framesPerPoint = Math.Max(1, info.Frequency / PointsPerSecond);
            int samplesPerPoint = framesPerPoint * channels;

            var peaks = new List<float>(PointsPerSecond * 300);
            var rms = new List<float>(PointsPerSecond * 300);
            var buffer = new float[samplesPerPoint * 64];

            float peak = 0;
            double sumSquares = 0;
            int inPoint = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int bytes = Bass.ChannelGetData(h, buffer, buffer.Length * sizeof(float));
                if (bytes <= 0) break;
                int count = bytes / sizeof(float);
                for (int i = 0; i < count; i++)
                {
                    float v = Math.Abs(buffer[i]);
                    if (v > peak) peak = v;
                    sumSquares += v * v;
                    if (++inPoint == samplesPerPoint)
                    {
                        peaks.Add(Math.Min(1f, peak));
                        rms.Add((float)Math.Min(1, Math.Sqrt(sumSquares / samplesPerPoint)));
                        peak = 0;
                        sumSquares = 0;
                        inPoint = 0;
                    }
                }
            }
            if (inPoint > 0)
            {
                peaks.Add(Math.Min(1f, peak));
                rms.Add((float)Math.Min(1, Math.Sqrt(sumSquares / inPoint)));
            }
            return new Waveform(peaks.ToArray(), rms.ToArray(), PointsPerSecond);
        }
        finally
        {
            Bass.StreamFree(h);
        }
    }
}
