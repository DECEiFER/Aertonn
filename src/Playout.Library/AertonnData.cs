using Microsoft.Data.Sqlite;

namespace Playout.Library;

/// <summary>The per-user data folder shared by the suite and the library tools.</summary>
public static class AertonnData
{
    const string Name = "Aertonn";
    internal const string LibraryFileName = "library.db";

    static readonly Lazy<string> DataFolder = new(() => Migrate(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create)));

    public static string Folder => DataFolder.Value;

    public static string LocalFolder => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name)
        : Folder;

    internal static string Migrate(string root)
    {
        string target = Path.Combine(root, Name);
        string previous = Path.Combine(root, "RadioPlayout");
        if (Directory.Exists(target) || !Directory.Exists(previous)) return target;

        // Publish the copy only when complete. The original also remains available to the upstream app.
        string staging = target + "-migration-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            string defaultLibrary = Path.Combine(previous, LibraryFileName);
            if (File.Exists(defaultLibrary))
            {
                using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = defaultLibrary, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                db.Open();
                LibraryDb.CopySqlite(db, Path.Combine(staging, LibraryFileName));
            }
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            };
            foreach (string file in Directory.EnumerateFiles(previous, "*", options))
            {
                string relative = Path.GetRelativePath(previous, file);
                string key = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? relative.ToLowerInvariant() : relative;
                if (relative.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) || key is "pro-login.json" or
                    LibraryFileName or "library.db-wal" or "library.db-shm" or "library.db-journal") continue;
                string copy = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            Directory.Move(staging, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            if (Directory.Exists(target)) return target; // another suite app finished its copy first
            Console.Error.WriteLine($"Aertonn could not migrate its data into {target}: {ex.Message}");
            return previous; // continue with the existing data and retry on the next launch
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"Aertonn could not clean up {staging}: {ex.Message}"); }
        }
    }
}
