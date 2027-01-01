using System.Runtime.InteropServices;

namespace MonitorSwitch.Mac;

/// <summary>
/// A screen of this Mac that exists only in its memory. It uses classes of CoreGraphics that Apple does not document, so a later
/// macOS can take them away. The screen is gone when this is disposed, or when the program ends.
/// </summary>
internal sealed unsafe class VirtualScreen : IDisposable
{
    [DllImport(Apple.CoreGraphics)] private static extern IntPtr CGDisplayCopyAllDisplayModes(uint display, IntPtr options);
    [DllImport(Apple.CoreGraphics)] private static extern IntPtr CGDisplayCopyDisplayMode(uint display);
    [DllImport(Apple.CoreGraphics)] private static extern int CGDisplaySetDisplayMode(uint display, IntPtr mode, IntPtr options);
    [DllImport(Apple.CoreGraphics)] private static extern nint CGDisplayModeGetWidth(IntPtr mode);
    [DllImport(Apple.CoreGraphics)] private static extern nint CGDisplayModeGetHeight(IntPtr mode);
    [DllImport(Apple.CoreGraphics)] private static extern nint CGDisplayModeGetPixelWidth(IntPtr mode);

    private readonly int width, height, scale;
    private IntPtr display;

    public uint Id { get; }

    /// <param name="width">The size in pixels; the desktop on it is half as large at a <paramref name="scale"/> of 2.</param>
    /// <param name="serial">The same for the same tablet, so macOS remembers where the user has put its screen.</param>
    public VirtualScreen(string name, int width, int height, int scale, uint serial)
    {
        (this.width, this.height, this.scale) = (width / scale, height / scale, scale);
        IntPtr pool = Apple.objc_autoreleasePoolPush(), plan = IntPtr.Zero, mode = IntPtr.Zero, settings = IntPtr.Zero;
        try
        {
            NativeLibrary.Load(Apple.CoreGraphics);
            plan = Apple.New("CGVirtualDisplayDescriptor");
            Apple.Call(plan, "setQueue:", NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_dispatch_main_q"));
            Apple.Call(plan, "setName:", Apple.Text(name));
            Apple.Call(plan, "setMaxPixelsWide:", (IntPtr)width);
            Apple.Call(plan, "setMaxPixelsHigh:", (IntPtr)height);
            const double perInch = 264; // of an iPad
            Apple.Call(plan, "setSizeInMillimeters:", new AppleSize { Width = width / perInch * 25.4, Height = height / perInch * 25.4 });
            Apple.Call(plan, "setVendorID:", (IntPtr)0x4D53);
            Apple.Call(plan, "setProductID:", (IntPtr)0x5442);
            Apple.Call(plan, "setSerialNum:", (IntPtr)serial);
            display = Apple.Call(Apple.Call(Apple.Class("CGVirtualDisplay"), "alloc"), "initWithDescriptor:", plan);
            if (display == IntPtr.Zero) throw new InvalidOperationException("macOS 没有建立虚拟屏幕。");
            mode = Apple.Call(Apple.Call(Apple.Class("CGVirtualDisplayMode"), "alloc"), "initWithWidth:height:refreshRate:", (nuint)this.width, (nuint)this.height, 60.0);
            settings = Apple.New("CGVirtualDisplaySettings");
            Apple.Call(settings, "setHiDPI:", scale > 1 ? 1 : 0);
            Apple.Call(settings, "setModes:", Apple.Call(Apple.Class("NSArray"), "arrayWithObject:", mode));
            if ((byte)Apple.Call(display, "applySettings:", settings) == 0) throw new InvalidOperationException("macOS 不接受这个虚拟屏幕的大小。");
            Id = (uint)Apple.Call(display, "displayID");
        }
        catch { Dispose(); throw; }
        finally
        {
            Apple.Release(settings); Apple.Release(mode); Apple.Release(plan);
            Apple.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// Puts the screen into its sharp mode. macOS can start it in another one, or go back to one it remembers a little later, so
    /// this is asked again from time to time. True when it is in that mode.
    /// </summary>
    public bool KeepMode()
    {
        IntPtr now = CGDisplayCopyDisplayMode(Id);
        bool good = now != IntPtr.Zero && IsWanted(now);
        Apple.Release(now);
        if (good) return true;
        IntPtr options = Apple.Dictionary(Apple.Constant(Apple.CoreGraphics, "kCGDisplayShowDuplicateLowResolutionModes"), Apple.True);
        IntPtr modes = CGDisplayCopyAllDisplayModes(Id, options);
        Apple.Release(options);
        if (modes == IntPtr.Zero) return false;
        try
        {
            nint count = Apple.Call(modes, "count");
            for (nint i = 0; i < count; i++)
                if (Apple.Call(modes, "objectAtIndex:", i) is var mode && IsWanted(mode)) return CGDisplaySetDisplayMode(Id, mode, IntPtr.Zero) == 0;
            return false;
        }
        finally { Apple.Release(modes); }
    }

    private bool IsWanted(IntPtr mode) => CGDisplayModeGetWidth(mode) == width && CGDisplayModeGetHeight(mode) == height && CGDisplayModeGetPixelWidth(mode) == width * scale;

    public void Dispose()
    {
        Apple.Release(display);
        display = IntPtr.Zero;
    }
}
