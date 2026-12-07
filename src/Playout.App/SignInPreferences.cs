using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Playout.Library;

namespace Playout.App;

/// <summary>Sign-in preferences for Broadcast on one library on this OS account.</summary>
internal sealed class SignInPreferences(LibrarySettings library, UserStore users, string? folder = null)
{
    internal sealed record Preference(long UserId, string Name, string? Token);

    readonly string _file = Path.Combine(folder ?? AertonnData.LocalFolder,
        $"broadcast-sign-in-{LibraryKey(library)}.json");

    internal List<SintonizaUser> Accounts(long station) =>
        users.All().Where(account => UserStore.CanSignInToBroadcast(account, station)).ToList();

    static string LibraryKey(LibrarySettings settings)
    {
        string key = settings.IsMySql ? $"mysql|{settings.Server.ToLowerInvariant()}|{settings.Port}|{settings.Database}"
            : "sqlite|" + Path.GetFullPath(settings.SqliteFile);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    internal Preference? Read()
    {
        try
        {
            if (!File.Exists(_file)) return null;
            return JsonSerializer.Deserialize<Preference>(File.ReadAllText(_file)) is { UserId: > 0 } saved ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Write($"Broadcast sign-in preferences couldn't be read: {ex.Message}");
            return null;
        }
    }

    internal SintonizaUser? TrySignIn(Preference? saved, long station)
    {
        if (saved?.Token == null) return null;
        var user = saved.Token.Length == 64 ? users.LogInToBroadcast(saved.UserId, saved.Token, station) : null;
        if (user == null)
        {
            try { Write(saved with { Token = null }); }
            finally { Revoke(saved); }
        }
        return user;
    }

    internal bool Save(SintonizaUser? account, bool automatic, string? password, long station)
    {
        var before = Read();
        string? token = null;
        if (automatic && account != null)
        {
            token = account.Id == before?.UserId && password == null ? before?.Token
                : users.CreateBroadcastLogin(account.Id, password ?? "", station);
            if (token == null) return false;
        }
        var after = account == null ? null : new Preference(account.Id, account.Name, token);
        if (after == before) return true;
        try { Write(after); }
        catch
        {
            if (token != null && token != before?.Token) Revoke(after);
            throw;
        }
        if (before?.Token != after?.Token) Revoke(before);
        return true;
    }

    internal void OnLogOut()
    {
        if (Read() is not { Token: not null } before) return;
        try { Write(before with { Token = null }); }
        finally { Revoke(before); }
    }

    void Revoke(Preference? saved)
    {
        if (saved?.Token == null) return;
        try { users.RevokeBroadcastLogin(saved.UserId, saved.Token); }
        catch (Exception ex) { AppLog.Write($"Broadcast sign-in credential couldn't be revoked: {ex.Message}"); }
    }

    void Write(Preference? saved)
    {
        if (saved == null)
        {
            File.Delete(_file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, saved);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
