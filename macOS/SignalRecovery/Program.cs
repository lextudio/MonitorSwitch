using System.Runtime.InteropServices;

// A separate process owns the recovery timer, so closing the UI does not cancel it.
if (!OperatingSystem.IsMacOS() || args.Length != 1 || !Guid.TryParse(args[0], out var selected))
{
    Write("Recovery.UnknownDisplay");
    return 1;
}

const string cg = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
var ids = new uint[32];
if (Native.CGGetActiveDisplayList(32, ids, out uint count) != 0) { Write("Recovery.NoList"); return 1; }
uint target = 0;
bool hasBuiltin = false;
for (int i = 0; i < count; i++)
{
    uint id = ids[i];
    if (Native.CGDisplayIsBuiltin(id) != 0) hasBuiltin = true;
    if (Guid.TryParse(Native.DisplayUuid(id), out Guid uuid) && uuid == selected) target = id;
}
if (target == 0 || Native.CGDisplayIsBuiltin(target) != 0 || !hasBuiltin || count < 2)
{
    Write("Recovery.NotSafe");
    return 1;
}
if (!NativeLibrary.TryLoad(cg, out var library) || !NativeLibrary.TryGetExport(library, "CGSConfigureDisplayEnabled", out var symbol))
{
    Write("Recovery.NotSupported");
    return 1;
}
var setEnabled = Marshal.GetDelegateForFunctionPointer<Native.ConfigureEnabled>(symbol);
int Configure(bool enabled)
{
    int error = Native.CGBeginDisplayConfiguration(out var config);
    if (error != 0) return error;
    error = setEnabled(config, target, enabled);
    if (error != 0) { Native.CGCancelDisplayConfiguration(config); return error; }
    return Native.CGCompleteDisplayConfiguration(config, 0); // for this session, never persist
}
Write("Recovery.Releasing");
int disabled = Configure(false);
if (disabled != 0) { Write($"Recovery.NotReleased\t{disabled}"); return 1; }
bool restored = false;
try { await Task.Delay(TimeSpan.FromSeconds(8)); }
finally
{
    int error = -1;
    for (int i = 0; i < 10; i++)
    {
        error = Configure(true);
        if (error == 0 && Native.CGDisplayIsActive(target) != 0) break;
        await Task.Delay(TimeSpan.FromSeconds(2));
    }
    restored = error == 0 && Native.CGDisplayIsActive(target) != 0;
    Write(restored
        ? "Recovery.Back"
        : $"Recovery.NotBack\t{error}");
}
return restored ? 0 : 1;

// The window has the texts in the language of the user: this tells it only their names, see Languages/Texts.resx, and after a tab what belongs in them.
static void Write(string message) { try { Console.WriteLine(message); Console.Out.Flush(); } catch (IOException) { } }

internal static class Native
{
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int ConfigureEnabled(IntPtr config, uint display, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(CG)] internal static extern int CGGetActiveDisplayList(uint max, [Out] uint[] displays, out uint count);
    [DllImport(CG)] internal static extern uint CGDisplayIsBuiltin(uint id);
    [DllImport(CG)] internal static extern uint CGDisplayIsActive(uint id);
    [DllImport("/System/Library/Frameworks/ColorSync.framework/ColorSync")] internal static extern IntPtr CGDisplayCreateUUIDFromDisplayID(uint id);
    [DllImport(CG)] internal static extern int CGBeginDisplayConfiguration(out IntPtr config);
    [DllImport(CG)] internal static extern int CGCompleteDisplayConfiguration(IntPtr config, int option);
    [DllImport(CG)] internal static extern int CGCancelDisplayConfiguration(IntPtr config);
    [DllImport(CF)] private static extern IntPtr CFUUIDCreateString(IntPtr allocator, IntPtr uuid);
    [DllImport(CF)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, int length, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);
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
