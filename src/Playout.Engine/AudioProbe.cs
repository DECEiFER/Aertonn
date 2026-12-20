using ManagedBass;

namespace Playout.Engine;

/// <summary>
/// Reads a file's length the way the player does (BASS, from the headers, without decoding), for the library.
/// Works without the playout engine running: BASS's no-sound device is enough to open decode streams.
/// </summary>
public static class AudioProbe
{
    static readonly Lazy<bool> Ready = new(() =>
    {
        try
        {
            PlayoutEngine.LoadPlugins();
            // Device 0 ("no sound") only serves decoding here; the engine picks its output devices explicitly.
            return Bass.Init(0) || Bass.LastError == Errors.Already;
        }
        catch (DllNotFoundException)
        {
            return false; // no BASS next to the program
        }
    });

    /// <summary>Decodes a file for auto-cue analysis without requiring a playout engine. Call off the UI thread.</summary>
    public static CuePoints? AnalyzeCuePoints(string path, long? fileSize = null, CueThresholds? thresholds = null,
        TrackKind? kind = null, CuePoints? introBounds = null)
    {
        if (!Ready.Value) return null;
        var wave = WaveformLoader.Build(path);
        if (wave == null && Bass.LastError == Errors.Init)
        {
            Bass.Init(0);
            wave = WaveformLoader.Build(path);
        }
        if (wave is not { Peak.Length: > 0 }) return null;
        var cues = CueDetector.Auto(wave, fileSize, thresholds, kind ?? TrackClassifier.Classify(path));
        var bounds = introBounds ?? cues;
        return thresholds?.DetectIntro == false
            ? cues : cues with { Intro = VocalIntro.Find(path, bounds.CueIn ?? 0, bounds.CueOut ?? wave.Duration) };
    }

    /// <summary>First confident vocal position in seconds from the start of the file. Call off the UI thread.</summary>
    public static double? FindVocalIntro(string path, double start, double? end = null) =>
        Ready.Value && (end ?? Duration(path)) is { } stop ? VocalIntro.Find(path, start, stop) : null;

    /// <summary>Length in seconds, or null when BASS isn't available or can't open the file.</summary>
    public static double? Duration(string path)
    {
        int h = OpenFile(path);
        if (h == 0) return null;
        try
        {
            long bytes = Bass.ChannelGetLength(h, PositionFlags.Bytes);
            return bytes > 0 ? Bass.ChannelBytes2Seconds(h, bytes) : null;
        }
        finally
        {
            Bass.StreamFree(h);
        }
    }

    /// <summary>Storage format and average encoded kilobits per second. Reads the file header off the UI thread.</summary>
    public static (string Format, int Kbps)? EncodedBitrate(string path)
    {
        string format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        // The codec header knows the MPEG frame bitrate and VBR average. The decoder's byte-rate estimate can
        // include framing or tags, which visibly inflates the displayed rate for a short clip.
        int encoded = Tags.ReadBitrate(path);
        if (encoded > 0) return (format, encoded);

        int h = OpenFile(path);
        if (h == 0) return null;
        try
        {
            format = Bass.ChannelGetInfo(h).ChannelType switch
            {
                ChannelType.MP3 => "MP3", ChannelType.MP2 => "MP2", ChannelType.MP1 => "MP1",
                ChannelType.FLAC or ChannelType.FLAC_OGG => "FLAC", ChannelType.OPUS => "Opus",
                ChannelType.AAC => "AAC", ChannelType.ALAC => "ALAC", ChannelType.OGG => "Vorbis",
                ChannelType.AIFF => "AIFF", ChannelType.Wave or ChannelType.WavePCM or ChannelType.WaveFloat => "WAV",
                _ => format,
            };
            return Bass.ChannelGetAttribute(h, ChannelAttribute.Bitrate, out float rate) && float.IsFinite(rate) && rate >= 1
                ? (format, (int)Math.Round(rate)) : null;
        }
        finally { Bass.StreamFree(h); }
    }

    static int OpenFile(string path)
    {
        if (!Ready.Value) return 0;
        path = SharedPaths.ToLocal(path);
        int h = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float);
        if (h == 0 && Bass.LastError == Errors.Init)
        {
            // Something in this program let go of BASS (an engine or a preview closed): open the "no sound" device again.
            Bass.Init(0);
            h = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float);
        }
        return h;
    }
}
