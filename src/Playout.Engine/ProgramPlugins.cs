using System.Runtime.InteropServices;
using ManagedBass;

namespace Playout.Engine;

/// <summary>Optional Windows x64 VST2 effects on the software Program bus.</summary>
public sealed class ProgramPlugins : IDisposable
{
    public const string HostFile = "bass_vst.dll";
    const uint UnicodePath = 0x80000000;
    readonly int _program;
    readonly nint _library;
    readonly RemoveDsp _remove;
    readonly List<int> _handles = new();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int SetDsp(int channel, [MarshalAs(UnmanagedType.LPWStr)] string dllFile, uint flags, int priority);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    delegate bool RemoveDsp(int channel, int vstHandle);

    public static IReadOnlyList<string> Available(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>()
            .Where(name => Path.GetExtension(name).Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(HostFile, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static ProgramPlugins? Open(int program, string folder, IReadOnlyCollection<string> enabled, Action<string> log)
    {
        if (enabled.Count == 0 || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        try { return new ProgramPlugins(program, folder, enabled, log); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException)
        {
            log(L.F("Program DSP host unavailable: {0}", ex.Message));
            return null;
        }
    }

    ProgramPlugins(int program, string folder, IReadOnlyCollection<string> enabled, Action<string> log)
    {
        _program = program;
        var plugins = Available(folder).Where(name => enabled.Contains(name, StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var name in enabled.Except(plugins, StringComparer.OrdinalIgnoreCase))
            log(L.F("Program DSP plug-in not found: {0}", name));
        if (plugins.Length == 0)
        {
            _remove = (_, _) => false;
            return;
        }
        _library = NativeLibrary.Load(Path.Combine(folder, HostFile));
        try
        {
            var set = Marshal.GetDelegateForFunctionPointer<SetDsp>(NativeLibrary.GetExport(_library, "BASS_VST_ChannelSetDSP"));
            _remove = Marshal.GetDelegateForFunctionPointer<RemoveDsp>(NativeLibrary.GetExport(_library, "BASS_VST_ChannelRemoveDSP"));
            // BASS runs higher priorities first. All effects precede the built-in processor and the live gate.
            int priority = plugins.Length;
            foreach (var name in plugins)
            {
                int handle = set(program, Path.Combine(folder, name), UnicodePath, priority--);
                if (handle != 0) _handles.Add(handle);
                else log(L.F("Program DSP plug-in could not load: {0} ({1})", name, Bass.LastError));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (int handle in _handles) _remove(_program, handle);
        _handles.Clear();
        if (_library != 0) NativeLibrary.Free(_library);
    }
}
