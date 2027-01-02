using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace MonitorSwitch.Mac;

/// <summary>
/// The screen that the Virtual Display Driver (https://github.com/VirtualDrivers/Virtual-Display-Driver) adds to Windows. The driver
/// always has it; it is a part of the desktop only while a tablet shows it, which needs no administrator.
/// </summary>
internal static unsafe class WindowsScreen
{
    public const string HardwareId = "MttVDD";

    [StructLayout(LayoutKind.Explicit, Size = 840)]
    private struct Device
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(4)] public fixed char Name[32];
        [FieldOffset(324)] public uint State;
        [FieldOffset(328)] public fixed char Id[128];
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(168)] public uint Bits;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int Rate;
    }

    private const uint Attached = 1, PositionField = 0x20, BitsField = 0x40000, SizeFields = 0x80000 | 0x100000, RateField = 0x400000;
    private const int Current = -1;

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int EnumDisplayDevicesW(string? device, int index, ref Device found, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int EnumDisplaySettingsExW(string device, int index, ref Mode mode, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string? device, Mode* mode, IntPtr window, uint flags, IntPtr more);

    private static List<(string Name, string Id, bool Attached)> Devices()
    {
        var all = new List<(string, string, bool)>();
        var device = new Device { Size = sizeof(Device) };
        for (int i = 0; EnumDisplayDevicesW(null, i, ref device, 0) != 0; i++)
        {
            all.Add((new string(device.Name), new string(device.Id), (device.State & Attached) != 0));
            device = new Device { Size = sizeof(Device) };
        }
        return all;
    }

    /// <summary>The name of the screen, such as \\.\DISPLAY5; null without the driver.</summary>
    public static string? Find() => Devices().FirstOrDefault(device => device.Id.Contains(HardwareId, StringComparison.OrdinalIgnoreCase)).Name;

    private static List<(int Width, int Height, int Rate)> Modes(string name)
    {
        var modes = new List<(int, int, int)>();
        var mode = new Mode { Size = (ushort)sizeof(Mode) };
        for (int i = 0; EnumDisplaySettingsExW(name, i, ref mode, 0) != 0; i++) modes.Add((mode.Width, mode.Height, mode.Rate));
        return modes;
    }

    /// <summary>Whether the driver offers the size of this tablet, held upright and across.</summary>
    public static bool HasSize(TabletPanel panel)
    {
        if (Find() is not { } name) return true;
        var modes = Modes(name);
        return modes.Count == 0 || modes.Any(mode => mode.Width == panel.Width && mode.Height == panel.Height) && modes.Any(mode => mode.Width == panel.Height && mode.Height == panel.Width);
    }

    /// <summary>Makes the screen a part of the desktop, at the place it had before or to the right of all others.</summary>
    /// <returns>Its name.</returns>
    public static string Attach(TabletPanel panel, int[]? place)
    {
        string name = Find() ?? throw new InvalidOperationException("没有虚拟显示器驱动。");
        var modes = Modes(name);
        if (modes.Count == 0) throw new InvalidOperationException("虚拟显示器驱动没有给出屏幕。请在 Virtual Driver Control 里看它是否在运行。");
        // Without the exact size the nearest shape, and of those the nearest size: the picture is made smaller or larger then.
        double shape = Math.Log((double)panel.Width / panel.Height);
        var best = modes.OrderBy(mode => mode.Width == panel.Width && mode.Height == panel.Height ? 0 : 1)
            .ThenBy(mode => Math.Round(Math.Abs(Math.Log((double)mode.Width / mode.Height) - shape), 2))
            .ThenBy(mode => Math.Abs((long)mode.Width * mode.Height - (long)panel.Width * panel.Height))
            .ThenBy(mode => Math.Abs(mode.Rate - 60)).First();
        var mode = new Mode
        {
            Size = (ushort)sizeof(Mode), Fields = PositionField | BitsField | SizeFields | RateField,
            Bits = 32, Width = best.Width, Height = best.Height, Rate = best.Rate,
        };
        // The only screen has to be at the origin.
        (mode.X, mode.Y) = !HasOther(name) ? (0, 0) : place is { Length: 2 } ? (place[0], place[1]) : (RightEdge(name), 0);
        Change(name, mode);
        return name;
    }

    private static bool HasOther(string except) => Devices().Any(device => device.Attached && device.Name != except);

    private static int RightEdge(string except)
    {
        int edge = 0;
        foreach (var device in Devices().Where(device => device.Attached && device.Name != except))
        {
            var mode = new Mode { Size = (ushort)sizeof(Mode) };
            if (EnumDisplaySettingsExW(device.Name, Current, ref mode, 0) != 0) edge = Math.Max(edge, mode.X + mode.Width);
        }
        return edge;
    }

    /// <summary>Takes the screen out of the desktop; Windows moves its windows to another one.</summary>
    /// <returns>The place it had, null when it was not there or is the only one, which stays.</returns>
    public static int[]? Detach()
    {
        if (Devices().FirstOrDefault(device => device.Id.Contains(HardwareId, StringComparison.OrdinalIgnoreCase)) is not { Name: { } name, Attached: true } || !HasOther(name)) return null;
        var mode = new Mode { Size = (ushort)sizeof(Mode) };
        int[]? place = EnumDisplaySettingsExW(name, Current, ref mode, 0) != 0 ? [mode.X, mode.Y] : null;
        // No size means: not a part of the desktop.
        Change(name, new Mode { Size = (ushort)sizeof(Mode), Fields = PositionField | SizeFields });
        return place;
    }

    private static void Change(string name, Mode mode)
    {
        const uint keep = 1, later = 0x10000000;
        int result = ChangeDisplaySettingsExW(name, &mode, IntPtr.Zero, keep | later, IntPtr.Zero);
        if (result == 0) result = ChangeDisplaySettingsExW(null, null, IntPtr.Zero, 0, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Windows 没有改变虚拟屏幕（{result}）。");
    }
}

/// <summary>
/// Whose screens the programs of this user see. Within a remote desktop these are only the ones of the remote computer, so the screen
/// for a tablet is out of reach, although its driver works.
/// </summary>
internal static class WindowsSession
{
    public const string ReturnArgument = "--return-to-console";

    [DllImport("kernel32")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

    private static int Own { get { using var process = Process.GetCurrentProcess(); return process.SessionId; } }

    /// <summary>Whether only the remote desktop hides the screen. Also true after it was closed, until somebody signs in at the computer.</summary>
    public static bool HidesScreen() => OperatingSystem.IsWindows() && Own != WTSGetActiveConsoleSessionId() && HasDriver();

    // The list of the screens does not tell it there, but that of the devices does.
    private static bool HasDriver()
    {
        if (!OperatingSystem.IsWindows()) return false;
        const string root = @"ROOT\DISPLAY";
        try
        {
            using var all = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + root);
            foreach (string name in all?.GetSubKeyNames() ?? [])
            {
                using var device = all!.OpenSubKey(name);
                if (device?.GetValue("HardwareID") is string[] ids && ids.Any(id => id.EndsWith(@"\" + WindowsScreen.HardwareId, StringComparison.OrdinalIgnoreCase))
                    && CM_Locate_DevNodeW(out _, $@"{root}\{name}", 0) == 0) return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;
    }

    /// <summary>The part that runs as administrator: shows what is open at the computer itself, which ends the remote desktop.</summary>
    public static int Return()
    {
        try
        {
            using var move = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tscon.exe"), [Own.ToString(), "/dest:console"]) { CreateNoWindow = true })!;
            move.WaitForExit();
            return move.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return 1; }
    }
}

/// <summary>What the Virtual Display Driver has to be told. Only an administrator can do that.</summary>
internal static class WindowsDriver
{
    public const string Page = "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/latest";
    public const string SizeArgument = "--screen-size";

    /// <summary>Starts this program once more as administrator, to tell the driver the size of the tablet. Windows asks the user first.</summary>
    /// <returns>Whether it was done.</returns>
    public static Task<bool> AskForSizeAsync(TabletPanel panel) => RunAsAdministratorAsync(SizeArgument, $"{panel.Width}x{panel.Height}");

    /// <summary>Starts this program once more as administrator for one task. Windows asks the user first.</summary>
    public static async Task<bool> RunAsAdministratorAsync(params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = true, Verb = "runas" });
            if (process == null) return false;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // the user said no
    }

    /// <summary>The part that runs as administrator: writes the size into the settings of the driver and starts its device again.</summary>
    public static int SetSize(string size)
    {
        try
        {
            if (size.Split('x') is not [var first, var second] || !int.TryParse(first, out int width) || !int.TryParse(second, out int height)
                || width is < 64 or > 8192 || height is < 64 or > 8192) return 2;
            if (!OperatingSystem.IsWindows()) return 2;
            string folder = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\MikeTheTech\VirtualDisplayDriver", "VDDPATH", null) as string ?? @"C:\VirtualDisplayDriver";
            string file = Path.Combine(folder, "vdd_settings.xml");
            var settings = File.Exists(file) ? XDocument.Load(file) : new XDocument(new XElement("vdd_settings", new XElement("monitors", new XElement("count", 1))));
            AddSize(settings, width, height);
            Directory.CreateDirectory(folder);
            settings.Save(file);
            using var restart = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/restart-device", "/deviceid", @"Root\" + WindowsScreen.HardwareId]) { CreateNoWindow = true })!;
            restart.WaitForExit();
            return restart.ExitCode;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or System.ComponentModel.Win32Exception) { return 1; }
    }

    internal static void AddSize(XDocument settings, int width, int height)
    {
        XElement Part(XElement parent, string name)
        {
            if (parent.Element(name) is { } found) return found;
            var made = new XElement(name);
            parent.Add(made);
            return made;
        }
        var root = settings.Root!;
        var sizes = Part(root, "resolutions");
        foreach (var (wide, high) in new[] { (width, height), (height, width) })
            if (!sizes.Elements("resolution").Any(one => (string?)one.Element("width") == wide.ToString() && (string?)one.Element("height") == high.ToString()))
                sizes.Add(new XElement("resolution", new XElement("width", wide), new XElement("height", high), new XElement("refresh_rate", 60)));
        // Windows then draws the pointer into the picture; otherwise it would be missing on the tablet.
        Part(Part(root, "cursor"), "HardwareCursor").Value = "false";
    }
}
