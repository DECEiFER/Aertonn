using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Dapper;

namespace Playout.Library;

/// <summary>
/// A studio subscribes through the shared library; changes are signalled directly from Pro over UDP.
/// A notification only prompts a read of the saved settings from the library.
/// </summary>
public sealed class StationChangeFeed : IDisposable
{
    const int TokenLength = 32;
    readonly UdpClient _socket;
    readonly byte[] _token = RandomNumberGenerator.GetBytes(TokenLength);
    readonly LibraryDb _db;
    readonly long _station;
    long _renewAfter;

    public StationChangeFeed(LibraryDb db, long station, Action changed)
    {
        _db = db;
        _station = station;
        // An SQLite library is local. For a shared library, listen on the station's network.
        _socket = new UdpClient(new IPEndPoint(db.IsMySql ? IPAddress.Any : IPAddress.Loopback, 0));
        _ = Receive(changed);
    }

    /// <summary>Advertises the listening socket. Call from the station settings recovery check.</summary>
    public void Renew()
    {
        long now = Environment.TickCount64;
        if (now < _renewAfter || _socket.Client?.LocalEndPoint is not IPEndPoint endpoint) return;
        _renewAfter = now + 30_000;

        var addresses = _db.IsMySql
            ? NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Distinct().DefaultIfEmpty(IPAddress.Loopback)
            : new[] { IPAddress.Loopback };
        using var c = _db.ConnectStudios();
        // Use the database clock for both the lease and the publisher's expiry check.
        string until = _db.IsMySql ? "DATE_FORMAT(UTC_TIMESTAMP() + INTERVAL 2 MINUTE, '%Y-%m-%dT%H:%i:%sZ')"
            : "strftime('%Y-%m-%dT%H:%M:%SZ', 'now', '+2 minutes')";
        c.Execute(_db.IsMySql
            ? $"""
              INSERT INTO station_change_subscriptions (station_id, token, addresses, port, expires_at)
              VALUES (@station, @token, @addresses, @port, {until})
              ON DUPLICATE KEY UPDATE addresses = VALUES(addresses), expires_at = VALUES(expires_at)
              """
            : $"""
              INSERT INTO station_change_subscriptions (station_id, token, addresses, port, expires_at)
              VALUES (@station, @token, @addresses, @port, {until})
              ON CONFLICT (station_id, token) DO UPDATE SET addresses = excluded.addresses, expires_at = excluded.expires_at
              """,
            new { station = _station, token = Convert.ToHexString(_token), addresses = string.Join(",", addresses), port = endpoint.Port });
        c.Execute("DELETE FROM station_change_subscriptions WHERE station_id = @station AND expires_at <= " + Clock(_db), new { station = _station });
    }

    /// <summary>Signals the currently subscribed studios after a station settings save commits.</summary>
    public static async Task Publish(LibraryDb db, long station)
    {
        List<(string Addresses, int Port, string Token)> studios;
        using (var c = db.ConnectStudios())
            studios = c.Query<(string, int, string)>(
                "SELECT addresses, port, token FROM station_change_subscriptions WHERE station_id = @station AND expires_at > " + Clock(db),
                new { station }).AsList();
        if (studios.Count == 0) return;

        using var sender = new UdpClient(AddressFamily.InterNetwork);
        var token = new byte[TokenLength];
        foreach (var (addresses, port, hex) in studios)
        {
            if (port is < 1 or > 65535 ||
                Convert.FromHexString(hex, token, out int consumed, out int written) != System.Buffers.OperationStatus.Done ||
                consumed != hex.Length || written != TokenLength) continue;
            foreach (string address in addresses.Split(','))
            {
                if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) continue;
                try { await sender.SendAsync(token, new IPEndPoint(ip, port)).ConfigureAwait(false); }
                catch (SocketException) { /* Another address may be reachable. */ }
            }
        }
    }

    async Task Receive(Action changed)
    {
        try
        {
            while (true)
            {
                var notice = await _socket.ReceiveAsync().ConfigureAwait(false);
                if (CryptographicOperations.FixedTimeEquals(notice.Buffer, _token)) changed();
            }
        }
        catch (ObjectDisposedException) { }
        catch (SocketException) { /* The station settings recovery check keeps running. */ }
    }

    static string Clock(LibraryDb db) =>
        db.IsMySql ? "DATE_FORMAT(UTC_TIMESTAMP(), '%Y-%m-%dT%H:%i:%sZ')" : "strftime('%Y-%m-%dT%H:%M:%SZ', 'now')";

    public void Dispose() => _socket.Dispose();
}
