using System.Text.Json;
using TagLib;
using Id3v2 = TagLib.Id3v2;
using Mpeg4 = TagLib.Mpeg4;
using Ogg = TagLib.Ogg;

namespace Playout.Engine;

/// <summary>Portable Aertonn cue markers, in seconds, stored in a format's native custom text tag.</summary>
public static class CueTags
{
    const string Key = "AERTONN_CUES_V1";
    const string Mp4Issuer = "com.aertonn";

    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".mp3" or ".wav" or ".flac" or ".ogg" or ".oga" or ".m4a" or ".mp4";

    public static CuePoints? Read(string path)
    {
        if (!Supports(path)) return null;
        try
        {
            using var file = TagLib.File.Create(SharedPaths.ToLocal(path));
            var value = Value(file);
            if (value is not { Length: > 0 and <= 4096 }) return null;
            var cues = JsonSerializer.Deserialize<CuePoints>(value);
            return cues is { HasValues: true } && Valid(cues, file.Properties?.Duration.TotalSeconds ?? 0)
                ? cues with { Auto = false, FileSize = null } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CorruptFileException or UnsupportedFormatException)
        {
            return null;
        }
    }

    /// <summary>Writes and verifies a sibling copy before replacing the audio file.</summary>
    public static void Write(string path, CuePoints cues)
    {
        if (!Supports(path)) throw new NotSupportedException(L.T("This kind of file has no tags that can be edited."));
        var source = WaveformLoader.GetFileVersion(path) ?? throw new FileNotFoundException(L.T("The file isn't there"));
        string extension = Path.GetExtension(source.LocalPath);
        string copy = Path.Combine(Path.GetDirectoryName(source.LocalPath)!, $".aertonn-cues-{Guid.NewGuid():N}{extension}");
        var portable = cues with { Auto = false, FileSize = null };
        string? value = portable.HasValues ? JsonSerializer.Serialize(portable) : null;
        try
        {
            System.IO.File.Copy(source.LocalPath, copy);
            using (var file = TagLib.File.Create(copy))
            {
                if (!Valid(portable, file.Properties?.Duration.TotalSeconds ?? 0))
                    throw new InvalidDataException(L.T("The cue markers do not fit this audio file."));
                if (Value(file) == value) return;
                SetValue(file, value);
                file.Save();
            }
            using (var written = TagLib.File.Create(copy))
                if (Value(written) != value)
                    throw new IOException(L.T("The cue tags could not be verified."));
            if (WaveformLoader.GetFileVersion(path) != source)
                throw new IOException(L.T("The audio file changed before its cue tags could be saved."));
            System.IO.File.Replace(copy, source.LocalPath, null);
        }
        finally
        {
            try { System.IO.File.Delete(copy); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static TagTypes CueTagType(TagLib.File file) => file switch
    {
        TagLib.Flac.File or TagLib.Ogg.File => TagTypes.Xiph,
        TagLib.Mpeg4.File => TagTypes.Apple,
        _ => TagTypes.Id3v2,
    };

    static string? Value(TagLib.File file)
    {
        var value = file.GetTag(CueTagType(file), false) switch
        {
            Ogg.XiphComment xiph => xiph.GetFirstField(Key),
            Mpeg4.AppleTag apple => apple.GetDashBox(Mp4Issuer, Key),
            Id3v2.Tag id3 => Id3v2.UserTextInformationFrame.Get(id3, Key, false)?.Text.FirstOrDefault(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    static void SetValue(TagLib.File file, string? value)
    {
        switch (file.GetTag(CueTagType(file), value != null))
        {
            case Ogg.XiphComment xiph:
                if (value == null) xiph.RemoveField(Key);
                else xiph.SetField(Key, value);
                break;
            case Mpeg4.AppleTag apple:
                apple.SetDashBoxes(Mp4Issuer, Key, value == null ? [] : [value]);
                break;
            case Id3v2.Tag id3:
                if (value == null && Id3v2.UserTextInformationFrame.Get(id3, Key, false) is { } frame)
                    id3.RemoveFrame(frame);
                else if (value != null)
                    id3.SetUserTextAsString(Key, value);
                break;
            default:
                throw new NotSupportedException(L.T("This kind of file has no tags that can be edited."));
        }
    }

    static bool Valid(CuePoints cues, double length)
    {
        double start = cues.CueIn ?? 0;
        double end = cues.CueOut ?? (length > 0 ? length + 0.1 : double.PositiveInfinity);
        if (start >= end) return false;
        double previous = start;
        foreach (double value in new[] { cues.Intro, cues.Intro2, cues.Intro3, cues.Outro }.OfType<double>())
        {
            if (value < previous || value >= end) return false;
            previous = value;
        }
        if (cues.Mix is { } mix && (mix < start || mix > end)) return false;
        return new[] { cues.CueIn, cues.Intro, cues.Intro2, cues.Intro3, cues.Outro, cues.Mix, cues.CueOut }
            .OfType<double>().All(value => double.IsFinite(value) && value >= 0 && (length <= 0 || value <= length + 0.1));
    }
}
