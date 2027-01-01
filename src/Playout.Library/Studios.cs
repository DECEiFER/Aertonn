using Dapper;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;

namespace Playout.Library;

/// <summary>A computer running Aertonn Broadcast for a station: when it was last seen (UTC, the database's clock) and whether it is on air.</summary>
/// <param name="Streaming">It is streaming (or trying to): a standby computer going on air in its place streams too. Null:
/// not known (it is starting, or an older version).</param>
/// <param name="Warnings">What is risky in its setup ("on Wi-Fi", "on battery"…), a line each; empty when nothing is.</param>
public sealed record Studio(string Computer, DateTime SeenAt, bool OnAir, DateTime? Since, string Playing, string Version, bool? Streaming = null, string Warnings = "");

/// <summary>The studios of a station, and the database's time when they were read (to tell how long ago each was seen).</summary>
public sealed record StudioList(List<Studio> Studios, DateTime Now, bool AudioDrained = false)
{
    public Studio? OnAir => Studios.FirstOrDefault(s => s.OnAir);

    /// <summary>How long ago a studio was last seen.</summary>
    public TimeSpan Silent(Studio s) => Now - s.SeenAt;
}

/// <summary>One cooperating Broadcast process can hold a station's live audio lock.</summary>
public sealed class StudioAudioLock(DbConnection connection, string name, long station) : IDisposable
{
    public bool Held() => connection.ExecuteScalar<int?>("SELECT IS_USED_LOCK(@name) = CONNECTION_ID()", new { name }) == 1;

    /// <summary>A previous owner enabled its output and left without confirming that it drained.</summary>
    public bool NeedsDrain() => connection.ExecuteScalar<int?>("""
        SELECT COALESCE((SELECT needs_drain FROM studio_audio_guard WHERE station_id = @station), 0)
        WHERE IS_USED_LOCK(@name) = CONNECTION_ID()
        """, new { name, station }) != 0;

    /// <summary>The owning connection is the only one that can arm the guard or acknowledge a clean release.</summary>
    public bool SetNeedsDrain(bool value)
    {
        connection.Execute("""
            INSERT INTO studio_audio_guard (station_id, needs_drain)
            SELECT @station, @needsDrain WHERE IS_USED_LOCK(@name) = CONNECTION_ID()
            ON DUPLICATE KEY UPDATE needs_drain = VALUES(needs_drain)
            """, new { name, station, needsDrain = value ? 1 : 0 });
        return Held();
    }

    public void Dispose()
    {
        try { connection.ExecuteScalar<int?>("SELECT RELEASE_LOCK(@name)", new { name }); }
        finally { connection.Dispose(); }
    }
}

public sealed partial class LibraryDb
{
    public StudioAudioLock? TryLockStudioAudio(long station)
    {
        var connection = ConnectStudios();
        try
        {
            string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"Aertonn:{connection.Database}:{station}")));
            // A disconnected holder stops checking this separate session. Bound how long the server keeps its lock.
            connection.Execute("SET SESSION wait_timeout = 7");
            if (connection.ExecuteScalar<int?>("SELECT GET_LOCK(@name, 0)", new { name }) == 1)
                return new StudioAudioLock(connection, name, station);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        connection.Dispose();
        return null;
    }

    public void ReleaseOnAir(long station, string computer)
    {
        using var c = ConnectStudios();
        c.Execute("UPDATE studios SET on_air = 0, since = NULL, playing = '', streaming = 0 WHERE station_id = @station AND computer = @computer",
            new { station, computer });
    }
    /// <summary>
    /// This studio is running (every few seconds): its row is written with the database's time, what it is playing and
    /// its version. Studios not seen for 30 days are taken out.
    /// </summary>
    public void StudioSeen(long station, string computer, string playing, string version, bool? streaming = null, string warnings = "")
    {
        using var c = ConnectStudios();
        c.Execute(_mySql
            ? $"""
              INSERT INTO studios (station_id, computer, seen_at, playing, version, streaming, warnings) VALUES (@station, @computer, {NowSql}, @playing, @version, @streaming, @warnings)
              ON DUPLICATE KEY UPDATE seen_at = VALUES(seen_at), playing = VALUES(playing), version = VALUES(version), streaming = VALUES(streaming), warnings = VALUES(warnings)
              """
            : $"""
              INSERT INTO studios (station_id, computer, seen_at, playing, version, streaming, warnings) VALUES (@station, @computer, {NowSql}, @playing, @version, @streaming, @warnings)
              ON CONFLICT(station_id, computer) DO UPDATE SET seen_at = excluded.seen_at, playing = excluded.playing, version = excluded.version, streaming = excluded.streaming, warnings = excluded.warnings
              """,
            new { station, computer, playing = Clip(playing, 500), version = Clip(version, 40), streaming = streaming is { } on ? on ? 1 : 0 : (int?)null, warnings = Clip(warnings, 1000) });
        c.Execute("DELETE FROM studios WHERE station_id = @station AND on_air = 0 AND seen_at < @old",
            new { station, old = Time(DateTime.UtcNow.AddDays(-30)) });
    }

    public StudioList Studios(long station)
    {
        using var c = ConnectStudios();
        string now = c.ExecuteScalar<string>($"SELECT {NowSql}")!;
        var rows = c.Query<(string Computer, string SeenAt, long OnAir, string? Since, string Playing, string Version, long? Streaming, string? Warnings)>(
                "SELECT computer, seen_at, on_air, since, playing, version, streaming, warnings FROM studios WHERE station_id = @station ORDER BY computer", new { station })
            .Select(r => new Studio(r.Computer, ParseTime(r.SeenAt), r.OnAir != 0, r.Since == null ? null : ParseTime(r.Since), r.Playing, r.Version,
                r.Streaming is { } on ? on != 0 : null, r.Warnings ?? ""))
            .ToList();
        // A selected studio can retain ownership for a normal restart even after it has drained its audio.
        bool drained = _mySql && c.ExecuteScalar<int?>(
            "SELECT needs_drain FROM studio_audio_guard WHERE station_id = @station", new { station }) != 1;
        return new StudioList(rows, ParseTime(now), drained);
    }

    /// <summary>
    /// Puts this studio on air (and every other one standby), all in one go so two studios never both win. With
    /// <paramref name="unlessAnswering"/>: only when no studio is on air, or the one on air hasn't been seen for that
    /// long (it stopped answering). True: this studio is on air now.
    /// </summary>
    public bool TakeOnAir(long station, string computer, TimeSpan? unlessAnswering = null, string? expectedOwner = null)
    {
        using var c = ConnectStudios();
        using var tx = c.BeginTransaction();
        if (_mySql) c.QuerySingle<long>(LockStationSql, new { station }, tx);
        // MySQL: the station's rows are locked until the end, so another studio taking over at the same moment waits
        // and then finds this one on air. SQLite: one writer at a time anyway.
        string now = c.ExecuteScalar<string>($"SELECT {NowSql}", transaction: tx)!;
        var onAir = c.Query<(string Computer, string SeenAt, long OnAir)>(
                $"SELECT computer, seen_at, on_air FROM studios WHERE station_id = @station{(_mySql ? " FOR UPDATE" : "")}", new { station }, tx)
            .Where(r => r.OnAir != 0).Select(r => ((string Computer, string SeenAt)?)(r.Computer, r.SeenAt)).FirstOrDefault();
        if (expectedOwner != null && onAir?.Computer != expectedOwner) return false;
        if (onAir is { } current && current.Computer == computer)
        {
            // Still on air: seen now, so another studio doesn't take over a moment later.
            c.Execute("UPDATE studios SET seen_at = @now WHERE station_id = @station AND computer = @computer", new { station, computer, now }, tx);
            tx.Commit();
            return true;
        }
        if (unlessAnswering is { } wait && onAir is { } other && ParseTime(now) - ParseTime(other.SeenAt) < wait)
        {
            tx.Commit();
            return false;
        }
        c.Execute(_mySql
            ? "INSERT INTO studios (station_id, computer, seen_at) VALUES (@station, @computer, @now) ON DUPLICATE KEY UPDATE seen_at = VALUES(seen_at)"
            : "INSERT INTO studios (station_id, computer, seen_at) VALUES (@station, @computer, @now) ON CONFLICT(station_id, computer) DO UPDATE SET seen_at = excluded.seen_at",
            new { station, computer, now }, tx);
        c.Execute("UPDATE studios SET on_air = 0, since = NULL WHERE station_id = @station AND computer <> @computer", new { station, computer }, tx);
        c.Execute("UPDATE studios SET on_air = 1, since = @now WHERE station_id = @station AND computer = @computer", new { station, computer, now }, tx);
        tx.Commit();
        return true;
    }

    const string LockStationSql = "SELECT id FROM stations WHERE id = @station FOR UPDATE";

    /// <summary>Keeps metadata delivery and changes of on-air ownership in order across studios.</summary>
    public async Task<bool> SendAsOnAirStudio(long station, string computer, Func<Task> send, CancellationToken cancel)
    {
        await using var c = ConnectStudios();
        await using var tx = await c.BeginTransactionAsync(cancel);
        await c.QuerySingleAsync<long>(new CommandDefinition(LockStationSql, new { station }, tx, cancellationToken: cancel));
        var owner = await c.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT computer FROM studios WHERE station_id = @station AND on_air = 1",
            new { station }, tx, cancellationToken: cancel));
        if (owner != computer) return false;
        await send();
        await tx.CommitAsync(cancel);
        return true;
    }

    /// <summary>Text cut to a column's length (MySQL refuses the whole write when one value is too long).</summary>
    public static string Clip(string? text, int max) => text == null ? "" : text.Length <= max ? text : text[..max];
}
