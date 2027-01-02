using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Playout.Engine;

namespace Playout.Library;

public sealed class LibraryCategory
{
    public long Id { get; set; }
    /// <summary>The category this one is under (Music for Music › 80s); null at the top.</summary>
    public long? ParentId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>music | jingle | commercial | other</summary>
    public string Kind { get; set; } = "music";
    public string? Color { get; set; }
    public int SortOrder { get; set; }
    /// <summary>One of the eight fixed top-level categories (<see cref="FixedCategories"/>): it can't be deleted, renamed or moved.</summary>
    public string? Role { get; set; }
    public bool IsFixed => Role != null;
    /// <summary>ERC defaults for its songs (and the categories under it); null: as the category above says.</summary>
    public bool? ErcPortuguese { get; set; }
    public string? ErcLanguage { get; set; }
    public string? ErcNationality { get; set; }
}

public sealed class LibraryTrack
{
    public long Id { get; set; }
    public string Path { get; set; } = "";
    public long FileSize { get; set; }
    public string? FileModified { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int? Year { get; set; }
    public string? Isrc { get; set; }
    public double Duration { get; set; }
    public double? CueIn { get; set; }
    public double? Ramp1 { get; set; }
    public TrackKind? TypeOverride { get; set; }
    public TrackKind FileType => TypeOverride is { } type && TrackClassifier.IsFileType(type) ? type : TrackClassifier.Classify(Path);
    /// <summary>The song's own category.</summary>
    public long? CategoryId { get; set; }
    /// <summary>The other categories it is in too (track_categories); filled by <see cref="LibraryDb.Search"/>.</summary>
    public List<long> AlsoIn { get; set; } = new();
    /// <summary>1 slow … 5 fast; null: not set.</summary>
    public int? Tempo { get; set; }
    /// <summary>1 calm … 5 lively; null: not set.</summary>
    public int? Energy { get; set; }
    public string? Voice { get; set; }
    public string? Language { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Missing { get; set; }
    /// <summary>Plays as usual, but the website and the now-playing files keep showing what was there before it.</summary>
    public bool NotForWeb { get; set; }
    /// <summary>ERC: Portuguese music (null: as its categories say).</summary>
    public bool? ErcPortuguese { get; set; }
    /// <summary>ERC: the performer's country, as the ERC's code (null: as its categories say).</summary>
    public string? ErcNationality { get; set; }
    /// <summary>ERC: first edition, yyyy-mm-dd, yyyy-mm or yyyy (null: the year tag).</summary>
    public string? ErcRelease { get; set; }

    public string? PlayFrom { get; set; }
    public string? PlayUntil { get; set; }
    public string? PlayDays { get; set; }
    public string? PlayHours { get; set; }
    public int? MaxDay { get; set; }
    public int? MaxWeek { get; set; }

    /// <summary>When it may be picked automatically (null: any time).</summary>
    public SongRestrictions? Restrictions => SongRestrictions.Make(PlayFrom, PlayUntil, PlayDays, PlayHours, MaxDay, MaxWeek);
}

/// <summary>Which tracks to list: all, those without a category, those whose file is missing, or one category.</summary>
public readonly record struct CategoryFilter(long? Id = null, bool Uncategorised = false, bool MissingFiles = false)
{
    public static readonly CategoryFilter All = new();
}

/// <summary>A page of search results: the first <see cref="Tracks"/>, out of <see cref="Total"/> matching.</summary>
public sealed record TrackPage(IReadOnlyList<LibraryTrack> Tracks, int Total);

[Flags]
public enum AutoCueMarkers { None = 0, CueIn = 1, Mix = 2, CueOut = 4, Ramp1 = 8 }

/// <summary>A song fill music may pick: <see cref="LastPlayed"/> is UTC, null if it never went on air.</summary>
/// <param name="Duration">Seconds; with the cue points (null: not set) it tells how long it plays.</param>
/// <param name="Tempo">1 slow … 5 fast; <paramref name="Energy"/> 1 calm … 5 lively (null: not set).</param>
/// <param name="Rules">When it may be picked (null: any time).</param>
public sealed record RotationTrack(long Id, string Path, string Artist, DateTime? LastPlayed, string Title = "", double Duration = 0,
    double? CueIn = null, double? CueOut = null, double? Mix = null, string Album = "", int? Tempo = null, int? Energy = null,
    SongRestrictions? Rules = null)
{
    public TrackKind? TypeOverride { get; init; }
}

/// <summary>An item that went on air (UTC); <see cref="TrackId"/> is null for files not in the library.</summary>
public sealed record RecentPlay(long? TrackId, string Artist, DateTime At, string Album = "", int? Tempo = null);
public sealed record PlaylistPlay(string Title, string Artist, DateTime At);

public sealed record LibraryStats(int Tracks, int Missing, int Uncategorised, double Hours);

/// <summary>Attributes to set on several tracks at once; null = leave as it is.</summary>
public sealed record TrackAttributes(int? Tempo = null, string? Voice = null, string? Language = null, bool? Enabled = null,
    bool ClearTempo = false, bool ClearVoice = false, bool ClearLanguage = false, int? Energy = null, bool ClearEnergy = false,
    bool? ErcPortuguese = null, bool ClearErcPortuguese = false, string? ErcNationality = null, bool ClearErcNationality = false,
    string? ErcRelease = null, bool ClearErcRelease = false, bool? NotForWeb = null);

/// <summary>
/// The music library, in SQLite (a file) or MySQL / MariaDB (a server several studios share). Every call opens its
/// own pooled connection, so it can be used from any thread, and another program (radio-import, or your own) can
/// write to it at the same time. The tables are documented in docs/library-database.md.
/// </summary>
public sealed partial class LibraryDb
{
    public const int SchemaVersion = 41;

    /// <summary>Longest path the library takes (the MySQL unique index limit); longer ones are skipped by scans.</summary>
    public const int MaxPathLength = 760;

    const string TrackColumns = """
        id AS Id, path AS Path, file_size AS FileSize, file_modified AS FileModified, title AS Title, artist AS Artist,
        album AS Album, genre AS Genre, year AS Year, isrc AS Isrc, duration AS Duration, category_id AS CategoryId,
        tempo AS Tempo, energy AS Energy, voice AS Voice, language AS Language, enabled AS Enabled, missing AS Missing,
        erc_portuguese AS ErcPortuguese, erc_nationality AS ErcNationality, erc_release AS ErcRelease,
        play_from AS PlayFrom, play_until AS PlayUntil, play_days AS PlayDays, play_hours AS PlayHours, max_day AS MaxDay, max_week AS MaxWeek,
        not_for_web AS NotForWeb, track_type AS TypeOverride, cue_in AS CueIn, intro AS Ramp1
        """;

    readonly string _connectionString;
    /// <summary>Its own connections for the studios' few-second check: never waits behind the rest of the program's.</summary>
    readonly string _studiosConnectionString;
    readonly bool _mySql;

    /// <summary>Where the library is, for messages: the file, or user@server/database.</summary>
    public string Location { get; }

    /// <summary>Where the app and radio-import keep the library unless told otherwise.</summary>
    public static string DefaultFile => System.IO.Path.Combine(AertonnData.Folder, AertonnData.LibraryFileName);

    LibraryDb(LibrarySettings settings)
    {
        _mySql = settings.IsMySql;
        Location = settings.Describe();
        _connectionString = _mySql
            ? new MySqlConnectionStringBuilder
            {
                Server = settings.Server,
                Port = (uint)settings.Port,
                Database = settings.Database,
                UserID = settings.User,
                Password = settings.Password,
                CharacterSet = "utf8mb4",
                GuidFormat = MySqlGuidFormat.None, // ids in CHAR(36) columns are read as text
                ConnectionTimeout = 10,
                DefaultCommandTimeout = 60,
            }.ToString()
            : new SqliteConnectionStringBuilder
            {
                DataSource = settings.SqliteFile,
                ForeignKeys = true,
                DefaultTimeout = 30, // waits this long for a writer in another program
                Pooling = true,
            }.ToString();
        // A connection string of its own is a pool of its own; short timeouts, so a check that can't get through
        // fails (and says so) well before another studio would take over.
        _studiosConnectionString = _mySql
            // A command that hangs gives up in 3 s and closes its connection at once (no second connection to cancel
            // it first); keepalive finds a dead one sooner. Worst case well inside the take-over time.
            ? new MySqlConnectionStringBuilder(_connectionString)
            {
                ApplicationName = "Sintoniza studios", ConnectionTimeout = 4, DefaultCommandTimeout = 3, CancellationTimeout = -1, Keepalive = 5,
            }.ToString()
            : _connectionString;
    }

    /// <summary>Opens an SQLite library file.</summary>
    public static LibraryDb Open(string file) => Open(new LibrarySettings { File = file });

    /// <summary>
    /// Opens the library, creating its tables (with the starter categories) or upgrading them as needed.
    /// For MySQL the database and user must exist; the tables are made here.
    /// </summary>
    public static LibraryDb Open(LibrarySettings settings)
    {
        // Where this computer sees the library's music (a share under another path): every program that opens it.
        settings.ApplyPathMap();
        if (!settings.IsMySql)
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settings.SqliteFile))!);
        var db = new LibraryDb(settings);
        using var c = db.Connect();
        if (!db._mySql) c.Execute("PRAGMA journal_mode = WAL;");
        bool hasSchema = db._mySql
            ? c.ExecuteScalar<long>("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'schema_info'") > 0
            : c.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_info'") > 0;
        int version = hasSchema
            ? int.Parse(c.ExecuteScalar<string>("SELECT value FROM schema_info WHERE name = 'version'") ?? "0", CultureInfo.InvariantCulture)
            : 0;
        if (version > SchemaVersion)
            throw new InvalidDataException($"The library was made by a newer version (schema {version}); update the app.");
        for (int v = version + 1; v <= SchemaVersion; v++)
        {
            string script = Script($"{(db._mySql ? "mysql" : "sqlite")}-{v}.sql");
            if (db._mySql)
            {
                // MySQL commits table changes as it goes, so a step that stopped halfway is finished here: one
                // statement at a time, skipping columns and indexes that are already there.
                foreach (var statement in Statements(script))
                {
                    try { c.Execute(statement); }
                    catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.DuplicateFieldName or MySqlErrorCode.DuplicateKeyName
                                                        or MySqlErrorCode.CannotDropFieldOrKey) { }
                }
            }
            else
            {
                // SQLite does the whole step or nothing. Foreign keys off meanwhile: a step may make a table again
                // (drop and rename), which must not empty the columns that point at it.
                c.Execute("PRAGMA foreign_keys = OFF;");
                try
                {
                    using var tx = c.BeginTransaction();
                    // Broadcast and Pro may open the same library while it is being upgraded.
                    bool initialized = v > 1 || c.ExecuteScalar<long>(
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_info'", transaction: tx) > 0;
                    int applied = initialized ? int.Parse(c.ExecuteScalar<string>(
                        "SELECT value FROM schema_info WHERE name = 'version'", transaction: tx) ?? "0", CultureInfo.InvariantCulture) : 0;
                    if (applied < v) c.Execute(script, transaction: tx);
                    tx.Commit();
                }
                finally
                {
                    c.Execute("PRAGMA foreign_keys = ON;");
                }
            }
        }
        if (version < 4) DropEmptyOldTables(c, db._mySql);
        FixedCategories.Ensure(c, Normalize, db._mySql);
        new UserStore(db).EnsureDefaults();
        db.FillSearchText(c);
        return db;
    }

    /// <summary>
    /// The tables of the earlier design (daily logs made from clocks, its own advertisers and campaigns), replaced by
    /// the schedule tables of version 4: removed if nothing was ever put in them, else left alone.
    /// </summary>
    static void DropEmptyOldTables(DbConnection c, bool mySql)
    {
        string[] old = ["log_items", "logs", "bookings", "campaign_spots", "campaigns", "advertisers", "rotation_rules",
                        "clock_overrides", "clock_grid", "clock_slots", "clocks", "schedule_settings"];
        foreach (var table in old)
        {
            bool exists = mySql
                ? c.ExecuteScalar<long>("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = @table", new { table }) > 0
                : c.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table", new { table }) > 0;
            if (!exists || c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {table}") > 0) continue;
            try { c.Execute($"DROP TABLE {table}"); }
            catch (DbException) { /* still referenced by a table that has rows: left */ }
        }
    }

    static string Script(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing schema script {name}");
        return new StreamReader(stream).ReadToEnd();
    }

    /// <summary>The statements of a script: split at semicolons that end a line, comment lines left out.</summary>
    static IEnumerable<string> Statements(string script)
    {
        var current = new StringBuilder();
        foreach (var line in script.Split('\n'))
        {
            string text = line.TrimEnd('\r');
            if (text.TrimStart().StartsWith("--", StringComparison.Ordinal)) continue;
            current.AppendLine(text);
            if (!text.TrimEnd().EndsWith(';')) continue;
            if (current.ToString().Trim() is { Length: > 1 } statement) yield return statement;
            current.Clear();
        }
        if (current.ToString().Trim() is { Length: > 0 } rest) yield return rest;
    }

    public bool IsMySql => _mySql;

    /// <summary>
    /// After a SELECT inside a transaction that checks something before writing (a version): on MySQL the row is locked
    /// until the end, so two studios saving at once don't both pass the check (SQLite: one writer at a time anyway).
    /// </summary>
    public string ForUpdate => _mySql ? " FOR UPDATE" : "";

    /// <summary>A connection to the library, open (for the app's own tables: schedule, as-run).</summary>
    public DbConnection Connect() => OpenConnection(_connectionString);

    /// <summary>A connection for the studios' check (which computer is on air), from its own pool.</summary>
    internal DbConnection ConnectStudios() => OpenConnection(_studiosConnectionString);

    DbConnection OpenConnection(string connectionString)
    {
        DbConnection c = _mySql ? new MySqlConnection(connectionString) : new SqliteConnection(connectionString);
        c.Open();
        return c;
    }

    /// <summary>
    /// SQL that compares a path column with a parameter the way this computer's file system does: exactly on Linux,
    /// ignoring case on Windows and macOS (where D:\Music\a.mp3 and d:\music\A.MP3 are the same file).
    /// </summary>
    internal string PathIs(string column, string parameter = "@path") =>
        OperatingSystem.IsLinux() ? $"{column} = {parameter}"
        : _mySql ? $"LOWER({column}) = LOWER({parameter})"
        : $"{column} = {parameter} COLLATE NOCASE";

    /// <summary>
    /// The library's track for a file (the first if several differ only in case), or null. Exactly first (the path's
    /// index: one row), then, on Windows and macOS, ignoring case (every row: only when the exact one isn't there),
    /// so an update locks only that song's row, not the whole table.
    /// </summary>
    internal long? TrackIdByPath(System.Data.IDbConnection c, string path, System.Data.IDbTransaction? tx = null) =>
        c.ExecuteScalar<long?>("SELECT id FROM tracks WHERE path = @path ORDER BY id LIMIT 1", new { path }, tx)
        ?? (OperatingSystem.IsLinux() ? null : c.ExecuteScalar<long?>($"SELECT id FROM tracks WHERE {PathIs("path")} ORDER BY id LIMIT 1", new { path }, tx));

    /// <summary>A column sorted without regard to case (MySQL's usual collations already are).</summary>
    string NoCase(string column) => _mySql ? column : $"{column} COLLATE NOCASE";

    // ───────────────────────── Search ─────────────────────────

    /// <summary>
    /// Tracks whose artist, title, album, genre or file name contain every word of <paramref name="text"/> (case and
    /// accents ignored), sorted by artist and title; at most <paramref name="limit"/> (null: all of them), plus how many
    /// match in all.
    /// </summary>
    public TrackPage Search(string? text, CategoryFilter filter, int? limit = 1000, string? folder = null)
    {
        var where = new List<string>();
        var args = new DynamicParameters();
        var words = Normalize(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            // '!' escapes: a backslash means different things in MySQL and SQLite strings.
            where.Add($"search LIKE @w{i} ESCAPE '!'");
            args.Add($"w{i}", "%" + words[i].Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%");
        }
        if (filter.MissingFiles) where.Add("missing = 1");
        else
        {
            where.Add("missing = 0");
            if (filter.Uncategorised) where.Add($"category_id IS NULL AND {NotAlsoIn}");
            else if (filter.Id is { } id) { where.Add(InCategories); args.Add("categories", CategoryTree.WithDescendants(Categories(), [id])); }
        }
        if (folder != null) where.Add(Under(folder, "folder", args));
        string condition = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
        if (limit is { } most) args.Add("limit", most);

        using var c = Connect();
        var tracks = c.Query<LibraryTrack>(
            $"SELECT {TrackColumns} FROM tracks {condition} ORDER BY {NoCase("artist")}, {NoCase("title")}{(limit != null ? " LIMIT @limit" : "")}", args).ToList();
        int total = limit is { } max && tracks.Count >= max ? c.ExecuteScalar<int>($"SELECT COUNT(*) FROM tracks {condition}", args) : tracks.Count;
        if (tracks.Count > 0)
        {
            var byId = tracks.ToDictionary(t => t.Id);
            // The other categories they are in: a few songs by their ids; many (a whole category) by the same search,
            // as a list of ids that long is more than a query may take.
            var also = byId.Count <= 2000
                ? byId.Keys.Chunk(400).SelectMany(ids => c.Query<(long, long)>("SELECT track_id, category_id FROM track_categories WHERE track_id IN @ids", new { ids }))
                : c.Query<(long, long)>($"SELECT track_id, category_id FROM track_categories WHERE track_id IN (SELECT id FROM tracks {condition})", args);
            foreach (var (track, category) in also)
                if (byId.TryGetValue(track, out var t)) t.AlsoIn.Add(category);
        }
        return new TrackPage(tracks, total);
    }

    /// <summary>Tracks in one of @categories: their own category, or also in it.</summary>
    const string InCategories =
        "(category_id IN @categories OR id IN (SELECT track_id FROM track_categories WHERE category_id IN @categories))";

    /// <summary>Tracks in no other category either.</summary>
    const string NotAlsoIn = "NOT EXISTS (SELECT 1 FROM track_categories tc WHERE tc.track_id = tracks.id)";

    /// <summary>The tracks with these ids (those that are still there).</summary>
    public List<LibraryTrack> GetByIds(IEnumerable<long> ids)
    {
        using var c = Connect();
        var list = new List<LibraryTrack>();
        foreach (var chunk in ids.Distinct().Chunk(400))
            list.AddRange(c.Query<LibraryTrack>($"SELECT {TrackColumns} FROM tracks WHERE id IN @ids", new { ids = chunk }));
        return list;
    }

    public void SetTrackType(IReadOnlyCollection<long> ids, TrackKind? type)
    {
        if (type is { } kind && !TrackClassifier.IsFileType(kind)) throw new ArgumentOutOfRangeException(nameof(type));
        if (ids.Count == 0) return;
        using var c = Connect();
        using var tx = c.BeginTransaction();
        foreach (var chunk in ids.Distinct().Chunk(500))
            c.Execute("UPDATE tracks SET track_type = @type, updated_at = @now WHERE id IN @chunk",
                new { type = (int?)type, now = Now(), chunk }, tx);
        tx.Commit();
    }

    public IReadOnlyDictionary<string, TrackKind> TrackTypes()
    {
        using var c = Connect();
        var types = new Dictionary<string, TrackKind>(LibraryScanner.PathComparer);
        foreach (var (path, type) in c.Query<(string Path, int Type)>(
            "SELECT path, track_type FROM tracks WHERE track_type IS NOT NULL AND missing = 0 ORDER BY id"))
        {
            var kind = (TrackKind)type;
            if (TrackClassifier.IsFileType(kind)) types.TryAdd(path, kind);
        }
        return types;
    }

    /// <summary>A manual ending label for the file. Null means use the audio detector.</summary>
    public bool? GetEndingOverride(string path)
    {
        using var c = Connect();
        if (TrackIdByPath(c, SharedPaths.ToLibrary(path)) is not { } id) return null;
        var stored = c.ExecuteScalar<int?>("SELECT fades FROM track_ending_overrides WHERE track_id = @id", new { id });
        return stored is { } fades ? fades != 0 : null;
    }

    public void SetEndingOverride(string path, bool? fades)
    {
        path = SharedPaths.ToLibrary(path);
        using var c = Connect();
        var id = TrackIdByPath(c, path);
        if (fades == null)
        {
            if (id != null) c.Execute("DELETE FROM track_ending_overrides WHERE track_id = @id", new { id });
            return;
        }
        if (id == null)
        {
            Refresh(path, analyzeCues: false);
            id = TrackIdByPath(c, path);
        }
        if (id == null) throw new InvalidOperationException(L.T("The track could not be added to the library."));
        string sql = _mySql
            ? "INSERT INTO track_ending_overrides (track_id, fades) VALUES (@id, @fades) ON DUPLICATE KEY UPDATE fades = @fades"
            : "INSERT INTO track_ending_overrides (track_id, fades) VALUES (@id, @fades) ON CONFLICT(track_id) DO UPDATE SET fades = @fades";
        c.Execute(sql, new { id, fades = fades.Value ? 1 : 0 });
    }

    public IReadOnlyDictionary<string, bool> EndingOverrides()
    {
        using var c = Connect();
        var result = new Dictionary<string, bool>(LibraryScanner.PathComparer);
        foreach (var (path, fades) in c.Query<(string Path, int Fades)>("""
            SELECT t.path, e.fades FROM track_ending_overrides e
            JOIN tracks t ON t.id = e.track_id ORDER BY t.id
            """))
            result.TryAdd(path, fades != 0);
        return result;
    }

    public LibraryTrack? GetByPath(string path)
    {
        using var c = Connect();
        return TrackIdByPath(c, path) is { } id ? c.QueryFirstOrDefault<LibraryTrack>($"SELECT {TrackColumns} FROM tracks WHERE id = @id", new { id }) : null;
    }

    /// <summary>Finds the dropped paths as the library keeps them, including each track's other categories.</summary>
    public Dictionary<string, LibraryTrack> FindFiles(IEnumerable<string> paths)
    {
        using var c = Connect();
        var found = new Dictionary<string, LibraryTrack>(LibraryScanner.PathComparer);
        foreach (var chunk in paths.Distinct(LibraryScanner.PathComparer).Chunk(400))
        {
            var exact = c.Query<LibraryTrack>($"SELECT {TrackColumns} FROM tracks WHERE path IN @chunk", new { chunk })
                .ToDictionary(t => t.Path, StringComparer.Ordinal);
            foreach (string path in chunk)
            {
                if (exact.TryGetValue(path, out var track)) found.Add(path, track);
                else if (!OperatingSystem.IsLinux() && TrackIdByPath(c, path) is { } id &&
                    c.QueryFirstOrDefault<LibraryTrack>($"SELECT {TrackColumns} FROM tracks WHERE id = @id", new { id }) is { } alternate)
                    found.Add(path, alternate);
            }
        }

        var byId = found.Values.ToLookup(t => t.Id);
        foreach (var ids in byId.Select(g => g.Key).Chunk(400))
            foreach (var (id, category) in c.Query<(long, long)>("SELECT track_id, category_id FROM track_categories WHERE track_id IN @ids", new { ids }))
                foreach (var track in byId[id]) track.AlsoIn.Add(category);
        return found;
    }

    /// <summary>Whether the song with this file is kept off the website (false for files not in the library).</summary>
    public bool IsNotForWeb(string path)
    {
        using var c = Connect();
        return TrackIdByPath(c, path) is { } id && c.ExecuteScalar<long>("SELECT not_for_web FROM tracks WHERE id = @id", new { id }) != 0;
    }

    /// <summary>
    /// A fingerprint of the categories and of the songs (how many, and the latest change): when it differs from the
    /// last one, another program or computer changed the library.
    /// </summary>
    public string ChangeStamp()
    {
        var categories = Categories();
        using var c = Connect();
        var (count, latest) = c.QueryFirst<(long, string?)>("SELECT COUNT(*), MAX(updated_at) FROM tracks");
        return string.Join("|", categories.Select(x => $"{x.Id}:{x.ParentId}:{x.Name}:{x.Kind}:{x.Color}:{x.SortOrder}")) + $"#{count}#{latest}";
    }

    public LibraryStats Stats()
    {
        using var c = Connect();
        var (tracks, missing, uncategorised, seconds) = c.QuerySingle<(long, long, long, double)>($"""
            SELECT COUNT(*),
                   COALESCE(SUM(missing), 0),
                   COALESCE(SUM(CASE WHEN category_id IS NULL AND missing = 0 AND {NotAlsoIn} THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(duration), 0.0)
            FROM tracks
            """);
        return new LibraryStats((int)tracks, (int)missing, (int)uncategorised, seconds / 3600);
    }

    // ───────────────────────── Categories ─────────────────────────

    public IReadOnlyList<LibraryCategory> Categories()
    {
        using var c = Connect();
        return c.Query<LibraryCategory>(
            "SELECT id AS Id, parent_id AS ParentId, name AS Name, kind AS Kind, color AS Color, sort_order AS SortOrder, role AS Role, "
            + "erc_portuguese AS ErcPortuguese, erc_language AS ErcLanguage, erc_nationality AS ErcNationality FROM categories ORDER BY sort_order, name")
            .ToList();
    }

    /// <summary>How many tracks (not missing) each category has: its own and those also in it (not counting the categories under it).</summary>
    public Dictionary<long, int> CategoryCounts()
    {
        using var c = Connect();
        return c.Query<(long Id, long Count)>("""
                SELECT category_id, COUNT(*) FROM (
                    SELECT id AS track_id, category_id FROM tracks WHERE category_id IS NOT NULL AND missing = 0
                    UNION
                    SELECT tc.track_id, tc.category_id FROM track_categories tc JOIN tracks t ON t.id = tc.track_id WHERE t.missing = 0
                ) AS m GROUP BY category_id
                """)
            .ToDictionary(r => r.Id, r => (int)r.Count);
    }

    /// <summary>
    /// Adds a category (under <paramref name="parentId"/>, or at the top). A name is unique among its siblings: the
    /// database sees to that under a parent, this at the top (where the database lets equal names through).
    /// </summary>
    public long AddCategory(string name, string kind, string? color, long? parentId = null)
    {
        // At the top, a name of one of the eight fixed ones is that one (not a second of the same name).
        if (parentId == null && FixedFor(name) is { } same) return same.Id;
        using var c = Connect();
        if (parentId == null && c.ExecuteScalar<long>($"SELECT COUNT(*) FROM categories WHERE parent_id IS NULL AND {NoCase("name")} = @name", new { name }) > 0)
            throw new InvalidOperationException($"There is already a category called {name}.");
        int order = c.ExecuteScalar<int>("SELECT COALESCE(MAX(sort_order), 0) + 1 FROM categories");
        return c.ExecuteScalar<long>($"""
            INSERT INTO categories (parent_id, name, kind, color, sort_order) VALUES (@parentId, @name, @kind, @color, @order);
            SELECT {(_mySql ? "LAST_INSERT_ID()" : "last_insert_rowid()")};
            """, new { parentId, name, kind, color, order });
    }

    /// <summary>Saves a category's name, kind, colour, order and place in the tree (never under itself or its own sub-categories).</summary>
    public void UpdateCategory(LibraryCategory category)
    {
        // A fixed one keeps its name, kind and place: only its colour changes.
        if (Categories().FirstOrDefault(x => x.Id == category.Id) is { IsFixed: true } fixedOne)
        {
            using var f = Connect();
            f.Execute("UPDATE categories SET color = @Color, erc_portuguese = @ErcPortuguese, erc_language = @ErcLanguage, erc_nationality = @ErcNationality WHERE id = @Id",
                new { category.Color, category.ErcPortuguese, category.ErcLanguage, category.ErcNationality, fixedOne.Id });
            return;
        }
        using var c = Connect();
        if (category.ParentId == null)
        {
            // At the top, beside the eight: not with one of their names, nor one another top-level category has.
            if (FixedFor(category.Name) != null)
                throw new InvalidOperationException($"{category.Name.Trim()} is the name of one of the station's eight categories.");
            if (c.ExecuteScalar<long>($"SELECT COUNT(*) FROM categories WHERE parent_id IS NULL AND id <> @Id AND {NoCase("name")} = @Name", category) > 0)
                throw new InvalidOperationException($"There is already a category called {category.Name.Trim()}.");
        }
        if (category.ParentId is { } parent && CategoryTree.WithDescendants(Categories(), [category.Id]).Contains(parent))
            throw new InvalidOperationException("A category can't go under itself or one of its own sub-categories.");
        c.Execute("UPDATE categories SET parent_id = @ParentId, name = @Name, kind = @Kind, color = @Color, sort_order = @SortOrder, "
                  + "erc_portuguese = @ErcPortuguese, erc_language = @ErcLanguage, erc_nationality = @ErcNationality WHERE id = @Id", category);
    }

    /// <summary>The fixed top-level category a name stands for (its name or one of its other names), or null.</summary>
    LibraryCategory? FixedFor(string name)
    {
        string key = Normalize(name).Trim();
        return Categories().FirstOrDefault(x => FixedCategories.ByRole(x.Role) is { } f && (Normalize(f.Name) == key || f.Aliases.Contains(key)));
    }

    /// <summary>Deletes a category: its songs lose it, its sub-categories move up to where it was.</summary>
    /// <summary>
    /// The songs a category holds that are in no other category (their own and none "also in" another): the ones that
    /// would be left without a category if it went. Their ids and files.
    /// </summary>
    public List<(long Id, string Path)> SongsOnlyIn(long categoryId)
    {
        using var c = Connect();
        return c.Query<(long Id, string Path)>("""
            SELECT t.id, t.path FROM tracks t
            WHERE (t.category_id = @categoryId
                   OR (t.category_id IS NULL AND EXISTS (SELECT 1 FROM track_categories a WHERE a.track_id = t.id AND a.category_id = @categoryId)))
              AND NOT EXISTS (SELECT 1 FROM track_categories o WHERE o.track_id = t.id AND o.category_id <> @categoryId)
            """, new { categoryId }).ToList();
    }

    /// <summary>
    /// Deletes a category and takes out of the library the songs that were only in it (see <see cref="SongsOnlyIn"/>;
    /// their files aren't touched). Songs also in another category stay there. Returns how many songs went.
    /// </summary>
    public int DeleteCategoryAndSongs(long id)
    {
        if (Categories().FirstOrDefault(x => x.Id == id) is { IsFixed: true } f) throw new InvalidOperationException($"{f.Name} is one of the station's eight categories: it can't be deleted.");
        var only = SongsOnlyIn(id).Select(s => s.Id).ToList();
        int removed = RemoveTracks(only);
        DeleteCategory(id);
        return removed;
    }

    public void DeleteCategory(long id)
    {
        if (Categories().FirstOrDefault(x => x.Id == id) is { IsFixed: true } f) throw new InvalidOperationException($"{f.Name} is one of the station's eight categories: it can't be deleted.");
        using (var c = Connect())
        {
            using var tx = c.BeginTransaction();
            long? parent = c.ExecuteScalar<long?>("SELECT parent_id FROM categories WHERE id = @id", new { id }, tx);
            c.Execute("UPDATE categories SET parent_id = @parent WHERE parent_id = @id", new { id, parent }, tx);
            c.Execute("DELETE FROM categories WHERE id = @id", new { id }, tx);
            tx.Commit();
        }
        Rehome(); // its songs: the category of their folder, if another has one
    }

    // ───────────────────────── Editing ─────────────────────────

    /// <summary>
    /// Puts the songs of a folder (and its subfolders) in a category (null = none); with <paramref name="onlyWithout"/>,
    /// only those that have none yet (new songs found by a scan). Returns how many changed.
    /// </summary>
    /// <remarks>Folders under it given a category of their own keep theirs (Music/Jingle in Jingles, not Music).</remarks>
    public int SetFolderCategory(string folder, long? categoryId, bool onlyWithout = false)
    {
        var inside = FoldersInside(folder, FolderCategories().Keys);
        return categoryId is { } id
            ? AssignFolder(folder, inside, id, onlyWithout ? FolderAssign.OnlyWithout : FolderAssign.Replace)
            : ClearFolderCategory(folder, inside);
    }

    int ClearFolderCategory(string folder, IReadOnlyCollection<string> except)
    {
        var args = new DynamicParameters();
        string condition = Under(folder, "f", args);
        int n = 0;
        foreach (var other in except) condition += $" AND NOT {Under(other, "x" + n++, args)}";
        using var c = Connect();
        return c.Execute($"UPDATE tracks SET category_id = NULL WHERE {condition}", args);
    }

    /// <summary>The folders of <paramref name="folders"/> under <paramref name="folder"/> (not itself), at any depth.</summary>
    internal static List<string> FoldersInside(string folder, IEnumerable<string> folders)
    {
        static string Plain(string p) => SharedPaths.ToLibrary(p).Replace('\\', '/').TrimEnd('/');
        string root = Plain(folder) + "/";
        return folders.Where(f => Plain(f).StartsWith(root, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Songs in a folder given a category that have the category of a folder above it instead (Music/Jingle's songs in
    /// Music: found by a scan before its folder had its own, or given Music's when that folder was set) go in their
    /// folder's. Songs put by hand in any other category are left as they are. Returns how many changed.
    /// </summary>
    public int FolderCategoriesOverParents()
    {
        var rules = FolderCategories();
        int changed = 0;
        foreach (var (folder, id) in rules)
        {
            var above = rules.Where(r => r.Value != id && FoldersInside(r.Key, [folder]).Count > 0).Select(r => r.Value).Distinct().ToList();
            if (above.Count == 0) continue;
            var args = new DynamicParameters();
            args.Add("category", id);
            args.Add("above", above);
            args.Add("now", Now());
            string condition = Under(folder, "f", args);
            int n = 0;
            foreach (var other in FoldersInside(folder, rules.Keys)) condition += $" AND NOT {Under(other, "x" + n++, args)}";
            using var c = Connect();
            using var tx = c.BeginTransaction();
            int moved = c.Execute($"UPDATE tracks SET category_id = @category, updated_at = @now WHERE {condition} AND category_id IN @above", args, tx);
            if (moved > 0)
                c.Execute($"DELETE FROM track_categories WHERE category_id = @category AND track_id IN (SELECT id FROM tracks WHERE {condition} AND category_id = @category)", args, tx);
            tx.Commit();
            changed += moved;
        }
        return changed;
    }

    /// <summary>
    /// Takes a folder away from a category: its rule goes, and the songs under it leave that category, whether it is
    /// their own or one they are also in (other categories they have are kept). Those left with none get the category
    /// of a folder above it (Music for Music/80s), or one they are also in. Returns how many songs left the category.
    /// </summary>
    public int RemoveFolderCategory(string folder, long categoryId)
    {
        var args = new DynamicParameters();
        args.Add("category", categoryId);
        args.Add("now", Now());
        args.Add("folder", folder);
        string under = Under(folder, "f", args);
        int changed;
        using (var c = Connect())
        {
            using var tx = c.BeginTransaction();
            c.Execute("DELETE FROM category_folders WHERE path = @folder AND category_id = @category", args, tx);
            changed = c.Execute($"UPDATE tracks SET category_id = NULL, updated_at = @now WHERE {under} AND category_id = @category", args, tx);
            changed += c.Execute($"DELETE FROM track_categories WHERE category_id = @category AND track_id IN (SELECT id FROM tracks WHERE {under})", args, tx);
            tx.Commit();
        }
        Rehome();
        return changed;
    }

    /// <summary>
    /// Songs left without a category of their own: the folders' categories (the deepest folders first, as after a
    /// scan), then one they are also in.
    /// </summary>
    void Rehome()
    {
        foreach (var (f, id) in FolderCategories().OrderByDescending(r => r.Key.Length))
            SetFolderCategory(f, id, onlyWithout: true);
        using var c = Connect();
        using var tx = c.BeginTransaction();
        c.Execute("""
            UPDATE tracks SET category_id = (SELECT MIN(x.category_id) FROM track_categories x WHERE x.track_id = tracks.id)
            WHERE category_id IS NULL AND EXISTS (SELECT 1 FROM track_categories x WHERE x.track_id = tracks.id)
            """, transaction: tx);
        c.Execute("""
            DELETE FROM track_categories
            WHERE EXISTS (SELECT 1 FROM tracks t WHERE t.id = track_categories.track_id AND t.category_id = track_categories.category_id)
            """, transaction: tx);
        tx.Commit();
    }

    /// <summary>
    /// Puts the songs under <paramref name="folder"/> in a category, leaving out those under <paramref name="except"/>
    /// (folders of its own sub-categories, given theirs). Songs that already have another category keep it and are
    /// also in this one (<see cref="FolderAssign.AlsoIn"/>), move to it, or are left alone. Returns how many changed.
    /// </summary>
    public int AssignFolder(string folder, IReadOnlyCollection<string> except, long categoryId, FolderAssign how)
    {
        var args = new DynamicParameters();
        args.Add("category", categoryId);
        args.Add("now", Now());
        string condition = Under(folder, "f", args);
        int n = 0;
        foreach (var other in except) condition += $" AND NOT {Under(other, "x" + n++, args)}";
        using var c = Connect();
        using var tx = c.BeginTransaction();
        // Without a category yet: this one, whichever way.
        int changed = c.Execute($"UPDATE tracks SET category_id = @category, updated_at = @now WHERE {condition} AND category_id IS NULL", args, tx);
        switch (how)
        {
            case FolderAssign.Replace:
                changed += c.Execute($"UPDATE tracks SET category_id = @category, updated_at = @now WHERE {condition} AND category_id <> @category", args, tx);
                c.Execute($"DELETE FROM track_categories WHERE category_id = @category AND track_id IN (SELECT id FROM tracks WHERE {condition})", args, tx);
                break;
            case FolderAssign.AlsoIn:
                changed += c.Execute($"""
                    INSERT {(_mySql ? "IGNORE" : "OR IGNORE")} INTO track_categories (track_id, category_id)
                    SELECT id, @category FROM tracks WHERE {condition} AND category_id <> @category
                    """, args, tx);
                break;
        }
        tx.Commit();
        return changed;
    }

    /// <summary>SQL: the path is under this folder (either kind of slash), with its parameters added.</summary>
    internal static string Under(string folder, string name, DynamicParameters args)
    {
        // As the scanner stores paths: full, without "." or ".." in them.
        // A path of the other system (D:\Music read on Linux, /mnt/radio on Windows, with no mapping) is kept as it is:
        // made full here it would be one no song has.
        if (System.IO.Path.IsPathFullyQualified(SharedPaths.ToLocal(folder)) && (folder.Contains("/.") || folder.Contains("\\.")))
            folder = SharedPaths.ToLibrary(System.IO.Path.GetFullPath(SharedPaths.ToLocal(folder)));
        else folder = SharedPaths.ToLibrary(folder);
        string like = folder.TrimEnd('/', '\\').Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
        args.Add(name + "s", like + "/%");
        args.Add(name + "b", like + "\\%");
        return $"(path LIKE @{name}s ESCAPE '!' OR path LIKE @{name}b ESCAPE '!')";
    }

    /// <summary>The folders given to a category (folder → category id): their songs go in it, new ones after each scan too.</summary>
    public Dictionary<string, long> FolderCategories()
    {
        using var c = Connect();
        return c.Query<(string Path, long CategoryId)>("SELECT path AS Path, category_id AS CategoryId FROM category_folders")
            .ToDictionary(r => r.Path, r => r.CategoryId);
    }

    /// <summary>Gives a folder to a category, or (null) takes it away.</summary>
    public void SetFolderRule(string folder, long? categoryId)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction(); // never left without its rule halfway
        c.Execute("DELETE FROM category_folders WHERE path = @folder", new { folder }, tx);
        if (categoryId is { } id) c.Execute("INSERT INTO category_folders (path, category_id) VALUES (@folder, @id)", new { folder, id }, tx);
        tx.Commit();
    }

    /// <summary>Puts songs in a category too (keeping their own), or takes them out of it.</summary>
    public void SetAlsoIn(IEnumerable<long> trackIds, long categoryId, bool on)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        var rows = trackIds.Select(id => new { id, categoryId }).ToList();
        if (on)
            c.Execute($"INSERT {(_mySql ? "IGNORE" : "OR IGNORE")} INTO track_categories (track_id, category_id) VALUES (@id, @categoryId)", rows, tx);
        else
            c.Execute("DELETE FROM track_categories WHERE track_id = @id AND category_id = @categoryId", rows, tx);
        tx.Commit();
    }

    /// <summary>Adds membership in a category, keeping all categories the tracks already have.</summary>
    public int AddToCategory(IEnumerable<long> trackIds, long categoryId)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        int added = AddToCategory(c, tx, trackIds, categoryId);
        tx.Commit();
        return added;
    }

    internal int AddToCategory(System.Data.IDbConnection c, System.Data.IDbTransaction tx, IEnumerable<long> trackIds, long categoryId)
    {
        int added = 0;
        foreach (var ids in trackIds.Distinct().Chunk(400))
        {
            var args = new { ids, categoryId, now = Now() };
            // Use the main category when there wasn't one. Leave existing memberships in place.
            int changed = c.Execute("""
                UPDATE tracks SET category_id = @categoryId, updated_at = @now
                WHERE id IN @ids AND category_id IS NULL
                  AND NOT EXISTS (SELECT 1 FROM track_categories a WHERE a.track_id = tracks.id AND a.category_id = @categoryId)
                """, args, tx);
            int extra = c.Execute($"""
                INSERT {(_mySql ? "IGNORE" : "OR IGNORE")} INTO track_categories (track_id, category_id)
                SELECT id, @categoryId FROM tracks WHERE id IN @ids AND category_id <> @categoryId
                """, args, tx);
            if (extra > 0) c.Execute("UPDATE tracks SET updated_at = @now WHERE id IN @ids", args, tx);
            added += changed + extra;
        }
        return added;
    }

    /// <summary>A song's own category (null: none). If it was also in that category, now it is just its own.</summary>
    public void SetCategory(IEnumerable<long> trackIds, long? categoryId)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        var rows = trackIds.Select(id => new { id, categoryId, now = Now() }).ToList();
        c.Execute("UPDATE tracks SET category_id = @categoryId, updated_at = @now WHERE id = @id", rows, tx);
        if (categoryId != null) c.Execute("DELETE FROM track_categories WHERE track_id = @id AND category_id = @categoryId", rows, tx);
        tx.Commit();
    }

    /// <summary>
    /// Takes songs out of the library (their files aren't touched; the play history keeps their artist, title and
    /// time), as a scan does with files that are gone. If something still points at one (a table of an older version),
    /// it is marked missing instead. Returns how many went.
    /// </summary>
    public int RemoveTracks(IReadOnlyCollection<long> trackIds, bool excludeFromScans = false)
    {
        if (trackIds.Count == 0) return 0;
        using var c = Connect();
        var rows = trackIds.Select(id => new { id, now = Now() }).ToList();
        try
        {
            using var tx = c.BeginTransaction();
            ExcludeTracks(tx);
            c.Execute("DELETE FROM track_categories WHERE track_id = @id", rows, tx);
            int removed = c.Execute("DELETE FROM tracks WHERE id = @id", rows, tx);
            tx.Commit();
            return removed;
        }
        catch (DbException)
        {
            using var tx = c.BeginTransaction();
            ExcludeTracks(tx);
            int marked = c.Execute("UPDATE tracks SET missing = 1, updated_at = @now WHERE id = @id", rows, tx);
            tx.Commit();
            return marked;
        }

        void ExcludeTracks(DbTransaction tx)
        {
            if (!excludeFromScans) return;
            c.Execute($"""
                {(_mySql ? "INSERT IGNORE" : "INSERT OR IGNORE")} INTO excluded_tracks (path)
                SELECT path FROM tracks WHERE id = @id
                """, rows, tx);
        }
    }

    public void SetAttributes(IEnumerable<long> trackIds, TrackAttributes a)
    {
        var sets = new List<string> { "updated_at = @now" };
        if (a.ClearTempo) sets.Add("tempo = NULL"); else if (a.Tempo != null) sets.Add("tempo = @Tempo");
        if (a.ClearEnergy) sets.Add("energy = NULL"); else if (a.Energy != null) sets.Add("energy = @Energy");
        if (a.ClearVoice) sets.Add("voice = NULL"); else if (a.Voice != null) sets.Add("voice = @Voice");
        if (a.ClearLanguage) sets.Add("language = NULL"); else if (a.Language != null) sets.Add("language = @Language");
        if (a.Enabled != null) sets.Add("enabled = @Enabled");
        if (a.NotForWeb != null) sets.Add("not_for_web = @NotForWeb");
        if (a.ClearErcPortuguese) sets.Add("erc_portuguese = NULL"); else if (a.ErcPortuguese != null) sets.Add("erc_portuguese = @ErcPortuguese");
        if (a.ClearErcNationality) sets.Add("erc_nationality = NULL"); else if (a.ErcNationality != null) sets.Add("erc_nationality = @ErcNationality");
        if (a.ClearErcRelease) sets.Add("erc_release = NULL"); else if (a.ErcRelease != null) sets.Add("erc_release = @ErcRelease");
        using var c = Connect();
        using var tx = c.BeginTransaction();
        c.Execute($"UPDATE tracks SET {string.Join(", ", sets)} WHERE id = @id",
            trackIds.Select(id => new { id, now = Now(), a.Tempo, a.Energy, a.Voice, a.Language, a.Enabled, a.ErcPortuguese, a.ErcNationality, a.ErcRelease, a.NotForWeb }), tx);
        tx.Commit();
    }

    /// <summary>Re-reads one file's tags into its track (after its tags were edited); adds it if it isn't in the library.</summary>
    public void Refresh(string path, bool analyzeCues = false) => LibraryScanner.ScanFile(this, path, analyzeCues);

    // ───────────────────────── Cue points ─────────────────────────

    /// <summary>The time on the database server, in the form of <c>cues_updated_at</c>: what <see cref="CueChanges"/> takes.</summary>
    public string ServerTime()
    {
        using var c = Connect();
        return c.ExecuteScalar<string>($"SELECT {NowSql}")!;
    }

    /// <summary>The current UTC time on the database server, as text: every studio stamps cue edits with the same clock.</summary>
    string NowSql => _mySql ? "DATE_FORMAT(UTC_TIMESTAMP(), '%Y-%m-%dT%H:%i:%sZ')" : "strftime('%Y-%m-%dT%H:%M:%SZ', 'now')";

    /// <summary>
    /// Cue points set or cleared (empty) in the library since <paramref name="since"/> (a <see cref="ServerTime"/>),
    /// or all of them when null. Files whose cue points were never set in the library are left out.
    /// </summary>
    public List<(string Path, CuePoints Cues)> CueChanges(string? since)
    {
        using var c = Connect();
        string condition = since == null ? "IS NOT NULL" : ">= @since";
        return c.Query<(string Path, double? CueIn, double? Intro, double? Outro, double? Mix, double? CueOut, long Auto, long? Size,
                double? Intro2, double? Intro3, double? Ramp1, double? Ramp2, double? Ramp3)>(
                $"""
                SELECT path, cue_in, intro, outro, mix, cue_out, cues_auto, cues_auto_size, intro_2, intro_3,
                    ramp_1_start_offset, ramp_2_start_offset, ramp_3_start_offset
                FROM tracks WHERE cues_updated_at {condition}
                """, new { since })
            .Select(r => (r.Path, new CuePoints(r.CueIn, r.Intro, r.Outro, r.Mix, r.CueOut, r.Auto != 0, r.Auto != 0 ? r.Size : null)
                { Intro2 = r.Intro2, Intro3 = r.Intro3, Ramp1StartOffset = r.Ramp1, Ramp2StartOffset = r.Ramp2, Ramp3StartOffset = r.Ramp3 }))
            .ToList();
    }

    /// <summary>
    /// The station works with the cue points auto cue made (its setting, set when its settings are read). Off: they
    /// are left out where cue points are read (<see cref="GetCues"/>, <see cref="RotationTracks"/>).
    /// </summary>
    public static bool UseAutoCues { get; set; }

    /// <summary>Reads the current station's cue thresholds, including for the standalone importer.</summary>
    public CueThresholds GetCueThresholds()
    {
        using var c = Connect();
        string? json = c.ExecuteScalar<string>("SELECT settings FROM station_settings WHERE station_id = @station",
            new { station = CurrentStation.Id });
        if (json == null) return new();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(nameof(CueThresholds), out var value))
                return value.Deserialize<CueThresholds>()?.Normalize() ?? new();
        }
        catch (JsonException) { }
        return new();
    }

    /// <summary>A file's cue points in the library (empty if none, or not in the library).</summary>
    public CuePoints GetCues(string path) => GetCues(path, UseAutoCues);

    public CuePoints GetCues(string path, bool includeAuto)
    {
        using var c = Connect();
        if (TrackIdByPath(c, path) is not { } id) return new CuePoints();
        var r = c.QueryFirstOrDefault<(double? CueIn, double? Intro, double? Outro, double? Mix, double? CueOut, long Auto, long? Size,
            long FileSize, double? Intro2, double? Intro3, double? Ramp1, double? Ramp2, double? Ramp3)>(
            """
            SELECT cue_in, intro, outro, mix, cue_out, cues_auto, cues_auto_size, file_size, intro_2, intro_3,
                ramp_1_start_offset, ramp_2_start_offset, ramp_3_start_offset
            FROM tracks WHERE id = @id
            """, new { id });
        var cues = new CuePoints(r.CueIn, r.Intro, r.Outro, r.Mix, r.CueOut, r.Auto != 0, r.Auto != 0 ? r.Size : null)
            { Intro2 = r.Intro2, Intro3 = r.Intro3, Ramp1StartOffset = r.Ramp1, Ramp2StartOffset = r.Ramp2, Ramp3StartOffset = r.Ramp3 };
        // Auto cue's: only for a station with it on, and only the file's own (not made for another of the same name).
        if (cues.Auto && (!includeAuto || cues.MadeForAnother(r.FileSize))) return new CuePoints();
        return cues;
    }

    /// <summary>
    /// Saves a file's cue points (empty clears them). False if the file isn't in the library. Ones auto cue made
    /// (<see cref="CuePoints.Auto"/>) never go over cue points set by hand: then nothing changes (and true).
    /// </summary>
    public bool SetCues(string path, CuePoints cues) => SetCues(path, cues, null, null);

    public bool TrySetMissingCues(string path, CuePoints cues) => SetCues(path, cues, null, null, missingOnly: true);

    const string NoCueMarkers = "cue_in IS NULL AND intro IS NULL AND intro_2 IS NULL AND intro_3 IS NULL AND outro IS NULL AND mix IS NULL AND cue_out IS NULL";
    const string StaleAutoCues = "cues_auto = 1 AND file_size > 0 AND cues_auto_size IS NOT NULL AND cues_auto_size <> file_size";

    /// <summary>Finds which paths in the batch can gain cues, without reading any audio or querying each file separately.</summary>
    public IReadOnlyList<string> AutoCueCandidates(IReadOnlyList<string> paths, AutoCueMarkers missing)
    {
        if (paths.Count == 0) return [];
        string condition;
        if (missing == AutoCueMarkers.None)
            condition = $"(({NoCueMarkers}) OR ({StaleAutoCues}))";
        else
        {
            var columns = new List<string>();
            if (missing.HasFlag(AutoCueMarkers.CueIn)) columns.Add("cue_in IS NULL");
            if (missing.HasFlag(AutoCueMarkers.Mix)) columns.Add("mix IS NULL");
            if (missing.HasFlag(AutoCueMarkers.CueOut)) columns.Add("cue_out IS NULL");
            if (missing.HasFlag(AutoCueMarkers.Ramp1)) columns.Add("intro IS NULL");
            condition = $"({string.Join(" OR ", columns)}) AND NOT ({StaleAutoCues})";
        }

        // A small selection can use the path index. A large batch needs a single query without a list of SQL parameters.
        bool small = paths.Count <= 400;
        if (small) condition += " AND path IN @paths";
        using var c = Connect();
        var candidates = c.Query<string>($"SELECT path FROM tracks WHERE missing = 0 AND {condition}",
            small ? new { paths } : null).ToHashSet(StringComparer.Ordinal);
        return paths.Where(candidates.Contains).ToArray();
    }

    /// <summary>Fills only the requested blank markers. A cue saved by another studio during analysis wins.</summary>
    public bool TryFillCueMarkers(string path, CuePoints detected, AutoCueMarkers markers)
    {
        var cueIn = markers.HasFlag(AutoCueMarkers.CueIn) ? detected.CueIn : null;
        var mix = markers.HasFlag(AutoCueMarkers.Mix) ? detected.Mix : null;
        var cueOut = markers.HasFlag(AutoCueMarkers.CueOut) ? detected.CueOut : null;
        var intro = markers.HasFlag(AutoCueMarkers.Ramp1) ? detected.Intro : null;
        if (cueIn == null && mix == null && cueOut == null && intro == null) return false;
        using var c = Connect();
        if (TrackIdByPath(c, path) is not { } id) return false;
        return c.Execute($"""
            UPDATE tracks SET cue_in = COALESCE(cue_in, @cueIn), mix = COALESCE(mix, @mix),
                cue_out = COALESCE(cue_out, @cueOut), intro = COALESCE(intro, @intro),
                cues_updated_at = {NowSql}
            WHERE id = @id AND missing = 0 AND NOT ({StaleAutoCues})
                AND ((cue_in IS NULL AND @cueIn IS NOT NULL) OR (mix IS NULL AND @mix IS NOT NULL)
                    OR (cue_out IS NULL AND @cueOut IS NOT NULL) OR (intro IS NULL AND @intro IS NOT NULL))
            """, new { id, cueIn, mix, cueOut, intro }) > 0;
    }

    /// <summary>Update the selected Auto-Cue markers if they still match the values read before analysis.</summary>
    public bool SetCueGroups(string path, CuePoints cues, bool ordinary, bool intro, CuePoints? expected = null) =>
        (ordinary || intro) && SetCues(path, cues with { Auto = false, FileSize = null }, null, null,
            ordinary: ordinary, intro: intro, replaceManualMarkers: false, expected: expected);

    internal void SetImportedCues(string path, CuePoints cues, long fileSize, string fileModified) =>
        SetCues(path, cues, fileSize, fileModified);

    internal bool TrySetImportedCueTags(string path, CuePoints cues, long fileSize, string fileModified) =>
        SetCues(path, cues, fileSize, fileModified, missingOnly: true);

    bool SetCues(string path, CuePoints cues, long? fileSize, string? fileModified, bool missingOnly = false,
        bool ordinary = true, bool intro = true, bool replaceManualMarkers = true, CuePoints? expected = null)
    {
        using var c = Connect();
        if (TrackIdByPath(c, path) is not { } id) return false;
        const string sameMarkers = """

              AND (@ordinary = 0 OR ((cue_in = @previousIn OR (cue_in IS NULL AND @previousIn IS NULL))
                  AND (mix = @previousMix OR (mix IS NULL AND @previousMix IS NULL))
                  AND (cue_out = @previousOut OR (cue_out IS NULL AND @previousOut IS NULL))))
              AND (@introGroup = 0 OR (intro = @previousIntro OR (intro IS NULL AND @previousIntro IS NULL)))
            """;
        int updated = c.Execute($"""
            UPDATE tracks SET cue_in = CASE WHEN @ordinary THEN @CueIn ELSE cue_in END,
                intro = CASE WHEN @introGroup THEN @Intro ELSE intro END,
                ramp_1_start_offset = CASE WHEN @replaceManualMarkers THEN @ramp1
                    WHEN @introGroup AND @Intro IS NULL THEN NULL ELSE ramp_1_start_offset END,
                intro_2 = CASE WHEN @replaceManualMarkers THEN @Intro2 ELSE intro_2 END,
                ramp_2_start_offset = CASE WHEN @replaceManualMarkers THEN @ramp2 ELSE ramp_2_start_offset END,
                intro_3 = CASE WHEN @replaceManualMarkers THEN @Intro3 ELSE intro_3 END,
                ramp_3_start_offset = CASE WHEN @replaceManualMarkers THEN @ramp3 ELSE ramp_3_start_offset END,
                outro = CASE WHEN @replaceManualMarkers THEN @Outro ELSE outro END,
                mix = CASE WHEN @ordinary THEN @Mix ELSE mix END,
                cue_out = CASE WHEN @ordinary THEN @CueOut ELSE cue_out END,
                cues_auto = @auto, cues_auto_size = @size,
                cues_updated_at = {NowSql}
            WHERE id = @id
            """ + (missingOnly
                ? $" AND (({NoCueMarkers}) OR ({StaleAutoCues}))"
                : cues.Auto ? $" AND (cues_auto = 1 OR ({NoCueMarkers}))" : "")
                + (expected != null ? sameMarkers : "")
                + (fileModified != null ? $" AND {PathIs("path")} AND file_size = @fileSize AND file_modified = @fileModified" : ""),
            new { id, path, fileSize, fileModified, cues.CueIn, cues.Intro, cues.Intro2, cues.Intro3, cues.Outro, cues.Mix, cues.CueOut,
                ramp1 = cues.Intro != null ? cues.RampStartOffset(1) : null,
                ramp2 = cues.Intro2 != null ? cues.RampStartOffset(2) : null,
                ramp3 = cues.Intro3 != null ? cues.RampStartOffset(3) : null,
                ordinary = ordinary ? 1 : 0, introGroup = intro ? 1 : 0,
                replaceManualMarkers = replaceManualMarkers ? 1 : 0,
                previousIn = expected?.CueIn, previousMix = expected?.Mix, previousOut = expected?.CueOut, previousIntro = expected?.Intro,
                auto = cues.Auto ? 1 : 0, size = cues.Auto ? cues.FileSize : null });
        return (expected == null && !missingOnly) || updated > 0;
    }

    // ───────────────────────── History ─────────────────────────

    /// <summary>Records an item going on air (linked to its track when the file is in the library).</summary>
    public void RecordPlay(string path, string artist, string title, DateTime startedUtc, string source,
        bool countsForRotation = true, long? stationId = null)
    {
        using var c = Connect();
        long? trackId = TrackIdByPath(c, path);
        c.Execute("""
            INSERT INTO plays (track_id, path, artist, title, started_at, source, station_id, counts_for_rotation)
            VALUES (@trackId, @path, @artist, @title, @started, @source, @station, @rotation)
            """, new { trackId, path, artist = Clip(artist, 500), title = Clip(title, 500), started = Time(startedUtc), source, station = stationId ?? CurrentStation.Id, rotation = countsForRotation ? 1 : 0 });
    }

    /// <summary>When a file last went on air (UTC) on this station, in any of its studios; null if never.</summary>
    public DateTime? LastStarted(string path)
    {
        using var c = Connect();
        var at = c.ExecuteScalar<string?>($"SELECT MAX(started_at) FROM plays WHERE station_id = @station AND {PathIs("path")}", new { path, station = CurrentStation.Id });
        return at == null ? null : ParseTime(at);
    }

    /// <summary>When each of these files last went on air on this station (files never played are left out).</summary>
    public Dictionary<long, DateTime> LastPlayed(IEnumerable<long> trackIds)
    {
        using var c = Connect();
        return c.Query<(long Id, string At)>(
                "SELECT track_id, MAX(started_at) FROM plays WHERE track_id IN @ids AND station_id = @station GROUP BY track_id",
                new { ids = trackIds.ToArray(), station = CurrentStation.Id })
            .ToDictionary(r => r.Id, r => DateTime.Parse(r.At, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal));
    }

    /// <summary>
    /// Songs that may be picked automatically from these categories (enabled, file not missing), with when each
    /// last went on air (null = never).
    /// </summary>
    /// <summary>The ids of the songs that may play in these categories (and the ones under them): for the hour's targets.</summary>
    public HashSet<long> TrackIdsIn(IReadOnlyCollection<long> categoryIds)
    {
        if (categoryIds.Count == 0) return new();
        var categories = CategoryTree.WithDescendants(Categories(), categoryIds).ToArray();
        using var c = Connect();
        return c.Query<long>($"SELECT id FROM tracks WHERE enabled = 1 AND missing = 0 AND {InCategories}", new { categories }).ToHashSet();
    }

    public List<RotationTrack> RotationTracks(IReadOnlyCollection<long> categoryIds)
    {
        if (categoryIds.Count == 0) return new();
        var categories = CategoryTree.WithDescendants(Categories(), categoryIds);
        using var c = Connect();
        return c.Query<RotationRow>("""
                SELECT t.id AS Id, t.path AS Path, t.artist AS Artist, t.title AS Title, t.duration AS Duration,
                       t.cue_in AS CueIn, t.cue_out AS CueOut, t.mix AS Mix, t.cues_auto AS CuesAuto, t.cues_auto_size AS CuesAutoSize, t.file_size AS FileSize, t.album AS Album, t.tempo AS Tempo, t.energy AS Energy,
                       t.play_from AS PlayFrom, t.play_until AS PlayUntil, t.play_days AS PlayDays, t.play_hours AS PlayHours,
                       t.max_day AS MaxDay, t.max_week AS MaxWeek, t.track_type AS TypeOverride,
                       (SELECT MAX(p.started_at) FROM plays p WHERE p.track_id = t.id AND p.station_id = @station AND p.counts_for_rotation = 1) AS Last
                FROM tracks t
                WHERE t.enabled = 1 AND t.missing = 0
                  AND (t.category_id IN @categories OR t.id IN (SELECT track_id FROM track_categories WHERE category_id IN @categories))
                """, new { categories, station = CurrentStation.Id })
            .Select(r => r.CuesAuto != 0 && (!UseAutoCues || r.CuesAutoSize is { } made && r.FileSize > 0 && made != r.FileSize)
                ? r with { CueIn = null, CueOut = null, Mix = null } : r)
            .Select(r => new RotationTrack(r.Id, r.Path, r.Artist, r.Last == null ? null : ParseTime(r.Last), r.Title, r.Duration, r.CueIn, r.CueOut, r.Mix,
                r.Album, r.Tempo, r.Energy, SongRestrictions.Make(r.PlayFrom, r.PlayUntil, r.PlayDays, r.PlayHours, r.MaxDay, r.MaxWeek))
                { TypeOverride = r.TypeOverride })
            .ToList();
    }

    sealed record RotationRow
    {
        public TrackKind? TypeOverride { get; set; }
        public long Id { get; set; }
        public string Path { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Title { get; set; } = "";
        public double Duration { get; set; }
        public double? CueIn { get; set; }
        public double? CueOut { get; set; }
        public double? Mix { get; set; }
        public long CuesAuto { get; set; }
        public long? CuesAutoSize { get; set; }
        public long FileSize { get; set; }
        public string Album { get; set; } = "";
        public int? Tempo { get; set; }
        public int? Energy { get; set; }
        public string? Last { get; set; }
        public string? PlayFrom { get; set; }
        public string? PlayUntil { get; set; }
        public string? PlayDays { get; set; }
        public string? PlayHours { get; set; }
        public int? MaxDay { get; set; }
        public int? MaxWeek { get; set; }
    }

    /// <summary>
    /// The playlist's files that went on air between two times (UTC), in order, with when (UTC). Not the carts: they
    /// are played over the playlist and never move it on.
    /// </summary>
    public List<(string Path, DateTime At)> PlayedFiles(DateTime fromUtc, DateTime toUtc)
    {
        using var c = Connect();
        return c.Query<(string Path, string At)>(
                "SELECT path, started_at FROM plays WHERE station_id = @station AND started_at >= @from AND started_at < @to AND source <> 'cart' ORDER BY started_at",
                new { from = Time(fromUtc), to = Time(toUtc), station = CurrentStation.Id })
            .Select(r => (r.Path, ParseTime(r.At)))
            .ToList();
    }

    /// <summary>What went on air on this station since <paramref name="sinceUtc"/>, in any of its studios.</summary>
    public List<RecentPlay> PlaysSince(DateTime sinceUtc, bool rotationOnly = false)
    {
        using var c = Connect();
        return c.Query<(long? TrackId, string Artist, string At, string? Album, int? Tempo)>(
                "SELECT p.track_id, p.artist, p.started_at, t.album, t.tempo FROM plays p LEFT JOIN tracks t ON t.id = p.track_id WHERE p.station_id = @station AND p.started_at >= @since" +
                (rotationOnly ? " AND p.counts_for_rotation = 1" : ""),
                new { since = Time(sinceUtc), station = CurrentStation.Id })
            .Select(r => new RecentPlay(r.TrackId, r.Artist, ParseTime(r.At), r.Album ?? "", r.Tempo))
            .ToList();
    }

    public List<PlaylistPlay> RecentPlaylistPlays(long station, int limit)
    {
        using var c = Connect();
        return c.Query<(string Title, string Artist, string At)>(
                """
                SELECT title, artist, started_at FROM plays
                WHERE station_id = @station AND source = 'playlist'
                ORDER BY started_at DESC, id DESC LIMIT @limit
                """, new { station, limit })
            .Select(r => new PlaylistPlay(r.Title, r.Artist, ParseTime(r.At))).ToList();
    }

    /// <summary>The last item played from the playlist on this station, with its file (UTC); null if nothing has played.</summary>
    public (string Path, string Title, string Artist, DateTime At)? LastPlayFile()
    {
        using var c = Connect();
        var r = c.QueryFirstOrDefault<(string Path, string Title, string Artist, string At)?>(
            "SELECT path, title, artist, started_at FROM plays WHERE station_id = @station AND source = 'playlist' ORDER BY started_at DESC LIMIT 1",
            new { station = CurrentStation.Id });
        return r is { } p ? (p.Path, p.Title, p.Artist, ParseTime(p.At)) : null;
    }

    /// <summary>The last item that went on air on this station, in any of its studios (UTC), or null.</summary>
    public (string Title, string Artist, DateTime At)? LastPlay()
    {
        using var c = Connect();
        var r = c.QueryFirstOrDefault<(string Title, string Artist, string At)?>(
            "SELECT title, artist, started_at FROM plays WHERE station_id = @station AND source = 'playlist' ORDER BY started_at DESC LIMIT 1",
            new { station = CurrentStation.Id });
        return r is { } p ? (p.Title, p.Artist, ParseTime(p.At)) : null;
    }

    /// <summary>The album and tempo of these tracks (for the music rules of what is planned).</summary>
    public Dictionary<long, (string Album, int? Tempo)> AlbumsAndTempos(IReadOnlyCollection<long> trackIds)
    {
        var result = new Dictionary<long, (string, int?)>();
        if (trackIds.Count == 0) return result;
        using var c = Connect();
        foreach (var chunk in trackIds.Distinct().Chunk(500))
            foreach (var r in c.Query<(long Id, string Album, int? Tempo)>("SELECT id, album, tempo FROM tracks WHERE id IN @ids", new { ids = chunk }))
                result[r.Id] = (r.Album, r.Tempo);
        return result;
    }

    // ───────────────────────── Helpers ─────────────────────────

    static DateTime ParseTime(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public static string Now() => Time(DateTime.UtcNow);

    public static string Time(DateTime utc) => StationTime.ToUtc(utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>What search matches against: lower case, accents removed ("Canção" → "cancao").</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static string SearchText(string path, string artist, string title, string album, string genre) =>
        Normalize($"{artist} {title} {album} {genre} {System.IO.Path.GetFileNameWithoutExtension(path)}");

    /// <summary>Tracks inserted by another program without search text get it here.</summary>
    void FillSearchText(DbConnection c)
    {
        var rows = c.Query<(long Id, string Path, string Artist, string Title, string Album, string Genre)>(
            "SELECT id, path, artist, title, album, genre FROM tracks WHERE search = ''").ToList();
        if (rows.Count == 0) return;
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE tracks SET search = @search WHERE id = @id",
            rows.Select(r => new { id = r.Id, search = SearchText(r.Path, r.Artist, r.Title, r.Album, r.Genre) }), tx);
        tx.Commit();
    }
}
