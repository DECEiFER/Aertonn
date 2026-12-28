using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// The vendor SDK is x86. Its callbacks and commands stay in this process.
static class Program
{
    const int Switches = 0x22, ChannelOn = 0x60, Cue = 0x61, Fader = 0x62, Mic = 0x66, ChannelStart = 0x6A;
    static readonly int[] Requests = { 0x20, ChannelOn, Cue, Fader, Mic, ChannelStart };
    static readonly ActionCallback Callback = Receive;

    [StructLayout(LayoutKind.Sequential)]
    struct CallbackData
    {
        public int Id, Type;
        public IntPtr Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ActionCallback(IntPtr callback, IntPtr user);

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length != 4 || !ushort.TryParse(args[2], out var receive) || receive == 0 ||
            !ushort.TryParse(args[3], out var send) || send == 0) return 2;
        try
        {
            string path = Path.GetFullPath(args[0]);
            if (!File.Exists(path)) throw new FileNotFoundException("Choose the D&R SDK airlite.dll.", path);
            // Preload the explicitly selected vendor library and resolve only its documented exports.
            IntPtr library = LoadLibraryEx(path, IntPtr.Zero, 0x00000100 | 0x00000800);
            if (library == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try { Run(library, args[1], receive, send); }
            finally { FreeLibrary(library); }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    static void Run(IntPtr library, string host, ushort receive, ushort send)
    {
        T Export<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(GetProcAddress(library, name));
        var open = Export<Open>("airlite_open");
        var close = Export<HandleCommand>("airlite_close");
        var register = Export<Register>("airlite_register_callback");
        var unregister = Export<HandleCommand>("airlite_unregister_callback");
        var request = Export<Request>("airlite_request");
        var led = Export<Led>("airlite_ctrl_led");
        IntPtr handle = open(host, receive, send);
        if (handle == IntPtr.Zero) throw new InvalidOperationException("The Airlite SDK could not open the UDP connection.");
        try
        {
            if (register(handle, Callback, IntPtr.Zero) != 0)
                throw new InvalidOperationException("The Airlite SDK could not register its callback.");
            var controlledButtons = new bool[16];
            try
            {
                string? command;
                while ((command = Console.ReadLine()) != null)
                {
                    if (command == "sync")
                    {
                        foreach (int id in Requests) request(handle, id);
                    }
                    else
                    {
                        var parts = command.Split(' ');
                        if (parts.Length == 3 && parts[0] == "led" &&
                            int.TryParse(parts[1], out int button) && button >= 0 && button < controlledButtons.Length &&
                            int.TryParse(parts[2], out int color) && color >= 0 && color <= 2)
                        {
                            led(handle, button, color);
                            controlledButtons[button] = true;
                        }
                    }
                }
            }
            finally
            {
                // The desk keeps its last LED state after the SDK closes. Clear only the buttons we drove.
                try
                {
                    for (int button = 0; button < controlledButtons.Length; button++)
                        if (controlledButtons[button]) led(handle, button, 0);
                }
                finally { unregister(handle); }
            }
        }
        finally { close(handle); }
    }

    static void Receive(IntPtr data, IntPtr _)
    {
        if (data == IntPtr.Zero) return;
        try
        {
            var message = Marshal.PtrToStructure<CallbackData>(data);
            if (message.Data == IntPtr.Zero || (message.Type != 0 && message.Type != 1)) return;
            int bits;
            switch (message.Id)
            {
                case Switches: bits = (ushort)Marshal.ReadInt16(message.Data); break;
                case Mic: bits = Marshal.ReadInt32(message.Data) == 1 ? 1 : 0; break;
                case ChannelOn:
                case Cue:
                case Fader:
                case ChannelStart:
                    bits = 0;
                    for (int i = 0; i < 8; i++)
                        if (Marshal.ReadInt32(message.Data, i * sizeof(int)) == 1) bits |= 1 << i;
                    break;
                default: return;
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", message.Id, message.Type, bits));
        }
        catch (IOException) { }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr Open([MarshalAs(UnmanagedType.LPStr)] string host, ushort receive, ushort send);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int HandleCommand(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Register(IntPtr handle, ActionCallback callback, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Request(IntPtr handle, int id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Led(IntPtr handle, int button, int color);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr library, string name);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr library);
}
