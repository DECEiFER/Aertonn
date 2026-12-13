using System.Security.Cryptography;
using System.Text;
using Dapper;

namespace Playout.Library;

/// <summary>What a user may do (kept as these keys in users.permissions).</summary>
public static class Permission
{
    /// <summary>The on-air program: playing, the playlist, the cartwall, the microphone.</summary>
    public const string OnAir = "onair";
    /// <summary>Songs, categories, importing music.</summary>
    public const string Library = "library";
    /// <summary>Hour templates, daily playlists (changing them), events.</summary>
    public const string Programming = "programming";
    /// <summary>Recording voice tracks (and seeing the daily playlists).</summary>
    public const string Voice = "voice";
    /// <summary>Ad breaks, clients and campaigns.</summary>
    public const string Traffic = "traffic";
    /// <summary>The station's settings and cartwalls.</summary>
    public const string Station = "station";
    /// <summary>Adding and changing users.</summary>
    public const string Users = "users";
    /// <summary>A playout's own settings (sound cards, database, keys…).</summary>
    public const string Computer = "computer";
    /// <summary>The web remote.</summary>
    public const string Remote = "remote";
    /// <summary>Starting and stopping the internet stream by hand (it still starts by itself when set to).</summary>
    public const string Stream = "stream";

    public static readonly string[] All = [OnAir, Library, Programming, Voice, Traffic, Station, Users, Computer, Remote, Stream];
    /// <summary>What dj gets the first time: a presenter.</summary>
    public static readonly string[] Presenter = [OnAir, Voice, Remote];
}

/// <summary>A user (the password is only ever kept as a hash).</summary>
public sealed class SintonizaUser
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public HashSet<string> Permissions { get; set; } = new();
    public bool Enabled { get; set; } = true;
    public DateTime? LastLogin { get; set; }

    public bool Can(string permission) => Permissions.Contains(permission);

    /// <summary>The stations it may work on (their ids); empty: every station of the library.</summary>
    public HashSet<long> Stations { get; set; } = new();

    /// <summary>Whether it may work on <paramref name="station"/> (log in to a program working for it).</summary>
    public bool MayUse(long station) => Stations.Count == 0 || Stations.Contains(station);
}

/// <summary>
/// The station's users, in the library database: checked by Aertonn Production, Aertonn Import, the playout's Settings
/// and the web remote. Passwords are salted PBKDF2-SHA256 hashes.
/// </summary>
public sealed class UserStore(LibraryDb db)
{
    const int Iterations = 100_000;

    public LibraryDb Db => db;

    public bool RequiresSignIn()
    {
        using var c = db.Connect();
        return c.ExecuteScalar<int?>("SELECT require_sign_in FROM library_access WHERE id = 1") != 0;
    }

    static bool ManagesLibrary(SintonizaUser user) =>
        user.Enabled && user.Stations.Count == 0 && user.Can(Permission.Users);

    /// <summary>Changes authentication for the library, including all of its stations.</summary>
    public bool SetSignInRequired(bool required, long? actorId)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        var current = c.ExecuteScalar<int?>("SELECT require_sign_in FROM library_access WHERE id = 1" + db.ForUpdate, transaction: tx);
        if (current == null) return false;
        if ((current != 0) != required)
        {
            var admins = c.Query<Row>($"SELECT {Columns} FROM users WHERE enabled = 1" + db.ForUpdate, transaction: tx)
                .Select(From).Where(ManagesLibrary).ToList();
            if (required ? admins.Count == 0 : !admins.Any(u => u.Id == actorId)) return false;
            c.Execute("UPDATE library_access SET require_sign_in = @value WHERE id = 1", new { value = required ? 1 : 0 }, tx);
        }
        tx.Commit();
        return true;
    }

    sealed class Row
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public string Permissions { get; set; } = "";
        public long Enabled { get; set; }
        public string? LastLogin { get; set; }
        public string Stations { get; set; } = "";
    }

    static SintonizaUser From(Row r) => new()
    {
        Id = r.Id, Name = r.Name, Enabled = r.Enabled != 0,
        Permissions = r.Permissions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(),
        LastLogin = DateTime.TryParse(r.LastLogin, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null,
        Stations = (r.Stations ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => long.TryParse(x, out var id) ? id : 0).Where(id => id > 0).ToHashSet(),
    };

    const string Columns = "id AS Id, name AS Name, password_hash AS PasswordHash, permissions AS Permissions, enabled AS Enabled, last_login AS LastLogin, stations AS Stations";

    public List<SintonizaUser> All()
    {
        using var c = db.Connect();
        return c.Query<Row>($"SELECT {Columns} FROM users ORDER BY name").Select(From).ToList();
    }

    /// <summary>The first time: admin (password admin, everything) and dj (password dj, a presenter).</summary>
    public void EnsureDefaults()
    {
        using var c = db.Connect();
        if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM users") > 0) return;
        Add(c, "admin", "admin", Permission.All);
        Add(c, "dj", "dj", Permission.Presenter);
    }

    static void Add(System.Data.Common.DbConnection c, string name, string password, IEnumerable<string> permissions) =>
        c.Execute("INSERT INTO users (name, password_hash, permissions, enabled, created_at) VALUES (@name, @hash, @permissions, 1, @now)",
            new { name, hash = Hash(password), permissions = string.Join(',', permissions), now = LibraryDb.Now() });

    /// <summary>The user, if the name and password are right and it may log in; its last login is noted.</summary>
    public SintonizaUser? LogIn(string name, string password)
    {
        using var c = db.Connect();
        var row = c.QueryFirstOrDefault<Row>($"SELECT {Columns} FROM users WHERE LOWER(name) = LOWER(@name)", new { name = name.Trim() });
        if (row == null || row.Enabled == 0 || !Verify(password, row.PasswordHash)) return null;
        c.Execute("UPDATE users SET last_login = @now WHERE id = @Id", new { now = LibraryDb.Now(), row.Id });
        return From(row);
    }

    public static bool CanSignInToBroadcast(SintonizaUser user, long station) =>
        user.Enabled && user.MayUse(station) && user.Can(Permission.OnAir);

    /// <summary>Issues an app-specific sign-in credential after verifying the account's password.</summary>
    public string? CreateBroadcastLogin(long id, string password, long station)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        var row = c.QueryFirstOrDefault<Row>($"SELECT {Columns} FROM users WHERE id = @id" + db.ForUpdate, new { id }, tx);
        if (row == null || !CanSignInToBroadcast(From(row), station) || !Verify(password, row.PasswordHash)) return null;
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        c.Execute("INSERT INTO pro_login_tokens (digest, user_id) VALUES (@digest, @id)",
            new { digest = BroadcastLoginDigest(token, row.PasswordHash), id }, tx);
        tx.Commit();
        return token;
    }

    /// <summary>Signs in with a device token and the account's current station access and permissions.</summary>
    public SintonizaUser? LogInToBroadcast(long id, string token, long station)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        var row = c.QueryFirstOrDefault<Row>($"SELECT {Columns} FROM users WHERE id = @id" + db.ForUpdate, new { id }, tx);
        if (row == null) return null;
        var user = From(row);
        if (!CanSignInToBroadcast(user, station) || c.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM pro_login_tokens WHERE digest = @digest AND user_id = @id",
            new { digest = BroadcastLoginDigest(token, row.PasswordHash), id }, tx) == 0) return null;
        c.Execute("UPDATE users SET last_login = @now WHERE id = @id", new { now = LibraryDb.Now(), id }, tx);
        tx.Commit();
        return user;
    }

    public void RevokeBroadcastLogin(long id, string token)
    {
        using var c = db.Connect();
        var hash = c.ExecuteScalar<string?>("SELECT password_hash FROM users WHERE id = @id", new { id });
        if (hash != null) c.Execute("DELETE FROM pro_login_tokens WHERE digest = @digest AND user_id = @id",
            new { digest = BroadcastLoginDigest(token, hash), id });
    }

    // Keep Broadcast's token domain so credentials issued by older versions of Production cannot be used here.
    static string BroadcastLoginDigest(string token, string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"broadcast:{token}:{passwordHash}")));

    /// <summary>Users still with their first password (admin/admin, dj/dj): worth changing.</summary>
    public List<string> WithDefaultPasswords()
    {
        using var c = db.Connect();
        return c.Query<Row>($"SELECT {Columns} FROM users WHERE name IN ('admin', 'dj') AND enabled = 1").Where(r => Verify(r.Name, r.PasswordHash)).Select(r => r.Name).ToList();
    }

    /// <summary>Adds or changes a user; <paramref name="password"/> null keeps the one it has. Returns its id.</summary>
    public long Save(SintonizaUser user, string? password)
    {
        if (string.IsNullOrWhiteSpace(user.Name)) throw new InvalidOperationException("A user needs a name.");
        using var c = db.Connect();
        string permissions = string.Join(',', user.Permissions.Where(Permission.All.Contains));
        string stations = string.Join(',', user.Stations.Order());
        if (user.Id == 0)
        {
            if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("A new user needs a password.");
            Add(c, user.Name.Trim(), password, user.Permissions);
            long id = c.ExecuteScalar<long>("SELECT id FROM users WHERE name = @name", new { name = user.Name.Trim() });
            c.Execute("UPDATE users SET stations = @stations WHERE id = @id", new { stations, id });
            return id;
        }
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE users SET name = @name, permissions = @permissions, enabled = @enabled, stations = @stations WHERE id = @Id",
            new { name = user.Name.Trim(), permissions, enabled = user.Enabled ? 1 : 0, stations, user.Id }, tx);
        if (!string.IsNullOrEmpty(password)) c.Execute("UPDATE users SET password_hash = @hash WHERE id = @Id", new { hash = Hash(password), user.Id }, tx);
        if (!user.Enabled || !string.IsNullOrEmpty(password))
            c.Execute("DELETE FROM pro_login_tokens WHERE user_id = @Id", new { user.Id }, tx);
        tx.Commit();
        return user.Id;
    }

    public void Delete(long id)
    {
        using var c = db.Connect();
        c.Execute("DELETE FROM users WHERE id = @id", new { id });
    }

    /// <summary>"iterations$salt$hash" (base64).</summary>
    public static string Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int iterations)) return false;
        try
        {
            byte[] salt = Convert.FromBase64String(parts[1]), expected = Convert.FromBase64String(parts[2]);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(hash, expected);
        }
        catch (FormatException) { return false; }
    }
}
