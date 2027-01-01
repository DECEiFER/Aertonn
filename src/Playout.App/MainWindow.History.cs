using Avalonia.Threading;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

public sealed record HistoryRow(string When, string Title, string Artist);

public partial class MainWindow
{
    DispatcherTimer? _historyRefresh;
    bool _readingHistory;
    HistoryRow[] _historyRows = [];

    void UpdateHistoryTab(bool show)
    {
        HistoryPanel.IsVisible = show && _settings.Screen.ShowHistoryTab;
        if (!HistoryPanel.IsVisible)
        {
            _historyRefresh?.Stop();
            return;
        }

        _historyRefresh ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background,
            (_, _) => ReadPlaylistHistory().Report());
        _historyRefresh.Start();
        ReadPlaylistHistory().Report();
    }

    async Task ReadPlaylistHistory()
    {
        if (_readingHistory || !HistoryPanel.IsVisible) return;
        var db = _library.Db;
        long station = CurrentStation.Id;
        int count = Math.Clamp(_settings.Screen.HistoryCount, 1, ScreenSettings.MaxHistoryCount);
        _readingHistory = true;
        try
        {
            if (db == null)
            {
                ShowPlaylistHistory([], L.T("The library can't be reached"));
                return;
            }

            var plays = await Task.Run(() => db.RecentPlaylistPlays(station, count));
            if (!HistoryPanel.IsVisible || !ReferenceEquals(db, _library.Db) || station != CurrentStation.Id) return;
            var formats = _settings.Screen.ClockFormats;
            var rows = plays.Select(play =>
            {
                var at = StationTime.FromUtc(play.At);
                return new HistoryRow(formats.ShortDate(at) + " " + formats.Time(at), play.Title, play.Artist);
            }).ToArray();
            ShowPlaylistHistory(rows, rows.Length == 0 ? L.T("No playlist items have aired yet.") : "");
        }
        catch (Exception)
        {
            if (HistoryPanel.IsVisible && ReferenceEquals(db, _library.Db) && station == CurrentStation.Id)
                ShowPlaylistHistory([], L.T("Can't read playlist history."));
        }
        finally
        {
            _readingHistory = false;
        }
    }

    void ShowPlaylistHistory(HistoryRow[] rows, string message)
    {
        if (!_historyRows.SequenceEqual(rows)) HistoryList.ItemsSource = _historyRows = rows;
        HistoryMessage.Text = message;
        HistoryMessage.IsVisible = message.Length > 0;
    }
}
