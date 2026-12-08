using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Playout.Engine;

namespace Playout.App.Controls;

/// <summary>Reads bitrate only for realized rows. The library search and the playout thread never wait on it.</summary>
public sealed class BitrateText : TextBlock
{
    public static readonly StyledProperty<string?> AudioPathProperty = AvaloniaProperty.Register<BitrateText, string?>(nameof(AudioPath));
    public string? AudioPath { get => GetValue(AudioPathProperty); set => SetValue(AudioPathProperty, value); }

    static readonly SemaphoreSlim Readers = new(4);
    static readonly Dictionary<(string Path, long Size, DateTime Updated), string> Cache = new();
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
        if (change.Property == AudioPathProperty) ReadPath();
    }

    async void ReadPath()
    {
        _lookup?.Cancel();
        Text = "";
        if (!this.IsAttachedToVisualTree() || string.IsNullOrWhiteSpace(AudioPath)) return;
        string path = AudioPath;
        using var request = new CancellationTokenSource();
        _lookup = request;
        try
        {
            await Readers.WaitAsync(request.Token);
            try
            {
                string text = await Task.Run(() => ReadFile(path), request.Token);
                if (!request.IsCancellationRequested) Text = text;
            }
            finally { Readers.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        finally { if (ReferenceEquals(_lookup, request)) _lookup = null; }
    }

    static string ReadFile(string path)
    {
        var file = new FileInfo(SharedPaths.ToLocal(path));
        if (!file.Exists) return "";
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc);
        lock (Cache)
            if (Cache.TryGetValue(key, out string? cached)) return cached;
        string text = AudioProbe.EncodedBitrate(path) is { } audio ? $"{audio.Format} {audio.Kbps} kbps" : "";
        lock (Cache)
        {
            if (Cache.Count >= 2048) Cache.Clear();
            Cache[key] = text;
        }
        return text;
    }
}
