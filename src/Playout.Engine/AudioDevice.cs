using ManagedBass;

namespace Playout.Engine;

/// <summary>A device's display name and, on Windows, its endpoint ID.</summary>
public sealed record AudioDevice(string Name, string? Id = null)
{
    public override string ToString() => Name;

    public static AudioDevice? Find(IEnumerable<AudioDevice> choices, string? name, string? id)
    {
        AudioDevice? byName = null;
        foreach (var device in choices)
        {
            if (!string.IsNullOrEmpty(id) && string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase)) return device;
            if (byName == null && !string.IsNullOrEmpty(name) && device.Name == name) byName = device;
        }
        return byName;
    }

    internal static IEnumerable<(int Index, AudioDevice Device, bool IsDefault)> Enumerate(bool input)
    {
        for (int i = input ? 0 : 1; ; i++)
        {
            DeviceInfo info;
            if (!(input ? Bass.RecordGetDeviceInfo(i, out info) : Bass.GetDeviceInfo(i, out info))) yield break;
            if (info.IsEnabled)
                yield return (i, new AudioDevice(info.Name, OperatingSystem.IsWindows() ? info.Driver : null), info.IsDefault);
        }
    }

    internal static int ResolveIndex(bool input, string? name, string? id)
    {
        var choices = Enumerate(input).ToArray();
        var selected = Find(choices.Select(choice => choice.Device), name, id);
        if (selected != null) return choices.First(choice => ReferenceEquals(choice.Device, selected)).Index;
        foreach (var choice in choices)
            if (choice.IsDefault) return choice.Index;
        return input ? (choices.Length == 0 ? -1 : choices[0].Index) : 1;
    }
}
