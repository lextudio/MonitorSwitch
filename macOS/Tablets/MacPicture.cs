using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

/// <summary>A virtual screen of this Mac, recorded, packed and sent to a tablet.</summary>
internal sealed class MacPicture : ITabletPicture
{
    private readonly TabletLink link;
    private readonly Dispatcher dispatcher;
    private readonly PictureEncoder encoder;
    private readonly object gate = new();
    private VirtualScreen? screen;
    private ScreenRecorder? recorder;
    private Timer? drawing;
    // The newest picture. It is kept, as a screen on which nothing moves gives no more.
    private IntPtr newest;
    private bool fresh, whole = true, disposed;
    private int underway;

    private MacPicture(TabletPanel panel, TabletLink link, Dispatcher dispatcher)
    {
        (this.link, this.dispatcher) = (link, dispatcher);
        encoder = new PictureEncoder(panel.Width, panel.Height, Packed);
    }

    /// <param name="dispatcher">Of the main thread, which macOS wants for screens.</param>
    public static async Task<ITabletPicture> StartAsync(Tablet tablet, TabletPanel panel, TabletLink link, Dispatcher dispatcher, Action<string> failed)
    {
        var picture = new MacPicture(panel, link, dispatcher);
        try
        {
            if (TestTablet.DrawnPicture) picture.Draw(panel);
            else
            {
                if (!ScreenRecorder.IsAllowed) throw new UnauthorizedAccessException("没有录屏权限。请在“系统设置 › 隐私与安全性 › 屏幕与系统音频录制”里允许 MonitorSwitch，然后重新打开它。");
                picture.screen = await dispatcher.InvokeAsync(() => new VirtualScreen(tablet.Name, panel.Width, panel.Height, panel.Scale, Serial(tablet.Id)));
                for (int i = 0; i < 15 && !await dispatcher.InvokeAsync(picture.screen.KeepMode); i++) await Task.Delay(200);
                picture.recorder = await ScreenRecorder.StartAsync(picture.screen.Id, panel.Width, panel.Height, picture.Show, failed);
            }
            return picture;
        }
        catch { await picture.DisposeAsync(); throw; }
    }

    // FNV-1a: the same on every start, which GetHashCode is not.
    private static uint Serial(string id)
    {
        uint hash = 2166136261;
        foreach (char letter in id) hash = (hash ^ letter) * 16777619;
        return hash == 0 ? 1 : hash;
    }

    private void Show(IntPtr buffer)
    {
        lock (gate)
        {
            if (disposed) return;
            Apple.CFRetain(buffer);
            Apple.Release(newest);
            (newest, fresh) = (buffer, true);
            Pack();
        }
    }

    // A slow network drops pictures before they are packed: each packed one needs those before it.
    private void Pack()
    {
        const int most = 2;
        if (disposed || newest == IntPtr.Zero || !fresh && !whole || underway >= most) return;
        bool complete = whole;
        (fresh, whole) = (false, false);
        underway++;
        if (encoder.Encode(newest, complete)) return;
        (underway, whole) = (underway - 1, true);
    }

    private void Packed(byte[]? data)
    {
        if (data != null) link.SendPicture(data, () => Sent(false));
        else Sent(true);
    }

    private void Sent(bool failed)
    {
        // Not from inside the encoder, which can hold its own lock here.
        ThreadPool.QueueUserWorkItem(_ => { lock (gate) { underway--; whole |= failed; if (!failed) Pack(); } });
    }

    public void SendWhole() { lock (gate) { whole = true; Pack(); } }

    public void Look()
    {
        if (screen is { } shown) dispatcher.BeginInvoke(() => { if (!disposed) shown.KeepMode(); });
        lock (gate) Pack();
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate) disposed = true;
        if (drawing != null) await drawing.DisposeAsync();
        if (recorder != null) await recorder.DisposeAsync();
        // Outside the lock: it waits for pictures that are on their way.
        await Task.Run(encoder.Dispose);
        lock (gate) { Apple.Release(newest); newest = IntPtr.Zero; }
        if (screen != null) await dispatcher.InvokeAsync(screen.Dispose);
    }

    [DllImport(Apple.CoreVideo)] private static extern int CVPixelBufferCreate(IntPtr allocator, nint width, nint height, uint format, IntPtr options, out IntPtr buffer);
    [DllImport(Apple.CoreVideo)] private static extern int CVPixelBufferLockBaseAddress(IntPtr buffer, ulong flags);
    [DllImport(Apple.CoreVideo)] private static extern int CVPixelBufferUnlockBaseAddress(IntPtr buffer, ulong flags);
    [DllImport(Apple.CoreVideo)] private static extern IntPtr CVPixelBufferGetBaseAddressOfPlane(IntPtr buffer, nint plane);
    [DllImport(Apple.CoreVideo)] private static extern nint CVPixelBufferGetBytesPerRowOfPlane(IntPtr buffer, nint plane);

    // For tests: a bar that moves over grey, ten times a second.
    private unsafe void Draw(TabletPanel panel)
    {
        int step = 0;
        drawing = new Timer(_ =>
        {
            if (CVPixelBufferCreate(IntPtr.Zero, panel.Width, panel.Height, ScreenRecorder.PixelFormat, IntPtr.Zero, out IntPtr buffer) != 0) return;
            CVPixelBufferLockBaseAddress(buffer, 0);
            for (int plane = 0; plane < 2; plane++)
            {
                byte* row = (byte*)CVPixelBufferGetBaseAddressOfPlane(buffer, plane);
                nint length = CVPixelBufferGetBytesPerRowOfPlane(buffer, plane);
                for (int y = 0; y < panel.Height / (plane + 1); y++, row += length)
                {
                    new Span<byte>(row, panel.Width).Fill(128);
                    if (plane == 0) new Span<byte>(row + step * 40 % (panel.Width - 80), 80).Fill(235);
                }
            }
            step++;
            CVPixelBufferUnlockBaseAddress(buffer, 0);
            Show(buffer);
            Apple.Release(buffer);
        }, null, 0, 100);
    }
}
