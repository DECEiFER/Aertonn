using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Playout.App.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Shows the selected named cartwall and keeps playback keyed by wall and absolute slot.
/// Each cart has a file and optionally a colour and an icon. Changes are saved straight away.
/// </summary>
public partial class MainWindow
{
    readonly List<CartSlot> _carts = new();
    int _cartPage;
    // Load visible carts first and prepare the others gradually for controller shortcuts.
    readonly SemaphoreSlim _cartDecoders = new(2);
    CartwallPage? _warmingCartwall;

    /// <summary>Carts on air, by cartwall and button, so a cart keeps playing (and can still be stopped) after switching cartwalls.</summary>
    readonly Dictionary<(string Page, int Index, string Path), int> _playingCarts = new();
    readonly Dictionary<(string Page, int Index, string Path), long> _cartFadeUntil = new();
    readonly Dictionary<int, CartRun> _cartsOnAir = new(); // for the as-run log, by handle
    PreviewPlayer? _cartPreview;
    (string Page, int Index, string Path)? _cartPreviewKey;
    double? _cartPreviewEnd;
    Timer? _cartDisplayTimer;
    int _cartDisplayQueued;

    sealed record CartRun(string Path, DateTime Started, bool OnAir, double PausedSeconds = 0, DateTime? PausedAt = null);

    CartwallPage _page = null!;
    bool _fillingPicker;

    sealed class CartSlot
    {
        public required Panel Tile;
        public required Button Button;
        public required TextBlock Name;
        public required TextBlock Time;
        public required TextBlock Number;
        public required TextBlock Marker;
        public required Border MarkerBadge;
        public required StackPanel Tools;
        public required Button Pause;
        public required PathIcon PauseIcon;
        public required Button Cue;
        public required PathIcon Icon;
        public required Border Color;
        public required ProgressFill Progress;
        public required CartWaveform Waveform;
        public string? Path;
        public Task<CartAudio?>? Audio;
        public (double In, double Out) TrimThresholds;
        public CartAudio? Ready => Audio is { IsCompletedSuccessfully: true } task ? task.Result : null;
    }

    sealed record CartAudio(Waveform Wave, double Start, double End, WaveformLoader.FileVersion Version)
    {
        public double Length => End - Start;
    }

    void BuildCartwall()
    {
        _page = _settings.Cartwalls.First(c => c.Name == _settings.ActiveCartwall);
        CartwallPicker.SelectionChanged += (_, _) =>
        {
            if (!_fillingPicker && CartwallPicker.SelectedItem is string name && name != _page.Name) ShowCartwall(name);
        };
        PreviousCartPage.Click += (_, _) => { _cartPage--; ShowCartSlots(); };
        NextCartPage.Click += (_, _) => { _cartPage++; ShowCartSlots(); };
        CartScroll.ScrollChanged += (_, _) => LoadVisibleCarts();
        FillCartwallPicker();
        ShowCartSlots();
    }

    void EnsureCartSlots()
    {
        for (int i = _carts.Count; i < _page.Carts.Count; i++)
        {
            int index = i;
            var name = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeight.SemiBold, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
            var icon = new PathIcon { Width = 14, Height = 14, Margin = new Thickness(0, 2, 6, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left);
            var time = new TextBlock { FontSize = 16, LineHeight = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Right };
            time.Classes.Add("digits");
            var number = new TextBlock { Text = (i + 1).ToString(), FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Bottom };
            var marker = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            var markerBadge = new Border
            {
                Child = marker, Background = new SolidColorBrush(Color.Parse("#E5171B24")), CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1), Margin = new Thickness(0, 0, 0, 3), HorizontalAlignment = HorizontalAlignment.Left,
                IsVisible = false,
            };

            var title = new DockPanel { Children = { icon, name } };
            var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto,20"), Margin = new Thickness(8, 6) };
            Grid.SetRow(markerBadge, 1);
            var timeDisplay = new Viewbox { Child = time, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
            number.IsHitTestVisible = false;
            content.Children.Add(title);
            content.Children.Add(markerBadge);

            // The cart's own colour, under the progress fill.
            var color = new Border { CornerRadius = new CornerRadius(5), IsHitTestVisible = false };

            // Played part of the cart, filling the button from the left.
            var progress = new ProgressFill { CornerRadius = 5, IsHitTestVisible = false };
            progress.Classes.Add("cart-progress");

            var waveform = new CartWaveform { IsHitTestVisible = false };
            waveform.ApplyAppearance(_settings.Screen);
            var button = new Button { Content = new Panel { Children = { color, waveform, progress, content } }, MinHeight = 80 };
            button.Classes.Add("cart");
            button.Click += (_, _) => ToggleCart(index);

            // Drop a file (from the music browser or the file manager) on a cart to assign it.
            DragDrop.SetAllowDrop(button, true);
            button.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = !_locked && DroppedFiles.HasPaths(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
                button.Classes.Set("drop", e.DragEffects != DragDropEffects.None);
                e.Handled = true;
            });
            button.AddHandler(DragDrop.DragLeaveEvent, (_, _) => button.Classes.Set("drop", false));
            button.AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                button.Classes.Set("drop", false);
                if (!_locked) DropOnCart(index, DroppedFiles.Paths(e.DataTransfer)).Report();
                e.Handled = true;
            });

            var menu = new ContextMenu();
            menu.Opening += (_, _) => FillCartMenu(menu, index);
            button.ContextMenu = menu;

            var pauseIcon = new PathIcon { Width = 9, Height = 10, Data = (Geometry)this.FindResource("IconPause")! };
            var pause = new Button { Content = pauseIcon };
            pause.Classes.Add("cart-tool");
            pause.Click += (_, _) => ToggleCartPause(index);
            SetCartToolLabel(pause, L.T("Pause cart"));
            var cue = new Button { Content = L.T("PFL") };
            cue.Classes.Add("cart-tool");
            cue.Click += (_, _) => ToggleCartCue(index);
            SetCartToolLabel(cue, L.T("Preview cart off air"));
            var tools = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Children = { pause, cue },
            };
            // Share one bottom edge even when the cart border thickens or a different font is used.
            var footer = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 5,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(11, 0, 11, 9),
                Children = { number, timeDisplay, tools },
            };
            Grid.SetColumn(timeDisplay, 1);
            Grid.SetColumn(tools, 2);
            _carts.Add(new CartSlot
            {
                Tile = new Panel { Children = { button, footer } },
                Button = button, Name = name, Time = time, Number = number, Icon = icon, Color = color, Progress = progress, Waveform = waveform,
                Marker = marker, MarkerBadge = markerBadge, Tools = tools, Pause = pause, PauseIcon = pauseIcon, Cue = cue,
            });
        }
    }

    void ShowCartSlots()
    {
        EnsureCartSlots();
        bool scroll = _settings.Screen.ScrollCartwall;
        int count = _page.Carts.Count;
        int pages = Math.Max(1, (count + AppSettings.CartCount - 1) / AppSettings.CartCount);
        _cartPage = Math.Clamp(_cartPage, 0, pages - 1);
        int first = scroll ? 0 : _cartPage * AppSettings.CartCount;
        int end = scroll ? count : Math.Min(first + AppSettings.CartCount, count);
        CartPageControls.IsVisible = !scroll && pages > 1;
        PreviousCartPage.IsEnabled = _cartPage > 0;
        NextCartPage.IsEnabled = _cartPage + 1 < pages;
        CartPageText.Text = L.F("Page {0} of {1}", _cartPage + 1, pages);
        CartScroll.VerticalScrollBarVisibility = scroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Cartwall.Children.Clear();
        for (int i = 0; i < count; i++) ShowCart(i, prepare: false);
        for (int i = first; i < end; i++) Cartwall.Children.Add(_carts[i].Tile);
        ShowCartShortcuts();
        Dispatcher.UIThread.Post(() =>
        {
            LoadVisibleCarts();
            UpdateCarts();
            WarmCartShortcuts().Report();
        }, DispatcherPriority.Loaded);
    }

    bool CartIsVisible(CartSlot slot) => CartwallPanel.IsVisible && slot.Tile.Parent == Cartwall &&
        (!_settings.Screen.ScrollCartwall || slot.Tile.Bounds.Bottom > CartScroll.Offset.Y &&
            slot.Tile.Bounds.Top < CartScroll.Offset.Y + CartScroll.Viewport.Height);

    void LoadVisibleCarts()
    {
        foreach (var slot in _carts)
            if (CartIsVisible(slot) && slot.Audio == null && slot.Path is { } path)
                _ = ShowCartWaveform(slot, path);
    }

    async Task WarmCartShortcuts()
    {
        var page = _page;
        if (_engine == null || ReferenceEquals(page, _warmingCartwall)) return;
        _warmingCartwall = page;
        try
        {
            for (int i = 0; i < page.Carts.Count && ReferenceEquals(page, _page); i++)
            {
                var slot = _carts[i];
                if (slot.Audio == null && slot.Path is { } path)
                    await ShowCartWaveform(slot, path);
            }
        }
        finally
        {
            if (ReferenceEquals(page, _warmingCartwall)) _warmingCartwall = null;
        }
    }

    // ───────────────────────── Carts ─────────────────────────

    void FillCartMenu(ContextMenu menu, int index)
    {
        menu.Items.Clear();
        var assign = new MenuItem { Header = L.T("Assign file…") };
        assign.Click += (_, _) => AssignCart(index).Report();
        string wall = _page.Name;
        string? path = _page.Carts[index].Path;
        long station = CurrentStation.Id;
        var clear = new MenuItem { Header = L.T("Clear"), IsEnabled = path != null };
        clear.Click += (_, _) =>
        {
            if (CurrentStation.Id == station && path != null &&
                _settings.Cartwalls.FirstOrDefault(page => page.Name == wall && page.Carts.ElementAtOrDefault(index)?.Path == path) is { } current)
                SetCartFile(current, index, null).Report();
        };
        var marker = new MenuItem
        {
            Header = _page.Carts[index].Marker == null ? L.T("Add cart marker…") : L.T("Edit cart marker…"),
            IsEnabled = _page.Carts[index].Path != null,
        };
        marker.Click += (_, _) => EditCartMarker(index).Report();
        menu.Items.Add(assign);
        menu.Items.Add(marker);
        menu.Items.Add(CartAppearanceMenu(index, icon: true));
        menu.Items.Add(CartAppearanceMenu(index, icon: false));
        menu.Items.Add(clear);
    }

    MenuItem CartAppearanceMenu(int index, bool icon)
    {
        var page = _page;
        var cart = page.Carts[index];
        string? before = icon ? cart.Icon : cart.Color;
        var submenu = new MenuItem { Header = icon ? L.T("Icon") : L.T("Color") };
        var choices = icon ? CartLook.Icons.Select(i => (i.Name, i.Key)) : CartLook.Colors.Select(c => (c.Name, c.Hex));
        AddChoice(icon ? L.T("None") : L.T("Default"), null);
        foreach (var (name, value) in choices) AddChoice(L.T(name), value);
        if (!icon)
        {
            var custom = new MenuItem { Header = L.T("Custom color…") };
            custom.Click += async (_, _) =>
            {
                var editor = new ColorEditor(L.T("Color"), () => "#00000000", showLabel: false);
                editor.Show(before);
                var save = new Button { Content = L.T("Save"), IsDefault = true };
                save.Classes.Add("accent");
                var cancel = new Button { Content = L.T("Cancel"), IsCancel = true };
                var dialog = Dialogs.Create(this, L.T("Custom color…"), editor, Dialogs.Buttons(cancel, save));
                save.Click += (_, _) => { if (editor.IsValid) dialog.Close(true); };
                cancel.Click += (_, _) => dialog.Close(false);
                if (await dialog.ShowDialog<bool>(this)) await Save(editor.Value);
            };
            submenu.Items.Add(custom);
        }
        return submenu;

        Task Save(string? value) => SaveCartEdit(page, index, item => (icon ? item.Icon : item.Color) == before,
            item => { if (icon) item.Icon = value; else item.Color = value; },
            (store, fallback, by) => store.SetCartAppearance(page.Name, index, icon, before, value, fallback, by));

        void AddChoice(string name, string? value)
        {
            var choice = new MenuItem { Header = name, IsEnabled = value != before };
            if (value != null)
                choice.Icon = icon ? new PathIcon { Data = CartLook.Icon(value), Width = 14, Height = 14 }
                    : new Border { Background = CartLook.Brush(value), Width = 13, Height = 13, CornerRadius = new CornerRadius(2) };
            choice.Click += (_, _) => Save(value).Report();
            submenu.Items.Add(choice);
        }
    }

    async Task EditCartMarker(int index)
    {
        var page = _page;
        if (_locked || page.Carts[index].Path is not { } path) return;
        var before = page.Carts[index].Marker;
        long station = CurrentStation.Id;
        var label = await Dialogs.AskText(this, L.T("Cart marker"),
            L.T("Enter a label for this cart. Leave it empty to remove the marker."), before ?? "",
            text => text.Length > 80 ? L.T("Use 80 characters or fewer.") : null);
        if (label == null || station != CurrentStation.Id) return;
        if (_settings.Cartwalls.FirstOrDefault(p => p.Name == page.Name) is { } current)
            await SetCartMarker(current, index, path, before, label.Trim());
    }

    internal Task SetCartMarker(CartwallPage page, int index, string path, string? before, string label)
    {
        string? marker = label.Length == 0 ? null : label;
        if (marker == before) return Task.CompletedTask;
        return SaveCartEdit(page, index, cart => cart.Path == path && cart.Marker == before,
            cart => cart.Marker = marker,
            (store, fallback, by) => store.SetCartMarker(page.Name, index, path, before, marker, fallback, by));
    }

    async Task DropOnCart(int index, string[] paths)
    {
        var page = _page;
        var path = await Task.Run(() => paths.Where(p => AudioFiles.IsAudio(p) && SharedPaths.FileExists(p))
            .Select(SharedPaths.ToLibrary).FirstOrDefault());
        if (path == null)
        {
            DroppedFiles.Notify(this, L.T("No audio files were found in this drop."));
            return;
        }
        await SetCartFile(page, index, path);
    }

    internal Task SetCartFile(CartwallPage page, int index, string? path)
    {
        string? before = page.Carts[index].Path;
        if (path == before)
        {
            if (!_locked && path != null && ReferenceEquals(page, _page))
            {
                _engine?.InvalidateWaveform(path);
                _ = ShowCartWaveform(_carts[index], path);
            }
            return Task.CompletedTask;
        }
        return SaveCartEdit(page, index, cart => cart.Path == before, cart =>
        {
            cart.Path = path;
            cart.Marker = null;
        }, (store, fallback, by) => store.SetCartFile(page.Name, index, before, path, fallback, by), () =>
        {
            if (before != null && _cartPreviewKey == (page.Name, index, before)) StopCartCue();
            if (path == null && before != null) StopCart((page.Name, index, before));
            if (before != null) _engine?.InvalidateWaveform(before);
            if (path != null)
            {
                _engine?.InvalidateWaveform(path);
                _engine?.MeasureLoudness([path]);
            }
        });
    }

    async Task SaveCartEdit(CartwallPage page, int index, Func<CartItem, bool> matches, Action<CartItem> apply,
        Func<StationStore, StationSettings, string, bool> update, Action? afterSave = null)
    {
        if (_locked || !_settings.Cartwalls.Contains(page)) return;
        if (!matches(page.Carts[index]))
        {
            DroppedFiles.Notify(this, L.T("The cart changed meanwhile. Try again once it refreshes."));
            return;
        }
        var db = _library.Db;
        long station = CurrentStation.Id;
        if (db != null)
        {
            var store = new StationStore(db, station);
            var fallback = StationSettings.From(_settings).Clone();
            string by = _user?.Name ?? Environment.UserName;
            try
            {
                if (!await Task.Run(() => update(store, fallback, by)))
                {
                    DroppedFiles.Notify(this, L.T("The cart changed meanwhile. Try again once it refreshes."));
                    _nextStationCheck = DateTime.MinValue;
                    return;
                }
            }
            catch (Exception ex)
            {
                DroppedFiles.Notify(this, L.F("The cart could not be saved: {0}", ex.Message));
                return;
            }
        }
        if (station != CurrentStation.Id || !ReferenceEquals(db, _library.Db)) return;
        afterSave?.Invoke();
        // A pushed refresh can have arrived while the save was in flight.
        if (_settings.Cartwalls.FirstOrDefault(p => p.Name == page.Name) is { } current &&
            current.Carts.ElementAtOrDefault(index) is { } cart && matches(cart))
        {
            apply(cart);
            if (ReferenceEquals(current, _page)) ShowCart(index);
            _settings.Save();
        }
        _nextStationCheck = DateTime.MinValue;
        SyncStationSettings(DateTime.UtcNow);
    }

    /// <summary>Shows each cart's number and keyboard shortcut in its corner.</summary>
    void ShowCartShortcuts()
    {
        for (int i = 0; i < _carts.Count; i++)
            _carts[i].Number.Text = CartShortcut(i) is { Length: > 0 } key ? $"{i + 1} · {key}" : (i + 1).ToString();
    }

    async Task<CartAudio?> ReadCartAudio(PlayoutEngine engine, string path, CueThresholds thresholds)
    {
        await _cartDecoders.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await Task.Run(() => WaveformLoader.GetFileVersion(path)).ConfigureAwait(false) is not { } version) return null;
            var wave = await engine.LoadWaveformAsync(path).ConfigureAwait(false);
            if (wave == null) return null;
            var (start, end) = CueDetector.CartBounds(wave, thresholds);
            return new CartAudio(wave, start, end, version);
        }
        finally { _cartDecoders.Release(); }
    }

    async Task ShowCartWaveform(CartSlot slot, string? path, bool prepare = true)
    {
        slot.Path = path;
        slot.Audio = null;
        var thresholds = _settings.CueThresholds ?? new();
        slot.TrimThresholds = thresholds.SilenceThresholds();
        slot.Waveform.SetWave(ReadOnlyMemory<float>.Empty, ReadOnlyMemory<float>.Empty);
        if (!prepare || path == null || _engine is not { } engine) return;
        var load = slot.Audio = ReadCartAudio(engine, path, thresholds);
        try
        {
            if (await load is not { } audio || slot.Audio != load) return;
            int first = (int)Math.Round(audio.Start * audio.Wave.PointsPerSecond);
            int last = (int)Math.Round(audio.End * audio.Wave.PointsPerSecond);
            slot.Waveform.SetWave(audio.Wave.Peak.AsMemory(first, last - first), audio.Wave.Rms.AsMemory(first, last - first));
        }
        catch (Exception ex) { AppLog.Write($"Cart waveform: {ex.Message}"); }
    }

    string CartTime(int index) =>
        _carts.ElementAtOrDefault(index)?.Ready is { Length: > 0 } audio ? Format.Duration(Math.Ceiling(audio.Length)) : "";

    void ShowCart(int index, bool prepare = true)
    {
        var slot = _carts[index];
        var item = _page.Carts[index];
        slot.Name.Text = item.Path == null ? "" : Path.GetFileNameWithoutExtension(item.Path);
        slot.Marker.Text = item.Marker;
        slot.MarkerBadge.IsVisible = item.Path != null && !string.IsNullOrEmpty(item.Marker);
        slot.Tools.IsVisible = item.Path != null;
        slot.Icon.Data = CartLook.Icon(item.Icon);
        slot.Icon.IsVisible = slot.Icon.Data != null;
        slot.Color.Background = CartLook.Brush(item.Color);
        slot.Button.Classes.Set("empty", item.Path == null);
        slot.Button.Classes.Set("colored", item.Color != null);
        if (_cartPreviewKey is { } preview && preview.Page == _page.Name && preview.Index == index && preview.Path != item.Path)
            StopCartCue();
        if (slot.Path != item.Path) _ = ShowCartWaveform(slot, item.Path, prepare && CartIsVisible(slot));
    }

    async Task AssignCart(int index)
    {
        var page = _page;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.F("Assign cart {0}", index + 1),
            FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await SetCartFile(page, index, SharedPaths.ToLibrary(path));
    }

    void ToggleCart(int index)
    {
        if (_engine == null || (uint)index >= _page.Carts.Count || _page.Carts[index].Path is not { } path) return;
        var key = (_page.Name, index, path);
        if (_playingCarts.ContainsKey(key)) { StopCart(key); return; }
        if (!CartAudioIsCurrent(index, path)) return;

        var audio = _carts[index].Ready;
        // Cue Out is omitted when the waveform runs to the end of the file.
        double? end = audio is { } a && a.End < a.Wave.Duration ? a.End : null;
        if (_cartPreviewKey == key) StopCartCue();
        if (_engine.FireCart(path, audio?.Start ?? 0, end) is var h && h != 0)
        {
            _playingCarts[key] = h;
            bool onAir = LiveStudio;
            _cartsOnAir[h] = new CartRun(path, DateTime.UtcNow, onAir);
            if (onAir) _library.RecordPlay(path, "", Path.GetFileNameWithoutExtension(path), "cart");
            UpdateCarts();
        }
    }

    bool CartAudioIsCurrent(int index, string path)
    {
        var slot = _carts[index];
        if (slot.TrimThresholds != (_settings.CueThresholds ?? new()).SilenceThresholds())
        {
            _ = ShowCartWaveform(slot, path);
        }
        else if (slot.Ready is { } audio)
        {
            if (WaveformLoader.GetFileVersion(path) == audio.Version) return true;
            _ = ShowCartWaveform(slot, path);
        }
        else if (slot.Audio is not { IsCompleted: false })
        {
            _ = ShowCartWaveform(slot, path);
        }
        LastLog.Text = L.T("Preparing cart audio. Press the cart again when its waveform appears.");
        return false;
    }

    static void SetCartToolLabel(Button button, string label)
    {
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    void ToggleCartPause(int index)
    {
        if (_locked || _engine is not { } engine || _page.Carts[index].Path is not { } path ||
            !_playingCarts.TryGetValue((_page.Name, index, path), out int handle) ||
            !_cartsOnAir.TryGetValue(handle, out var cart)) return;
        bool pause = cart.PausedAt == null;
        if (!engine.SetCartPaused(handle, pause)) return;
        var now = DateTime.UtcNow;
        _cartsOnAir[handle] = cart.PausedAt is { } since
            ? cart with { PausedAt = null, PausedSeconds = cart.PausedSeconds + (now - since).TotalSeconds }
            : cart with { PausedAt = now };
        UpdateCarts();
    }

    void ToggleCartCue(int index)
    {
        if (_locked || _engine is not { } engine || _page.Carts[index].Path is not { } path) return;
        var key = (_page.Name, index, path);
        if (_playingCarts.ContainsKey(key) || _cartFadeUntil.ContainsKey(key)) return;
        bool wasPreviewing = _cartPreviewKey == key && _cartPreview?.IsPlaying == true;
        StopCartCue();
        if (!wasPreviewing)
        {
            if (!CartAudioIsCurrent(index, path)) return;
            try
            {
                _cartPreview = engine.OpenOffAirPreview(path);
                var audio = _carts[index].Ready;
                if (_cartPreview?.PlayFrom(audio?.Start ?? 0) == true)
                {
                    _cartPreviewKey = key;
                    _cartPreviewEnd = audio?.End;
                }
                else
                {
                    StopCartCue();
                    LastLog.Text = L.F("Could not preview cart: {0}", Path.GetFileName(path));
                }
            }
            catch (InvalidOperationException ex) { LastLog.Text = ex.Message; }
        }
        UpdateCarts();
    }

    void StopCartCue()
    {
        _cartPreview?.Dispose();
        _cartPreview = null;
        _cartPreviewKey = null;
        _cartPreviewEnd = null;
    }

    void StopCart((string Page, int Index, string Path) key)
    {
        if (!_playingCarts.Remove(key, out int handle)) return;
        if (_cartsOnAir.TryGetValue(handle, out var run) && run.PausedAt == null)
            _cartFadeUntil[key] = Environment.TickCount64 + PlayoutEngine.CartStopFadeMilliseconds;
        _engine?.StopCart(handle);
        LogCart(handle);
    }

    /// <summary>A cart finished or was stopped: into the as-run log, with how long it played.</summary>
    void LogCart(int handle)
    {
        if (!_cartsOnAir.Remove(handle, out var cart) || !cart.OnAir) return;
        double played = ((cart.PausedAt ?? DateTime.UtcNow) - cart.Started).TotalSeconds - cart.PausedSeconds;
        _asRun.Cart(cart.Path, cart.Started, Math.Max(0, played));
    }

    /// <summary>Closing: carts still playing go into the as-run log.</summary>
    void LogCartsOnAir()
    {
        StopCartCue();
        foreach (int handle in _cartsOnAir.Keys.ToList()) LogCart(handle);
    }

    void StartCartDisplay()
    {
        if (_engine == null) return;
        // Wake the UI independently of the deck waveform and its display timer. This also keeps the
        // meters updating through their release when Stop leaves nothing playing.
        _cartDisplayTimer = new Timer(_ =>
        {
            if (Interlocked.CompareExchange(ref _cartDisplayQueued, 1, 0) != 0) return;
            Dispatcher.UIThread.Post(UpdateCartDisplay, DispatcherPriority.Render);
        }, null, 0, 33);
    }

    void StopCartDisplay() => Interlocked.Exchange(ref _cartDisplayTimer, null)?.Dispose();

    void UpdateCartDisplay()
    {
        try
        {
            if (_cartDisplayTimer == null || _engine is not { } engine) return;
            Part("meters", () =>
            {
                var (left, right) = engine.OutputLevels();
                MeterL.Push(left);
                MeterR.Push(right);
            });
            Part("carts", UpdateCarts);
        }
        finally
        {
            // A busy UI gets the newest position and levels on its next update, without a backlog.
            Volatile.Write(ref _cartDisplayQueued, 0);
        }
    }

    void UpdateCarts()
    {
        long now = Environment.TickCount64;
        if (_cartFadeUntil.Count != 0)
            foreach (var key in _cartFadeUntil.Where(x => x.Value <= now).Select(x => x.Key).ToArray())
                _cartFadeUntil.Remove(key);
        if (_cartPreview is { } preview && (!preview.IsPlaying || _cartPreviewEnd is { } end && preview.Position >= end))
            StopCartCue();
        // Forget carts that have finished, on any cartwall.
        var progress = new Dictionary<(string, int, string), (double Left, double Played, bool Paused)>();
        foreach (var (key, handle) in _playingCarts.ToList())
        {
            if (_engine?.CartProgress(handle) is { } p)
                progress[key] = (p.Left, p.Played, _cartsOnAir.TryGetValue(handle, out var cart) && cart.PausedAt != null);
            else
            {
                _playingCarts.Remove(key);
                LogCart(handle);
            }
        }

        var trimThresholds = (_settings.CueThresholds ?? new()).SilenceThresholds();
        for (int i = 0; i < _page.Carts.Count; i++)
        {
            var slot = _carts[i];
            if (!CartIsVisible(slot)) continue;
            (double Left, double Played, bool Paused) p = default;
            bool playing = slot.Path is { } path && progress.TryGetValue((_page.Name, i, path), out p);
            if (!playing && slot.Path is { } idlePath && _cartPreviewKey != (_page.Name, i, idlePath) &&
                _engine != null && slot.TrimThresholds != trimThresholds)
                _ = ShowCartWaveform(slot, idlePath);
            slot.Button.Classes.Set("playing", playing && !p.Paused);
            slot.Button.Classes.Set("paused", p.Paused);
            bool ending = playing && !p.Paused && _settings.Screen.CartEndWarningSeconds > 0 &&
                p.Left <= _settings.Screen.CartEndWarningSeconds;
            slot.Button.Classes.Set("ending", ending);
            slot.Button.Classes.Set("end-flash", ending && (_settings.Screen.ReduceWaveformMotion || now / 500 % 2 == 0));
            slot.Pause.IsEnabled = playing;
            if (slot.Pause.Classes.Contains("active") != p.Paused)
            {
                slot.Pause.Classes.Set("active", p.Paused);
                slot.PauseIcon.Data = (Geometry)this.FindResource(p.Paused ? "IconPlay" : "IconPause")!;
                SetCartToolLabel(slot.Pause, p.Paused ? L.T("Resume cart") : L.T("Pause cart"));
            }
            slot.Cue.IsEnabled = slot.Path is { } source && _engine != null && !playing &&
                !_cartFadeUntil.ContainsKey((_page.Name, i, source)) && slot.Audio is not { IsCompleted: false };
            slot.Cue.Classes.Set("active", _cartPreviewKey is { } key && key.Page == _page.Name && key.Index == i);
            slot.Time.Text = playing ? Format.Countdown(Math.Ceiling(p.Left)) : CartTime(i);
            slot.Progress.Value = playing ? p.Played : 0;
        }
    }

    // ───────────────────────── Cartwalls ─────────────────────────

    void ShowCartwall(string name)
    {
        if (_page.Name != name) { StopCartCue(); _cartPage = 0; CartScroll.Offset = default; }
        _page = _settings.Cartwalls.First(c => c.Name == name);
        _settings.ActiveCartwall = name;
        ShowCartSlots();
        FillCartwallPicker();
        _settings.Save();
    }

    void FillCartwallPicker()
    {
        _fillingPicker = true;
        CartwallPicker.ItemsSource = _settings.Cartwalls.Select(c => c.Name).ToList();
        CartwallPicker.SelectedItem = _page.Name;
        _fillingPicker = false;
    }
}
