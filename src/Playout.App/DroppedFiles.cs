using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Playout.Library;

namespace Playout.App;

static class DroppedFiles
{
    public static bool HasPaths(IDataTransfer data) => data.Contains(AudioFiles.DragFormat) || data.Contains(DataFormat.File);

    public static string[] Paths(IDataTransfer data) => data.TryGetValue(AudioFiles.DragFormat)
        ?? data.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];

    public static string[] Expand(IEnumerable<string> paths) =>
        AudioFiles.Expand(paths).Distinct(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase).ToArray();

    public static Task<IReadOnlyList<string>?> Import(Window owner, LibraryDb db, IReadOnlyList<string> files, long? categoryId = null) =>
        new FileImportWindow(db, files, categoryId).ShowDialog<IReadOnlyList<string>?>(owner);

    public static void Notify(Window owner, string message)
    {
        var notices = Managers.GetValue(owner, w => new WindowNotificationManager(w)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 3,
        });
        notices.Show(new Notification(L.T("Library"), message));
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, WindowNotificationManager> Managers = new();
}
