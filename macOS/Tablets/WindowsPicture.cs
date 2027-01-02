using System.Diagnostics;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace MonitorSwitch.Mac;

/// <summary>The virtual screen of Windows, copied, packed and sent to a tablet. One thread does all of it on the graphics card.</summary>
internal sealed class WindowsPicture : ITabletPicture
{
    private readonly TabletPanel panel;
    private readonly TabletLink link;
    private readonly string screen;
    private readonly Action<int[]> left;
    private readonly Action<string> failed;
    private readonly TaskCompletionSource begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private volatile bool stopped, whole = true;
    private int underway;

    private WindowsPicture(TabletPanel panel, TabletLink link, string screen, Action<int[]> left, Action<string> failed)
    {
        (this.panel, this.link, this.screen, this.left, this.failed) = (panel, link, screen, left, failed);
        thread = new Thread(Run) { IsBackground = true, Name = "Tablet picture" };
    }

    /// <param name="place">Where the screen was on the desktop.</param>
    /// <param name="left">Gets the place when the screen goes away, on any thread.</param>
    public static async Task<ITabletPicture> StartAsync(TabletPanel panel, TabletLink link, int[]? place, Action<int[]> left, Action<string> failed)
    {
        string screen = await Task.Run(() => WindowsScreen.Attach(panel, place));
        Trace.WriteLine($"MonitorSwitch tablet: {screen} is on the desktop for {panel.Width}x{panel.Height}");
        var picture = new WindowsPicture(panel, link, screen, left, failed);
        picture.thread.Start();
        try { await picture.begun.Task; }
        catch { await picture.DisposeAsync(); throw; }
        return picture;
    }

    public void SendWhole() => whole = true;
    public void Look() { }

    private void Run()
    {
        long since = Environment.TickCount64;
        while (!stopped)
        {
            try
            {
                using var copier = new Copier(panel, screen, Packed);
                Interlocked.Exchange(ref underway, 0);
                whole = true;
                if (begun.TrySetResult()) Trace.WriteLine("MonitorSwitch tablet: the capture and the encoder run");
                while (!stopped)
                {
                    // A slow network drops pictures before they are packed: each packed one needs those before it.
                    const int most = 2;
                    copier.Work(Volatile.Read(ref underway) > 0);
                    if (Volatile.Read(ref underway) >= most || !copier.CanEncode || !copier.IsFresh && !whole) continue;
                    bool complete = whole;
                    whole = false;
                    Interlocked.Increment(ref underway);
                    copier.Encode(complete);
                }
            }
            // Windows takes the screen away while it changes the displays, asks for an administrator or is locked. It comes back.
            catch (Exception exception) when (exception is SharpGenException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Trace.WriteLine("MonitorSwitch tablet: " + exception.Message);
                if (!begun.Task.IsCompleted && Environment.TickCount64 - since > 8000) { begun.TrySetException(new InvalidOperationException(exception is InvalidOperationException ? exception.Message : $"Windows 没有给出虚拟屏幕的画面：{exception.Message}")); return; }
                Thread.Sleep(300);
            }
            catch (Exception exception) { if (!begun.TrySetException(exception)) failed("扩展屏幕停止了：" + exception.Message); return; }
        }
        begun.TrySetCanceled();
    }

    private void Packed(byte[]? data)
    {
        // Pictures of an earlier copier can be told late, so it never goes below nothing.
        void Sent() { int now; do now = Volatile.Read(ref underway); while (now > 0 && Interlocked.CompareExchange(ref underway, now - 1, now) != now); }
        if (data != null) link.SendPicture(data, Sent);
        else { whole = true; Sent(); }
    }

    public async ValueTask DisposeAsync()
    {
        stopped = true;
        await Task.Run(() =>
        {
            thread.Join();
            try { if (WindowsScreen.Detach() is { } place) left(place); }
            catch (InvalidOperationException exception) { Trace.WriteLine("MonitorSwitch tablet: " + exception.Message); }
        });
    }

    /// <summary>The way from the screen to the encoder, on the card that has the screen. It is made anew when Windows changes the displays.</summary>
    private sealed class Copier : IDisposable
    {
        private readonly List<IDisposable> all = [];
        private readonly ID3D11DeviceContext context;
        private readonly IDXGIOutputDuplication duplication;
        private readonly ID3D11VideoContext video;
        private readonly ID3D11VideoProcessor processor;
        private readonly ID3D11Texture2D picture;
        private readonly ID3D11VideoProcessorInputView input;
        private readonly (ID3D11Texture2D Texture, ID3D11VideoProcessorOutputView View)[] outputs;
        private readonly WindowsEncoder encoder;
        private readonly Bridge? bridge;
        private int next;
        private bool has;

        public bool IsFresh { get; private set; }
        public bool CanEncode => has && encoder.IsReady;

        public Copier(TabletPanel panel, string screen, Action<byte[]?> encoded)
        {
            try
            {
                var (adapter, output) = Find(screen);
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, null!, out ID3D11Device? made).CheckError();
                var device = Keep(made!);
                context = Keep(device.ImmediateContext);
                // The encoder uses the device on threads of its own.
                using (var threads = device.QueryInterface<ID3D11Multithread>()) threads.SetMultithreadProtected(true);
                duplication = Keep(output.DuplicateOutput(device));
                var mode = duplication.Description.ModeDescription;
                uint width = mode.Width, height = mode.Height;
                Trace.WriteLine($"MonitorSwitch tablet: {screen} is drawn by {adapter.Description1.Description.TrimEnd((char)0)}, {width}x{height}");

                picture = Keep(device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, width, height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource)));
                var makes = Keep(device.QueryInterface<ID3D11VideoDevice>());
                video = Keep(context.QueryInterface<ID3D11VideoContext>());
                var kinds = Keep(makes.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
                {
                    InputFrameFormat = VideoFrameFormat.Progressive, InputFrameRate = new Rational(60, 1), InputWidth = width, InputHeight = height,
                    OutputFrameRate = new Rational(60, 1), OutputWidth = (uint)panel.Width, OutputHeight = (uint)panel.Height, Usage = VideoUsage.OptimalSpeed,
                }));
                processor = Keep(makes.CreateVideoProcessor(kinds, 0));
                video.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
                video.VideoProcessorSetStreamFrameFormat(processor, 0, VideoFrameFormat.Progressive);
                video.VideoProcessorSetStreamColorSpace(processor, 0, default);
                // The colours of HDTV, 16 to 235.
                video.VideoProcessorSetOutputColorSpace(processor, new VideoProcessorColorSpace { YCbCr_Matrix = 1, Nominal_Range = 1 });
                video.VideoProcessorSetStreamDestRect(processor, 0, true, Fit(width, height, panel));
                input = Keep(makes.CreateVideoProcessorInputView(picture, kinds, new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D }));
                // More than are ever underway, as the encoder reads one for a while.
                outputs = Enumerable.Range(0, 6).Select(_ =>
                {
                    var texture = Keep(device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)panel.Width, (uint)panel.Height, 1, 1, BindFlags.RenderTarget)));
                    return (texture, Keep(makes.CreateVideoProcessorOutputView(texture, kinds, new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D })));
                }).ToArray();
                (encoder, bridge) = ChooseEncoder(device, adapter, panel, encoded);
            }
            catch { Dispose(); throw; }
        }

        // The card that draws the screen is the best one. But its encoder may not run, as the one of a card without a display, and
        // that of another card takes only pictures of its own.
        private (WindowsEncoder, Bridge?) ChooseEncoder(ID3D11Device device, IDXGIAdapter1 adapter, TabletPanel panel, Action<byte[]?> encoded)
        {
            InvalidOperationException problem;
            try { return (Keep(new WindowsEncoder(device, panel.Width, panel.Height, encoded)), null); }
            catch (InvalidOperationException exception) { problem = exception; }
            var factory = Keep(DXGI.CreateDXGIFactory1<IDXGIFactory1>());
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? other).Success; i++)
            {
                Keep(other!);
                var about = other!.Description1;
                if (about.Luid.Equals(adapter.Description1.Luid) || (about.Flags & AdapterFlags.Software) != 0) continue;
                if (D3D11.D3D11CreateDevice(other, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, null!, out ID3D11Device? made).Failure) continue;
                var second = Keep(made!);
                using (var threads = second.QueryInterface<ID3D11Multithread>()) threads.SetMultithreadProtected(true);
                try
                {
                    var found = Keep(new WindowsEncoder(second, panel.Width, panel.Height, encoded));
                    Trace.WriteLine($"MonitorSwitch tablet: the pictures go over to {about.Description.TrimEnd((char)0)}");
                    return (found, Keep(new Bridge(device, second, panel)));
                }
                catch (InvalidOperationException) { } // the first card says more about the problem
            }
            throw problem;
        }

        private T Keep<T>(T thing) where T : IDisposable { all.Add(thing); return thing; }

        private (IDXGIAdapter1, IDXGIOutput1) Find(string screen)
        {
            var factory = Keep(DXGI.CreateDXGIFactory1<IDXGIFactory1>());
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? adapter).Success; i++)
            {
                Keep(adapter!);
                for (uint j = 0; adapter!.EnumOutputs(j, out IDXGIOutput? output).Success; j++)
                {
                    Keep(output!);
                    if (output!.Description.DeviceName.TrimEnd('\0') == screen) return (adapter, Keep(output.QueryInterface<IDXGIOutput1>()));
                }
            }
            throw new InvalidOperationException("Windows 还没有启用虚拟屏幕。");
        }

        // The whole screen in the middle of the tablet, without changing its shape.
        private static RawRect Fit(uint width, uint height, TabletPanel panel)
        {
            double scale = Math.Min((double)panel.Width / width, (double)panel.Height / height);
            int wide = (int)Math.Round(width * scale) / 2 * 2, high = (int)Math.Round(height * scale) / 2 * 2;
            int x = (panel.Width - wide) / 4 * 2, y = (panel.Height - high) / 4 * 2;
            return new RawRect(x, y, x + wide, y + high);
        }

        /// <summary>Waits a moment for a new picture of the screen, a shorter one while the encoder works.</summary>
        public void Work(bool isPacking)
        {
            encoder.Work();
            var result = duplication.AcquireNextFrame(isPacking ? 2u : 16u, out var info, out IDXGIResource? resource);
            if (result == Vortice.DXGI.ResultCode.WaitTimeout) return;
            result.CheckError();
            try
            {
                // Without a time only the pointer moved, which the picture has in it already.
                if (info.LastPresentTime == 0 && has) return;
                using var now = resource!.QueryInterface<ID3D11Texture2D>();
                context.CopyResource(picture, now);
                has = IsFresh = true;
            }
            finally
            {
                resource?.Dispose();
                duplication.ReleaseFrame();
            }
        }

        public void Encode(bool complete)
        {
            var (texture, view) = outputs[next];
            next = (next + 1) % outputs.Length;
            video.VideoProcessorBlt(processor, view, 0, 1, [new VideoProcessorStream { Enable = true, InputSurface = input }]).CheckError();
            IsFresh = false;
            encoder.Encode(bridge?.Carry(texture) ?? texture, complete);
        }

        public void Dispose()
        {
            for (int i = all.Count - 1; i >= 0; i--) all[i].Dispose();
            all.Clear();
        }
    }

    /// <summary>Carries pictures from one graphics card to another, through the memory of the computer.</summary>
    private sealed class Bridge : IDisposable
    {
        private readonly ID3D11DeviceContext from, to;
        private readonly ID3D11Texture2D stop;
        private readonly ID3D11Texture2D[] there;
        private int next;

        public Bridge(ID3D11Device first, ID3D11Device second, TabletPanel panel)
        {
            uint width = (uint)panel.Width, height = (uint)panel.Height;
            stop = first.CreateTexture2D(new Texture2DDescription(Format.NV12, width, height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            there = new ID3D11Texture2D[6]; // as many as on the first card
            try { for (int i = 0; i < there.Length; i++) there[i] = second.CreateTexture2D(new Texture2DDescription(Format.NV12, width, height, 1, 1, BindFlags.RenderTarget)); }
            catch { foreach (var texture in there) texture?.Dispose(); stop.Dispose(); throw; }
            (from, to) = (first.ImmediateContext, second.ImmediateContext);
        }

        /// <returns>The same picture on the second card.</returns>
        public ID3D11Texture2D Carry(ID3D11Texture2D picture)
        {
            var target = there[next];
            next = (next + 1) % there.Length;
            from.CopyResource(stop, picture);
            var memory = from.Map(stop, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None); // waits until the first card is done
            try { to.UpdateSubresource(target, 0, null, memory.DataPointer, memory.RowPitch, 0); }
            finally { from.Unmap(stop, 0); }
            return target;
        }

        public void Dispose()
        {
            foreach (var texture in there) texture.Dispose();
            stop.Dispose();
            from.Dispose();
            to.Dispose();
        }
    }
}
