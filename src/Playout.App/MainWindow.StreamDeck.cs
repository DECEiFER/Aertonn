using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    const string StreamDeckPipe = "Aertonn.StreamDeck";
    CancellationTokenSource? _streamDeck;
    Task _streamDeckWorker = Task.CompletedTask;

    void ApplyStreamDeck()
    {
        if (!OperatingSystem.IsWindows() || !_settings.StreamDeckEnabled)
        {
            StopStreamDeck();
            return;
        }
        if (_streamDeck != null) return;
        var source = new CancellationTokenSource();
        _streamDeck = source;
        var token = source.Token;
        var previous = _streamDeckWorker;
        _streamDeckWorker = Task.Run(async () =>
        {
            await previous;
            await ServeStreamDeck(token);
        });
    }

    void StopStreamDeck()
    {
        if (_streamDeck is not { } source) return;
        _streamDeck = null;
        source.Cancel();
        source.Dispose();
    }

    async Task ServeStreamDeck(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(StreamDeckPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    if (await ReadStreamDeckCommand(pipe, deadline.Token) is not { } request) continue;
                    var result = await Dispatcher.UIThread.InvokeAsync(() => StreamDeckCommand(request), DispatcherPriority.Normal, deadline.Token);
                    await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(result), deadline.Token);
                    await pipe.WriteAsync("\n"u8.ToArray(), deadline.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
                {
                    // Closing a key or the plug-in can disconnect it mid-request.
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write(L.F("Stream Deck connection failed: {0}", ex.Message));
        }
    }

    static async Task<JsonObject?> ReadStreamDeckCommand(Stream input, CancellationToken stop)
    {
        using var reader = new StreamReader(input, Encoding.UTF8, leaveOpen: true);
        var buffer = new char[256];
        int used = 0;
        while (used < buffer.Length)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(used), stop);
            if (count == 0) return null;
            int newline = Array.IndexOf(buffer, '\n', used, count);
            if (newline >= 0) return JsonNode.Parse(new string(buffer, 0, newline)) as JsonObject;
            used += count;
        }
        return null;
    }

    object StreamDeckCommand(JsonObject request)
    {
        if (!_settings.StreamDeckEnabled) return new { ok = false };
        if (request["cmd"] is not JsonValue value || !value.TryGetValue<string>(out var command)) return new { ok = false };
        if (command == "state")
        {
            var status = _engine?.GetStatus() ?? default;
            return new
            {
                ok = _engine != null && !_locked && !_editorOpen,
                state = status.State.ToString().ToLowerInvariant(),
                mode = (_engine?.Mode ?? _settings.Mode).ToString(),
                deckMode = _settings.DeckMode,
                decks = _settings.DeckMode && _engine is { } decksEngine
                    ? Enumerable.Range(0, DeckOutputs.Count).Select(deck =>
                        (decksEngine.GetDeckStatus(deck)?.State ?? PlayerState.Stopped).ToString().ToLowerInvariant()).ToArray()
                    : null,
                carts = _page.Carts.Select((cart, index) => new
                {
                    loaded = cart.Path != null,
                    playing = cart.Path is { } path && _playingCarts.ContainsKey((_page.Name, index, path)),
                }).ToList(),
            };
        }
        if (_locked || _editorOpen || _engine is not { } engine) return new { ok = false };
        if (command == "deck")
        {
            if (!_settings.DeckMode || engine.Standby ||
                request["deck"] is not JsonValue target || !target.TryGetValue<int>(out int deck) ||
                deck is < 1 or > DeckOutputs.Count ||
                request["action"] is not JsonValue action || !action.TryGetValue<string>(out var name))
                return new { ok = false };

            DeckCommand? transport = name switch
            {
                "play" => DeckCommand.Play,
                "pause" => DeckCommand.TogglePause,
                "next" => DeckCommand.Next,
                "stop" => DeckCommand.Stop,
                _ => null,
            };
            if (transport is not { } deckCommand ||
                (AdvertOnAir(engine.GetStatus()) &&
                    (deckCommand == DeckCommand.Play || engine.GetDeckStatus(deck - 1) is { IsCurrent: true })))
                return new { ok = false };

            engine.ControlDeck(deck - 1, deckCommand);
            string deckName = L.F("Deck {0}", (char)('A' + deck - 1));
            AppLog.Write($"Stream Deck: {name}, {deckName}");
            return new { ok = true };
        }
        if (command == "play" && engine.State == PlayerState.Playing) return new { ok = true };
        if (command is "play" or "pause" or "next" or "stop" or "mode")
            return CommandNow(new JsonObject { ["cmd"] = command });
        if (command == "cart" && request["index"] is JsonValue slot && slot.TryGetValue<int>(out int index) &&
            (uint)index < (uint)_page.Carts.Count && _page.Carts[index].Path != null)
            return CommandNow(new JsonObject { ["cmd"] = command, ["index"] = index });
        return new { ok = false };
    }
}
