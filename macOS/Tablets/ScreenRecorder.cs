using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace MonitorSwitch.Mac;

/// <summary>Records one screen with ScreenCaptureKit. macOS asks the user for a permission once.</summary>
internal sealed class ScreenRecorder : IAsyncDisposable
{
    [DllImport(Apple.CoreGraphics)] private static extern byte CGPreflightScreenCaptureAccess();
    [DllImport(Apple.CoreGraphics)] private static extern byte CGRequestScreenCaptureAccess();
    [DllImport(Apple.CoreMedia)] private static extern IntPtr CMSampleBufferGetImageBuffer(IntPtr sample);
    [DllImport("libSystem")] private static extern IntPtr dispatch_queue_create(string name, IntPtr attributes);

    /// <summary>The pixel format the recorder gives and the encoder likes best: 4:2:0 in two planes.</summary>
    public const uint PixelFormat = 0x34323076;

    public static bool IsAllowed => CGPreflightScreenCaptureAccess() != 0;
    /// <summary>Lets macOS ask the user. It asks once only; later the user has to go to the system settings.</summary>
    public static bool Ask() => CGRequestScreenCaptureAccess() != 0;

    private static readonly ConcurrentDictionary<IntPtr, ScreenRecorder> Running = new();
    private static readonly Lazy<IntPtr> OutputType = new(DefineOutput);

    private readonly Action<IntPtr> frame;
    private readonly Action<string> ended;
    private IntPtr stream, output;

    private ScreenRecorder(Action<IntPtr> frame, Action<string> ended) => (this.frame, this.ended) = (frame, ended);

    /// <param name="frame">Gets each new picture, a CVPixelBuffer that is valid during the call only. Called on a thread of the system.</param>
    /// <param name="ended">The recording ended by itself, with the reason.</param>
    public static async Task<ScreenRecorder> StartAsync(uint screen, int width, int height, Action<IntPtr> frame, Action<string> ended)
    {
        NativeLibrary.Load(Apple.ScreenCaptureKit);
        var recorder = new ScreenRecorder(frame, ended);
        try
        {
            IntPtr display = await FindAsync(screen);
            try { recorder.Create(display, width, height); }
            finally { Apple.Release(display); }
            string problem = await Apple.WithBlockAsync(block => Apple.Call(recorder.stream, "startCaptureWithCompletionHandler:", block), (error, _) => Apple.Describe(error));
            if (problem.Length > 0) throw new InvalidOperationException(problem);
            return recorder;
        }
        catch { await recorder.DisposeAsync(); throw; }
    }

    // A screen that was just made needs a moment until it is listed.
    private static async Task<IntPtr> FindAsync(uint screen)
    {
        for (int i = 0; i < 20; i++)
        {
            var (found, problem) = await Apple.WithBlockAsync(block => Apple.Call(Apple.Class("SCShareableContent"), "getShareableContentWithCompletionHandler:", block), (content, error) =>
            {
                if (content == IntPtr.Zero) return (IntPtr.Zero, Apple.Describe(error));
                IntPtr displays = Apple.Call(content, "displays");
                for (nint n = 0; n < Apple.Call(displays, "count"); n++)
                    if (Apple.Call(displays, "objectAtIndex:", n) is var display && (uint)Apple.Call(display, "displayID") == screen) return (Apple.CFRetain(display), "");
                return (IntPtr.Zero, "");
            });
            if (found != IntPtr.Zero) return found;
            if (problem.Length > 0) throw new InvalidOperationException(problem);
            await Task.Delay(250);
        }
        throw new InvalidOperationException("macOS 没有列出新建的虚拟屏幕。");
    }

    private void Create(IntPtr display, int width, int height)
    {
        IntPtr pool = Apple.objc_autoreleasePoolPush(), filter = IntPtr.Zero, settings = IntPtr.Zero;
        try
        {
            filter = Apple.Call(Apple.Call(Apple.Class("SCContentFilter"), "alloc"), "initWithDisplay:excludingWindows:", display, Apple.Call(Apple.Class("NSArray"), "array"));
            settings = Apple.New("SCStreamConfiguration");
            Apple.Call(settings, "setWidth:", width);
            Apple.Call(settings, "setHeight:", height);
            Apple.Call(settings, "setMinimumFrameInterval:", AppleTime.Of(1, 60));
            Apple.Call(settings, "setPixelFormat:", (IntPtr)PixelFormat);
            Apple.Call(settings, "setShowsCursor:", 1);
            Apple.Call(settings, "setQueueDepth:", 5);
            output = Apple.Call(Apple.Call(OutputType.Value, "alloc"), "init");
            Running[output] = this;
            stream = Apple.Call(Apple.Call(Apple.Class("SCStream"), "alloc"), "initWithFilter:configuration:delegate:", filter, settings, output);
            const int screenPictures = 0;
            if (!Apple.Try(stream, "addStreamOutput:type:sampleHandlerQueue:error:", output, screenPictures, Queue, out IntPtr error)) throw new InvalidOperationException(Apple.Describe(error));
        }
        finally
        {
            Apple.Release(settings); Apple.Release(filter);
            Apple.objc_autoreleasePoolPop(pool);
        }
    }

    private static readonly IntPtr Queue = dispatch_queue_create("MonitorSwitch.screen", IntPtr.Zero);

    private static unsafe IntPtr DefineOutput()
    {
        IntPtr type = Apple.objc_allocateClassPair(Apple.Class("NSObject"), "MonitorSwitchScreenOutput", 0);
        foreach (string name in new[] { "SCStreamOutput", "SCStreamDelegate" })
            if (Apple.objc_getProtocol(name) is var protocol && protocol != IntPtr.Zero) Apple.class_addProtocol(type, protocol);
        Apple.class_addMethod(type, Apple.sel_registerName("stream:didOutputSampleBuffer:ofType:"), (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, nint, void>)&OnPicture, "v@:@^{opaqueCMSampleBuffer=}q");
        Apple.class_addMethod(type, Apple.sel_registerName("stream:didStopWithError:"), (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnStopped, "v@:@@");
        Apple.objc_registerClassPair(type);
        return type;
    }

    [UnmanagedCallersOnly]
    private static void OnPicture(IntPtr self, IntPtr selector, IntPtr stream, IntPtr sample, nint kind)
    {
        // Nothing has changed on the screen: there is no picture then.
        if (Running.TryGetValue(self, out var recorder) && CMSampleBufferGetImageBuffer(sample) is var picture && picture != IntPtr.Zero) recorder.frame(picture);
    }

    [UnmanagedCallersOnly]
    private static void OnStopped(IntPtr self, IntPtr selector, IntPtr stream, IntPtr error)
    {
        if (Running.TryRemove(self, out var recorder)) recorder.ended(Apple.Describe(error));
    }

    public async ValueTask DisposeAsync()
    {
        bool running = Running.TryRemove(output, out _);
        if (stream != IntPtr.Zero && running)
            try { await Apple.WithBlockAsync(block => Apple.Call(stream, "stopCaptureWithCompletionHandler:", block), (_, _) => true); }
            catch (TimeoutException) { }
        Apple.Release(stream);
        Apple.Release(output);
        (stream, output) = (IntPtr.Zero, IntPtr.Zero);
    }
}
