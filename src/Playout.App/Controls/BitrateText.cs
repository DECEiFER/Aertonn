using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Playout.Engine;

namespace Playout.App.Controls;

/// <summary>Reads file information only for realized, visible rows, away from the UI and playout threads.</summary>
public abstract class AudioFileText : TextBlock
{
    public static readonly StyledProperty<string?> AudioPathProperty = AvaloniaProperty.Register<AudioFileText, string?>(nameof(AudioPath));
    public string? AudioPath { get => GetValue(AudioPathProperty); set => SetValue(AudioPathProperty, value); }

    static readonly Dictionary<(Type Reader, WaveformLoader.FileVersion File), string> Cache = new();
    protected abstract SemaphoreSlim Readers { get; }
    protected abstract string ReadFile(string path, WaveformLoader.FileVersion file, CancellationToken token);
    protected virtual string? ManualText => null;
    CancellationTokenSource? _lookup;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReadPath();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _lookup?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AudioPathProperty || change.Property == IsVisibleProperty) ReadPath();
    }

    protected async void ReadPath()
    {
        _lookup?.Cancel();
        Text = "";
        if (!IsVisible || !this.IsAttachedToVisualTree() || string.IsNullOrWhiteSpace(AudioPath)) return;
        if (ManualText is { } manual)
        {
            Text = manual;
            return;
        }
        string path = AudioPath;
        using var request = new CancellationTokenSource();
        _lookup = request;
        try
        {
            await Readers.WaitAsync(request.Token);
            try
            {
                string text = await Task.Run(() => GetFileText(path, request.Token), request.Token);
                if (!request.IsCancellationRequested) Text = text;
            }
            finally { Readers.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        finally { if (ReferenceEquals(_lookup, request)) _lookup = null; }
    }

    string GetFileText(string path, CancellationToken token)
    {
        if (WaveformLoader.GetFileVersion(path) is not { } file) return "";
        var key = (GetType(), file);
        lock (Cache)
            if (Cache.TryGetValue(key, out string? cached)) return cached;
        token.ThrowIfCancellationRequested();
        string text = ReadFile(path, file, token);
        if (text.Length == 0) return text;
        lock (Cache)
        {
            if (Cache.Count >= 2048) Cache.Clear();
            Cache[key] = text;
        }
        return text;
    }
}

public sealed class BitrateText : AudioFileText
{
    static readonly SemaphoreSlim _readers = new(4);
    protected override SemaphoreSlim Readers => _readers;

    protected override string ReadFile(string path, WaveformLoader.FileVersion file, CancellationToken token) =>
        AudioProbe.EncodedBitrate(path) is { } audio ? $"{audio.Format} {audio.Kbps} kbps" : "";
}

public sealed class EndingText : AudioFileText
{
    public static readonly StyledProperty<bool?> EndingOverrideProperty =
        AvaloniaProperty.Register<EndingText, bool?>(nameof(EndingOverride));

    public bool? EndingOverride { get => GetValue(EndingOverrideProperty); set => SetValue(EndingOverrideProperty, value); }

    static readonly SemaphoreSlim _readers = new(1);
    protected override SemaphoreSlim Readers => _readers;

    protected override string? ManualText => EndingOverride switch { true => "F", false => "C", null => null };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EndingOverrideProperty) ReadPath();
    }

    protected override string ReadFile(string path, WaveformLoader.FileVersion file, CancellationToken token) =>
        WaveformLoader.EndingFades(file, token) switch { true => "F", false => "C", null => "" };
}
