using Playout.Engine;

// The original FLACs are supplied in a private fixture folder. The expected ranges are from
// the first clear vocal in each recording, including spoken words and opening pickups.
static class VocalRegressions
{
    static readonly (string File, double Earliest, double Latest)[] Cases =
    [
        ("Elton John - Ho! Ho! Ho! (Who'd Be A Turkey At Christmas).flac", 15.1, 16.0),
        ("Christmas Players - Chanukah Song (Hanukah Song) [Made Famous By Adam Sandler].flac", 5.8, 6.6),
        ("Don Diablo - Generations.flac", 31.3, 32.4),
        ("Steps - Stomp.flac", 21.7, 22.7),
        ("Rachel Stevens - Sweet Dreams My LA Ex (Radio Edit).flac", 15.5, 16.7),
        ("The Hooters - All You Zombies.flac", 67.7, 68.6),
    ];

    internal static int Run(string directory)
    {
        int failures = 0;
        foreach (var (file, earliest, latest) in Cases)
        {
            string path = Path.Combine(directory, file);
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"FAIL: {path} is missing.");
                failures++;
                continue;
            }

            var cues = AudioProbe.AnalyzeCuePoints(path);
            bool passed = cues?.Intro is { } intro && intro >= earliest && intro <= latest;
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {file} | Cue In {cues?.CueIn ?? 0:0.00}s | " +
                $"Intro 1 {cues?.Intro?.ToString("0.00") ?? "missing"} | expected {earliest:0.00}–{latest:0.00}s");
            if (!passed) failures++;
        }
        return failures == 0 ? 0 : 1;
    }
}
