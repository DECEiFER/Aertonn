using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>A listener's request, taken by the staff (in Aertonn Broadcast or the web remote), waiting for the presenter.</summary>
public sealed record SongRequest(Guid Id, string Path, string Title, string Artist, string Listener, string Message, string TakenBy, DateTime At)
{
    public string Display => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
    public string Dedication => Note.Dedication();
    internal RequestNote Note => new(Listener, Message);
}

internal sealed record RequestNote(string Listener, string Message)
{
    internal const string PlaylistTag = "request:";
    internal static bool IsRequest(Track? track) => track?.Tag?.StartsWith(PlaylistTag, StringComparison.Ordinal) == true;
    internal string Dedication() => (Listener.Trim(), Message.Trim()) switch
    {
        ({ Length: > 0 } who, { Length: > 0 } what) => L.F("Request from {0}: {1}", who, what),
        ({ Length: > 0 } who, _) => L.F("Request from {0}", who),
        (_, { Length: > 0 } what) => L.F("Request: {0}", what),
        _ => L.T("A listener's request"),
    };

    internal string ToPlaylistTag() => PlaylistTag + JsonSerializer.Serialize(this);
    internal string Label() => Listener.Length > 0 ? L.F("Request: {0}", Listener) : L.T("Request");
}

/// <summary>
/// Listener requests: the staff take them (phone, messages) and put them in a list; the presenter puts each on air
/// next, or turns it down. Nothing is open to the internet; the list is this studio's (gone at a restart).
/// </summary>
public partial class MainWindow
{
    readonly List<SongRequest> _requests = new();

    /// <summary>The requests waiting changed (on the UI thread).</summary>
    public event Action? RequestsChanged;

    public IReadOnlyList<SongRequest> Requests => _requests;

    /// <summary>Songs in the library for a request (off the UI thread): path, title, artist, length.</summary>
    public List<(string Path, string Title, string Artist, double Seconds)> SearchSongs(string text)
    {
        if (_library.Db is not { } db || text.Trim().Length < 2) return new();
        return db.Search(text, CategoryFilter.All, 30).Tracks.Where(t => !t.Missing)
            .Select(t => (t.Path, t.Title.Length > 0 ? t.Title : Path.GetFileNameWithoutExtension(t.Path), t.Artist, t.Duration)).ToList();
    }

    /// <summary>Takes a request: in the list for the presenter. The reason when it can't be (the file isn't there).</summary>
    public string? AddRequest(string path, string title, string artist, string listener, string message, string takenBy)
    {
        if (!SharedPaths.FileExists(path)) return L.F("Not found: {0}", path);
        var request = new SongRequest(Guid.NewGuid(), path, title.Trim(), artist.Trim(), listener.Trim(), message.Trim(), takenBy, StationTime.Now);
        _requests.Add(request);
        ShowMessage(L.F("Request taken: {0} ({1})", request.Display, request.Dedication));
        RequestsChanged?.Invoke();
        ShowRequestCount();
        return null;
    }

    /// <summary>The presenter puts a request on next, with who it is for as its note (shown on air).</summary>
    public void AcceptRequest(Guid id, bool playNext = true)
    {
        if (_engine is not { } engine || _requests.FirstOrDefault(r => r.Id == id) is not { } request) return;
        _requests.Remove(request);
        engine.AddScheduled(request.Note.Label(),
            [new ScheduledItem(request.Path, Tag: request.Note.ToPlaylistTag(), Note: request.Dedication)], playNext ? NextInsertIndex() : -1);
        ShowMessage(playNext ? L.F("Request plays next: {0}", request.Display) : L.F("Added to the playlist: {0}", request.Display));
        RequestsChanged?.Invoke();
        ShowRequestCount();
    }

    void PlaylistRequestClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PlaylistRow { CanEditRequest: true } row })
            EditPlaylistRequest(row).Report();
    }

    async Task EditPlaylistRequest(PlaylistRow row)
    {
        if (_locked || row.IsPlayed || _engine is not { } engine || row.Track.Tag is not { } tag) return;
        RequestNote? request;
        try { request = JsonSerializer.Deserialize<RequestNote>(tag[RequestNote.PlaylistTag.Length..]); }
        catch (JsonException) { return; }
        if (request == null) return;

        var listener = new TextBox { Text = request.Listener, MaxLength = 200 };
        var message = new TextBox { Text = request.Message, MaxLength = 1000, AcceptsReturn = true, MinHeight = 66,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var save = new Button { Content = L.T("Save"), Classes = { "accent" }, IsDefault = true };
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true };
        var body = new StackPanel
        {
            Spacing = 6,
            Children = { new Label { Content = L.T("Listener"), Target = listener }, listener,
                new Label { Content = L.T("Message"), Target = message }, message },
        };
        var dialog = Dialogs.Create(this, L.T("Edit listener request"), body, Dialogs.Buttons(cancel, save));
        save.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => listener.Focus();
        if (!await dialog.ShowDialog<bool>(this) || _locked) return;
        var edit = request with { Listener = listener.Text?.Trim() ?? "", Message = message.Text?.Trim() ?? "" };
        engine.UpdatePlaylistNote(row.Id, tag, edit.ToPlaylistTag(), edit.Label(), edit.Dedication());
    }

    public void DeclineRequest(Guid id)
    {
        if (_requests.FirstOrDefault(r => r.Id == id) is not { } request) return;
        _requests.Remove(request);
        ShowMessage(L.F("Request turned down: {0}", request.Display));
        RequestsChanged?.Invoke();
        ShowRequestCount();
    }

    /// <summary>The Requests button says how many are waiting.</summary>
    void ShowRequestCount()
    {
        RequestsButton.Content = _requests.Count > 0 ? L.F("Requests ({0})…", _requests.Count) : L.T("Requests…");
        RequestsButton.Classes.Set("accent", _requests.Count > 0);
    }

    RequestsWindow? _requestsWindow;

    void OpenRequests()
    {
        if (_requestsWindow is { } open) { Front(open); return; }
        _requestsWindow = new RequestsWindow(this);
        _requestsWindow.Closed += (_, _) => _requestsWindow = null;
        _requestsWindow.Show(this);
    }

    public string CurrentUserName => _user?.Name ?? AppInfo.UserName;
}
