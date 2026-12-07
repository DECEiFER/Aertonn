namespace Playout.App;

/// <summary>
/// The user manual (PDF), installed next to the program: Aertonn-Manual-PT.pdf in Portuguese, Aertonn-Manual.pdf in
/// English (and for the languages without their own). On Linux also in /usr/share/doc/radio-playout.
/// </summary>
static class Manual
{
    public static string? Find()
    {
        string language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; // as Localization.Load set it
        string suffix = language.ToUpperInvariant();
        string[] names = language == "en" ? ["Aertonn-Manual.pdf", "Sintoniza-Manual.pdf"]
            : [$"Aertonn-Manual-{suffix}.pdf", $"Sintoniza-Manual-{suffix}.pdf", "Aertonn-Manual.pdf", "Sintoniza-Manual.pdf"];
        string[] folders = [AppContext.BaseDirectory, "/usr/share/doc/radio-playout"];
        return names.SelectMany(n => folders.Select(f => Path.Combine(f, n))).FirstOrDefault(File.Exists);
    }
}
