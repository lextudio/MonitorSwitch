using System.Runtime.InteropServices;

// Takes a display off the desktop of this Mac and puts it back. It is a process of its own, as the display would stay away when the
// program that asked for it crashes: this one sees then that its input has ended.
//
//   SignalRecovery <UUID of the display>
//   SignalRecovery <UUID of the display> <number>    only puts it back, when the first one was killed: nothing else does it then
//
// It says "off" and, after a tab, the number of the display once it is off, and "on" when it is back, for whatever reason. It is put back
// when the input ends or has a line in it, when this process is asked to end, and when no other screen is left. Instead of "off" it says
// the name of a text when it cannot, see Languages/Texts.resx, and after a tab what belongs in it.
if (!OperatingSystem.IsMacOS() || args.Length is not (1 or 2) || !Guid.TryParse(args[0], out var selected)) { Write("Release.UnknownDisplay"); return 1; }

uint number = 0;
if (args.Length == 2 && !uint.TryParse(args[1], out number)) { Write("Release.UnknownDisplay"); return 1; }
bool onlyBack = args.Length == 2;
// A display that is off is in no list.
uint target = onlyBack ? number : Native.Online().FirstOrDefault(id => Guid.TryParse(Native.DisplayUuid(id), out var uuid) && uuid == selected);
if (target == 0 || !onlyBack && Native.CGDisplayIsBuiltin(target) != 0) { Write("Release.UnknownDisplay"); return 1; }
if (!onlyBack && !HasOther()) { Write("Release.OnlyScreen"); return 1; }
if (!NativeLibrary.TryLoad(Native.CG, out var library) || !NativeLibrary.TryGetExport(library, "CGSConfigureDisplayEnabled", out var symbol)) { Write("Release.NotSupported"); return 1; }
var setEnabled = Marshal.GetDelegateForFunctionPointer<Native.ConfigureEnabled>(symbol);

using var wake = new SemaphoreSlim(0);
bool ends = false;
void End() { ends = true; wake.Release(); }
// Registered before the display goes, so that no signal finds this process without them.
var signals = new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP, PosixSignal.SIGQUIT }.Select(signal => PosixSignalRegistration.Create(signal, context => { context.Cancel = true; End(); })).ToList();

if (!onlyBack)
{
    int refused = Configure(false);
    if (refused != 0) { Write($"Release.Refused\t{refused}"); return 1; }
    for (int i = 0; i < 30 && IsBack(); i++) await Task.Delay(100); // the list can be late
    Write($"off\t{target}");
    new Thread(() => { try { Console.In.ReadLine(); } catch (IOException) { } End(); }) { IsBackground = true }.Start();

    int alone = 0;
    while (!ends && !IsBack())
    {
        await wake.WaitAsync(TimeSpan.FromSeconds(1));
        // Twice, as macOS can have no active screen for a moment while it changes them.
        alone = HasOther() ? 0 : alone + 1;
        if (alone >= 2) break;
    }
}
// As long as it takes: nothing else brings the display back.
for (int i = 0; !IsBack() && i < (onlyBack ? 10 : 200); i++)
{
    Configure(true);
    for (int wait = 0; wait < 10 && !IsBack(); wait++) await Task.Delay(100);
    if (i > 10) await Task.Delay(TimeSpan.FromSeconds(3));
}
GC.KeepAlive(signals);
if (!IsBack()) return 1;
Write("on");
return 0;

// It has another number after the cable was out.
bool IsBack() => Native.Active().Any(id => id == target || Guid.TryParse(Native.DisplayUuid(id), out var uuid) && uuid == selected);

// The screen for a tablet does not count: it goes together with the tablet.
bool HasOther() => Native.Active().Any(id => id != target && Native.CGDisplayVendorNumber(id) != Native.OwnVendor);

int Configure(bool enabled)
{
    int error = Native.CGBeginDisplayConfiguration(out var config);
    if (error != 0) return error;
    error = setEnabled(config, target, enabled);
    if (error != 0) { Native.CGCancelDisplayConfiguration(config); return error; }
    return Native.CGCompleteDisplayConfiguration(config, 0); // kCGConfigureForAppOnly, never for longer
}

static void Write(string message) { try { Console.WriteLine(message); Console.Out.Flush(); } catch (IOException) { } }

internal static class Native
{
    internal const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    internal const uint OwnVendor = 0x4D53; // see Tablets/VirtualScreen.cs
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int ConfigureEnabled(IntPtr config, uint display, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(CG)] private static extern int CGGetActiveDisplayList(uint max, [Out] uint[] displays, out uint count);
    [DllImport(CG)] private static extern int CGGetOnlineDisplayList(uint max, [Out] uint[] displays, out uint count);
    [DllImport(CG)] internal static extern uint CGDisplayIsBuiltin(uint id);
    [DllImport(CG)] internal static extern uint CGDisplayVendorNumber(uint id);
    [DllImport("/System/Library/Frameworks/ColorSync.framework/ColorSync")] private static extern IntPtr CGDisplayCreateUUIDFromDisplayID(uint id);
    [DllImport(CG)] internal static extern int CGBeginDisplayConfiguration(out IntPtr config);
    [DllImport(CG)] internal static extern int CGCompleteDisplayConfiguration(IntPtr config, int option);
    [DllImport(CG)] internal static extern int CGCancelDisplayConfiguration(IntPtr config);
    [DllImport(CF)] private static extern IntPtr CFUUIDCreateString(IntPtr allocator, IntPtr uuid);
    [DllImport(CF)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, int length, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);
    internal static uint[] Active() { var ids = new uint[32]; return CGGetActiveDisplayList(32, ids, out uint count) == 0 ? ids[..(int)count] : []; }
    internal static uint[] Online() { var ids = new uint[32]; return CGGetOnlineDisplayList(32, ids, out uint count) == 0 ? ids[..(int)count] : []; }
    internal static string DisplayUuid(uint id)
    {
        IntPtr uuid = CGDisplayCreateUUIDFromDisplayID(id);
        if (uuid == IntPtr.Zero) return "";
        IntPtr text = CFUUIDCreateString(IntPtr.Zero, uuid); CFRelease(uuid);
        if (text == IntPtr.Zero) return "";
        var buffer = new byte[128];
        try { return CFStringGetCString(text, buffer, buffer.Length, 0x08000100) ? System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0') : ""; }
        finally { CFRelease(text); }
    }
}
