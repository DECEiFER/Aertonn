using System.Text.Json;
using Avalonia.Platform.Storage;
using Playout.Engine;

namespace Playout.App;

public partial class SettingsWindow
{
    TrackKind[] _themeTypes = [];
    Action? _showThemeType;

    void ConfigureAppearance()
    {
        if (_scope != SettingsScope.Station) return;

        _themeTypes = Enum.GetValues<TrackKind>().OrderBy(LibraryRow.TypeName).ToArray();
        ColourTypeBox.ItemsSource = _themeTypes.Select(LibraryRow.TypeName).ToArray();
        ColourTypeBox.SelectedIndex = 0;
        ColourTypeBox.SelectionChanged += (_, _) => _showThemeType?.Invoke();
        BuildColourRows();

        ImportThemeButton.Click += async (_, _) => await TransferTheme(import: true);
        ExportThemeButton.Click += async (_, _) => await TransferTheme(import: false);
    }

    async Task TransferTheme(bool import)
    {
        ImportThemeButton.IsEnabled = ExportThemeButton.IsEnabled = false;
        ThemeStatusText.Text = "";
        try
        {
            var storage = Storage;
            if (import ? !storage.CanOpen : !storage.CanSave) throw new NotSupportedException();
            string path = Directory.CreateDirectory(Path.Combine(AppSettings.DataFolder, "Themes")).FullName;
            using var folder = await storage.TryGetFolderFromPathAsync(path);
            var type = new FilePickerFileType(L.T("Aertonn themes")) { Patterns = [$"*.{AppearanceTheme.Extension}"] };

            if (import)
            {
                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = L.T("Import theme"),
                    SuggestedStartLocation = folder,
                    FileTypeFilter = [type],
                });
                using var file = files.FirstOrDefault();
                if (file == null) return;
                await using var stream = await file.OpenReadAsync();
                _colors = await AppearanceTheme.ImportAsync(stream);
                BuildColourRows();
                ThemeStatusText.Text = L.T("Theme imported. Save station settings to apply it.");
            }
            else
            {
                using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("Export theme"),
                    SuggestedStartLocation = folder,
                    SuggestedFileName = $"Aertonn.{AppearanceTheme.Extension}",
                    DefaultExtension = AppearanceTheme.Extension,
                    FileTypeChoices = [type],
                    ShowOverwritePrompt = true,
                });
                if (file == null) return;
                await using (var stream = await file.OpenWriteAsync())
                {
                    if (stream.CanSeek) stream.SetLength(0);
                    await using var writer = new StreamWriter(stream, leaveOpen: true);
                    await writer.WriteAsync(AppearanceTheme.Export(_colors));
                }
                ThemeStatusText.Text = L.T("Theme exported.");
            }
        }
        catch (JsonException)
        {
            ThemeStatusText.Text = L.T("This file is not a supported Aertonn theme.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ThemeStatusText.Text = import ? L.T("Could not read the theme file.") : L.T("Could not save the theme file.");
        }
        finally
        {
            ImportThemeButton.IsEnabled = ExportThemeButton.IsEnabled = true;
        }
    }
}
