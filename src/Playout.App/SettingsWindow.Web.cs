using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Playout.Engine;

namespace Playout.App;

/// <summary>Settings → Website: the JSON post, and the files and FTP uploads made from templates.</summary>
public partial class SettingsWindow
{
    /// <summary>The outputs being edited (their rows change them in place).</summary>
    readonly List<MetadataOutput> _webOutputs = new();

    /// <summary>
    /// For the Test buttons where nothing plays (Aertonn Production): what is on air, as the studios last said (null: nothing
    /// lately; the station's name is sent). Asked off the UI thread.
    /// </summary>
    internal Func<WebTestNow?>? OnAirForTest { get; set; }

    /// <summary>For the Test buttons in Aertonn Production: whether the song with this file is kept off the website.</summary>
    internal Func<string, bool>? NotForWebForTest { get; set; }
    internal Func<string, string?>? LibraryAlbumForTest { get; set; }

    const string WebFields = "{artist} {title} {album} {type} {duration} {started} {next_artist} {next_title} {next_album} {station} {show} {presenter}";
    sealed record WebType(TrackKind Kind)
    {
        public override string ToString() => LibraryRow.TypeName(Kind);
    }

    void LoadWeb(WebNowPlayingSettings web)
    {
        WebJsonFields.Text = L.F("JSON fields: {0}", "station, updated, now, next, show, cover");
        WebJsonDetails.Text = L.F("Track fields under now and next: {0}. Show fields: {1}. Times are UTC and duration is in seconds.",
            "artist, title, album, type, duration, started", "name, presenter, ends");
        WebTemplateFields.Text = L.F("Text template fields: {0}", WebFields);
        WebTemplateExamples.Text = L.F("Example templates: {0}", "{artist} - {title}   •   {artist} - {album} - {title}   •   {title} - {artist}");
        WebBox.IsChecked = web.Enabled;
        WebUrlBox.Text = web.Url;
        WebKeyBox.Text = web.Key;
        WebSongsOnlyBox.IsChecked = web.SongsOnly;
        var choices = Enum.GetValues<TrackKind>().Where(kind => kind != TrackKind.Pause)
            .Select(kind => new WebType(kind)).OrderBy(kind => kind.ToString()).ToArray();
        WebTrackTypesBox.ItemsSource = choices;
        foreach (var choice in choices.Where(choice => web.TrackTypes?.Contains(choice.Kind) == true)) WebTrackTypesBox.SelectedItems?.Add(choice);
        WebUseTypesBox.IsChecked = web.TrackTypes != null;
        void ShowTypes()
        {
            WebTrackTypesBox.IsVisible = WebUseTypesBox.IsChecked == true;
            WebSongsOnlyBox.IsEnabled = WebUseTypesBox.IsChecked != true;
        }
        ShowTypes();
        WebUseTypesBox.IsCheckedChanged += (_, _) => ShowTypes();
        WebCoverBox.IsChecked = web.SendCover;
        WebDelayBox.Value = (decimal)Math.Clamp(web.DelaySeconds, 0, 600);
        _webOutputs.Clear();
        _webOutputs.AddRange(web.Outputs.Select(o => o.Clone()));
        ShowWebOutputs();
        WebPanel.IsEnabled = web.Enabled;
        WebBox.IsCheckedChanged += (_, _) => WebPanel.IsEnabled = WebBox.IsChecked == true;
        AddWebTextButton.Click += (_, _) =>
        {
            _webOutputs.Add(new MetadataOutput { Kind = MetadataOutputKind.Text });
            ShowWebOutputs();
        };
        AddWebCoverButton.Click += (_, _) =>
        {
            _webOutputs.Add(new MetadataOutput { Kind = MetadataOutputKind.Cover, Template = "" });
            ShowWebOutputs();
        };
        AddWebGetButton.Click += (_, _) =>
        {
            _webOutputs.Add(new MetadataOutput { Kind = MetadataOutputKind.HttpGet });
            ShowWebOutputs();
        };
        // Only the on-air program has something to send; Aertonn Production (where this tab is) has nothing on air.
        WebTestButton.IsVisible = WebTestText.IsVisible = _engine != null;
        WebTestButton.Click += async (_, _) => await TestWeb();
        WebPostTestButton.Click += async (_, _) => await TestPost();
    }

    /// <summary>What a test sends: what is on air here (with what is next and the show), else what the studios last played (Pro).</summary>
    async Task<WebTestNow?> TestNow()
    {
        if (_engine != null)
            return _engine.GetStatus() is { State: not PlayerState.Stopped, Current: { } current } st
                ? new WebTestNow(current, DateTime.UtcNow.AddSeconds(-Math.Max(0, st.Position - current.Start)), _main?.WebNext, _main?.WebShow)
                : null;
        if (OnAirForTest is not { } onAir) return null;
        try { return await Task.Run(onAir); }
        catch (Exception) { return null; } // the database can't be read: the station's name
    }

    string TestStation() => StationNameBox.Text?.Trim() is { Length: > 0 } name ? name : AppInfo.Name;

    /// <summary>
    /// Sends once with these settings, as the on-air program would: the same rules (songs only, songs kept off the
    /// website, pauses, the cover's size), nothing made up. The answer: whether it worked, and what went.
    /// </summary>
    async Task<(bool Ok, string Text)> SendTest(WebNowPlayingSettings web)
    {
        web.Enabled = true;
        web.DelaySeconds = 0;
        var now = await TestNow();
        Func<string, bool>? notForWeb = _main != null ? path => _main.MusicLibrary.Db?.IsNotForWeb(path) ?? false : NotForWebForTest;
        Func<string, string?>? album = _main != null ? path => _main.MusicLibrary.Db?.GetByPath(path)?.Album : LibraryAlbumForTest;
        using var output = new WebNowPlaying(web, TestStation(), notForWeb, background: false, libraryAlbum: album);
        output.Update(now?.OnAir, now?.Next, now?.Show, now?.Started);
        string? said = await Task.Run(output.SendNowAsync);
        if (output.Error != null) return (false, L.F("✗ Failed: {0}", output.Error));
        if (said != null) return (false, L.F("Nothing sent: {0}", said)); // what is on air isn't for the website
        if (output.WroteNothing)
            return (false, L.T("Nothing written: the song on air has no cover, and there is no picture for songs without one (on air, the picture stays as it was)"));
        string what = now?.OnAir is { } item ? item.Display : L.T("the station's name (nothing on air)");
        if (now is { Partial: true, OnAir: not null }) what += " " + L.T("(from here, without what is next or the live show: the studio sends them with the next song)");
        return (true, what);
    }

    /// <summary>Posts the JSON to the website's page only, with the address and key on screen.</summary>
    async Task TestPost()
    {
        var web = WebFromUi();
        WebPostTestText.IsVisible = true;
        if (web.Url.Length == 0) { WebPostTestText.Text = L.T("Type the page's address first."); return; }
        web.Outputs = new();
        WebPostTestButton.IsEnabled = false;
        WebPostTestText.Text = L.T("Sending…");
        try
        {
            var (ok, text) = await SendTest(web);
            WebPostTestText.Text = ok ? L.F("✓ The page took it: {0}", text) : text;
        }
        finally
        {
            WebPostTestButton.IsEnabled = true;
        }
    }

    /// <summary>Writes one output (a text, or the cover picture) once, to its file, FTP or web page, and says how it went.</summary>
    async Task TestOutput(MetadataOutput o, TextBlock result, Button button)
    {
        result.IsVisible = true;
        if (o.Target.Trim().Length == 0) { result.Text = L.T("Type where it goes first."); return; }
        button.IsEnabled = false;
        result.Text = L.T("Sending…");
        try
        {
            var output = o.Clone();
            output.Enabled = true;
            var web = WebFromUi();
            web.Url = "";
            web.Outputs = [output];
            var (ok, text) = await SendTest(web);
            result.Text = (ok ? L.F("✓ Written to {0}: {1}", output.Display, text) : text)
                + (o.Enabled ? "" : " " + L.T("(this one is switched off: on air it isn't written)"));
        }
        catch (Exception ex)
        {
            result.Text = L.F("✗ Failed: {0}", ex.Message);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    WebNowPlayingSettings WebFromUi() => new()
    {
        Enabled = WebBox.IsChecked == true,
        Url = WebUrlBox.Text?.Trim() ?? "",
        Key = WebKeyBox.Text?.Trim() ?? "",
        SongsOnly = WebSongsOnlyBox.IsChecked == true,
        TrackTypes = WebUseTypesBox.IsChecked == true ? WebTrackTypesBox.SelectedItems?.OfType<WebType>().Select(t => t.Kind).ToList() ?? [] : null,
        SendCover = WebCoverBox.IsChecked == true,
        DelaySeconds = (double)(WebDelayBox.Value ?? 0),
        Outputs = _webOutputs.Where(o => o.Target.Trim().Length > 0).Select(o => o.Clone()).ToList(),
    };

    /// <summary>A box per output: where it goes, the FTP login, and the template (text) or the picture without a cover.</summary>
    void ShowWebOutputs()
    {
        WebOutputsPanel.Children.Clear();
        foreach (var o in _webOutputs)
        {
            bool get = o.Kind == MetadataOutputKind.HttpGet;
            var panel = new StackPanel { Spacing = 6 };
            var head = new DockPanel();
            var remove = new Button { Content = L.T("Remove"), Classes = { "tool" } };
            remove.Click += (_, _) =>
            {
                _webOutputs.Remove(o);
                ShowWebOutputs();
            };
            DockPanel.SetDock(remove, Dock.Right);
            head.Children.Add(remove);
            var test = new Button
            {
                Content = L.T("Test"), Classes = { "tool" }, Margin = new Avalonia.Thickness(0, 0, 6, 0),
                [ToolTip.TipProperty] = o.Kind == MetadataOutputKind.Cover
                    ? L.T("Sends the cover picture once, as on air (the song's, else the one for songs without a cover) and says how it went")
                    : get ? L.T("Sends this web GET request once with the current metadata")
                    : L.T("Writes the text once (what is on air, or the station's name) and says how it went"),
            };
            var testResult = new TextBlock { Classes = { "note" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
            test.Click += async (_, _) => await TestOutput(o, testResult, test);
            DockPanel.SetDock(test, Dock.Right);
            head.Children.Add(test);
            var enabled = new CheckBox
            {
                Content = o.Kind == MetadataOutputKind.Cover ? L.T("The cover picture") : get ? L.T("Web GET request") : L.T("A text"),
                IsChecked = o.Enabled, FontWeight = FontWeight.SemiBold,
            };
            enabled.IsCheckedChanged += (_, _) => o.Enabled = enabled.IsChecked == true;
            head.Children.Add(enabled);
            panel.Children.Add(head);

            var target = new TextBox
            {
                Text = o.Target,
                PlaceholderText = get ? "https://example.com/nowplaying?artist={artist}&title={title}"
                    : o.Kind == MetadataOutputKind.Cover ? "https://www.example.com/nowplaying/nowplaying.php?file=cover.jpg"
                    : "ftp://ftp.example.com/www/nowplaying.txt",
            };
            target.TextChanged += (_, _) => o.Target = target.Text ?? "";
            var choose = new Button { Content = L.T("File…") };
            choose.Click += async (_, _) =>
            {
                var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("File to write"),
                    SuggestedFileName = o.Kind == MetadataOutputKind.Cover ? "cover.jpg" : "nowplaying.txt",
                    ShowOverwritePrompt = false,
                });
                if (file?.TryGetLocalPath() is { } path) target.Text = SharedPaths.ToLibrary(path); // as every studio sees it
            };
            panel.Children.Add(get ? Labelled(L.T("Web address template"), target) : Labelled(L.T("Destination"), WithButton(target, choose)));
            if (o.Kind == MetadataOutputKind.Text)
            {
                panel.Children.Add(new TextBlock
                {
                    Classes = { "note" }, TextWrapping = TextWrapping.Wrap,
                    Text = L.F("Serial and network examples: {0}", "serial:COM3  ·  serial:/dev/ttyUSB0  ·  tcp://localhost:9000  ·  udp://localhost:9000"),
                });
                var baud = new NumericUpDown { Minimum = 300, Maximum = 921600, Increment = 1200, Value = o.SerialBaud, Width = 140 };
                baud.ValueChanged += (_, _) => o.SerialBaud = (int)(baud.Value ?? 9600);
                var rate = Labelled(L.T("Speed (baud)"), baud);
                rate.IsVisible = o.IsSerial;
                target.TextChanged += (_, _) => rate.IsVisible = o.IsSerial;
                panel.Children.Add(rate);
            }

            var user = new TextBox { Text = o.User, Width = 200 };
            user.TextChanged += (_, _) => o.User = user.Text ?? "";
            var password = new TextBox { Text = o.Password, Width = 200, PasswordChar = '•' };
            password.TextChanged += (_, _) => o.Password = password.Text ?? "";
            var login = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            if (!get)
            {
                login.Children.Add(new TextBlock { Text = L.T("FTP user"), VerticalAlignment = VerticalAlignment.Center });
                login.Children.Add(user);
            }
            login.Children.Add(new TextBlock { Text = get ? L.T("Web key") : L.T("password (web: the key)"), VerticalAlignment = VerticalAlignment.Center });
            login.Children.Add(password);
            panel.Children.Add(login);

            if (o.Kind == MetadataOutputKind.Text)
            {
                var template = new TextBox { Text = o.Template, AcceptsReturn = true, MinHeight = 34, FontFamily = new FontFamily("monospace") };
                template.TextChanged += (_, _) => o.Template = template.Text ?? "";
                panel.Children.Add(Labelled(L.T("Template"), template));
                panel.Children.Add(new TextBlock
                {
                    Classes = { "note" }, TextWrapping = TextWrapping.Wrap,
                    Text = L.F("When nothing is on air, {0} gives the station name. Fields are escaped in XML, HTML, and JSON files.", "{title}"),
                });
            }
            else if (!get)
            {
                var fallback = new TextBox { Text = o.Fallback, PlaceholderText = L.T("None: the picture stays as it was") };
                fallback.TextChanged += (_, _) => o.Fallback = fallback.Text ?? "";
                var pick = new Button { Content = L.T("Choose…") };
                pick.Click += async (_, _) =>
                {
                    var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = L.T("Picture for songs without a cover"),
                        FileTypeFilter = [new FilePickerFileType(L.T("Images")) { Patterns = ["*.png", "*.jpg", "*.jpeg"] }],
                    });
                    if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) fallback.Text = SharedPaths.ToLibrary(path);
                };
                panel.Children.Add(Labelled(L.T("For songs without a cover (e.g. the station's logo)"), WithButton(fallback, pick)));
                panel.Children.Add(new TextBlock
                {
                    Classes = { "note" }, TextWrapping = TextWrapping.Wrap,
                    Text = L.T("The picture is written as it is in the song's file (JPEG or PNG), whatever the name ends with."),
                });
            }
            panel.Children.Add(testResult);
            WebOutputsPanel.Children.Add(new Border
            {
                BorderBrush = Brushes.Gray, BorderThickness = new Avalonia.Thickness(1), CornerRadius = new Avalonia.CornerRadius(4),
                Padding = new Avalonia.Thickness(10), Child = panel,
            });
        }
    }

    static Control Labelled(string label, Control control)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Classes = { "label" }, Text = label });
        panel.Children.Add(control);
        return panel;
    }

    static Control WithButton(Control box, Button button)
    {
        var dock = new DockPanel();
        button.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        dock.Children.Add(button);
        dock.Children.Add(box);
        return dock;
    }

    /// <summary>Sends what is on air now to the website and the outputs, with the settings on screen.</summary>
    async Task TestWeb()
    {
        if (_engine == null) return;
        var web = WebFromUi();
        web.SongsOnly = false; // send whatever is on air
        web.DelaySeconds = 0;
        string station = StationNameBox.Text?.Trim() is { Length: > 0 } name ? name : AppInfo.Name;
        var status = _engine?.GetStatus();
        var onAir = status is { State: not PlayerState.Stopped } st ? st.Current : null;
        WebTestButton.IsEnabled = false;
        WebTestText.Text = L.T("Sending…");
        using var output = new WebNowPlaying(web, station, path => _main?.MusicLibrary.Db?.IsNotForWeb(path) ?? false,
            libraryAlbum: path => _main?.MusicLibrary.Db?.GetByPath(path)?.Album);
        output.Update(onAir, null);
        string? error = await output.SendNowAsync();
        WebTestText.Text = error == null ? L.F("Sent: {0}", (onAir == null ? L.T("nothing on air") : onAir.Display)) : L.F("Failed: {0}", error);
        WebTestButton.IsEnabled = true;
    }
}

/// <summary>What is on air for a Test button: the item, when it started (UTC), what is next and the live show; Partial: next and the show aren't known (Aertonn Production).</summary>
internal sealed record WebTestNow(Track? OnAir, DateTime? Started, Track? Next, ShowInfo? Show, bool Partial = false);
