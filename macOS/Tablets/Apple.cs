using System.Runtime.InteropServices;

namespace MonitorSwitch.Mac;

[StructLayout(LayoutKind.Sequential)]
internal struct AppleTime
{
    public long Value; public int Scale; public uint Flags; public long Epoch;
    public static AppleTime Of(long value, int scale) => new() { Value = value, Scale = scale, Flags = 1 };
}

[StructLayout(LayoutKind.Sequential)]
internal struct AppleSize { public double Width, Height; }

/// <summary>The few things every user of the frameworks of macOS needs: objects, selectors, strings, blocks.</summary>
internal static class Apple
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib", CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    public const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    public const string CoreMedia = "/System/Library/Frameworks/CoreMedia.framework/CoreMedia";
    public const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    public const string VideoToolbox = "/System/Library/Frameworks/VideoToolbox.framework/VideoToolbox";
    public const string ScreenCaptureKit = "/System/Library/Frameworks/ScreenCaptureKit.framework/ScreenCaptureKit";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] public static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] public static extern IntPtr objc_allocateClassPair(IntPtr parent, string name, nint extra);
    [DllImport(ObjC)] public static extern void objc_registerClassPair(IntPtr type);
    [DllImport(ObjC)] public static extern IntPtr objc_getProtocol(string name);
    [DllImport(ObjC)] public static extern byte class_addProtocol(IntPtr type, IntPtr protocol);
    [DllImport(ObjC)] public static extern byte class_addMethod(IntPtr type, IntPtr selector, IntPtr code, string signature);
    [DllImport(ObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    private const string Message = "objc_msgSend";
    [DllImport(ObjC, EntryPoint = Message)] private static extern IntPtr Send(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = Message)] private static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a);
    [DllImport(ObjC, EntryPoint = Message)] private static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a, IntPtr b);
    [DllImport(ObjC, EntryPoint = Message)] private static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(ObjC, EntryPoint = Message)] private static extern byte Send(IntPtr target, IntPtr selector, IntPtr a, nint b, IntPtr c, out IntPtr d);
    [DllImport(ObjC, EntryPoint = Message)] private static extern IntPtr Send(IntPtr target, IntPtr selector, nuint a, nuint b, double c);
    [DllImport(ObjC, EntryPoint = Message)] private static extern void Send(IntPtr target, IntPtr selector, AppleTime a);
    [DllImport(ObjC, EntryPoint = Message)] private static extern void Send(IntPtr target, IntPtr selector, AppleSize a);

    [DllImport(CF)] public static extern IntPtr CFRetain(IntPtr value);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);
    [DllImport(CF)] private static extern unsafe IntPtr CFNumberCreate(IntPtr allocator, nint type, int* value);
    [DllImport(CF)] private static extern unsafe IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr* keys, IntPtr* values, nint count, IntPtr keyCalls, IntPtr valueCalls);

    public static IntPtr Class(string name) => objc_getClass(name) is var type && type != IntPtr.Zero ? type : throw new NotSupportedException($"这个 macOS 没有 {name}。");
    public static IntPtr Call(IntPtr target, string selector) => Send(target, sel_registerName(selector));
    public static IntPtr Call(IntPtr target, string selector, IntPtr a) => Send(target, sel_registerName(selector), a);
    public static IntPtr Call(IntPtr target, string selector, IntPtr a, IntPtr b) => Send(target, sel_registerName(selector), a, b);
    public static IntPtr Call(IntPtr target, string selector, IntPtr a, IntPtr b, IntPtr c) => Send(target, sel_registerName(selector), a, b, c);
    public static bool Try(IntPtr target, string selector, IntPtr a, nint b, IntPtr c, out IntPtr error) => Send(target, sel_registerName(selector), a, b, c, out error) != 0;
    public static IntPtr Call(IntPtr target, string selector, nuint a, nuint b, double c) => Send(target, sel_registerName(selector), a, b, c);
    public static void Call(IntPtr target, string selector, AppleTime a) => Send(target, sel_registerName(selector), a);
    public static void Call(IntPtr target, string selector, AppleSize a) => Send(target, sel_registerName(selector), a);
    /// <summary>A new object that the caller has to <see cref="Release"/>.</summary>
    public static IntPtr New(string type) => Call(Call(Class(type), "alloc"), "init");
    public static void Release(IntPtr value) { if (value != IntPtr.Zero) CFRelease(value); }

    /// <summary>A constant a framework exports, a string in most cases.</summary>
    public static unsafe IntPtr Constant(string library, string name) => *(IntPtr*)NativeLibrary.GetExport(NativeLibrary.Load(library), name);
    public static IntPtr True => Constant(CF, "kCFBooleanTrue");
    public static IntPtr False => Constant(CF, "kCFBooleanFalse");
    public static unsafe IntPtr Number(int value) { const int int32 = 3; return CFNumberCreate(IntPtr.Zero, int32, &value); }

    /// <summary>A dictionary with one entry. The caller has to release it.</summary>
    public static unsafe IntPtr Dictionary(IntPtr key, IntPtr value)
    {
        IntPtr library = NativeLibrary.Load(CF);
        return CFDictionaryCreate(IntPtr.Zero, &key, &value, 1, NativeLibrary.GetExport(library, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(library, "kCFTypeDictionaryValueCallBacks"));
    }

    /// <summary>An NSString, autoreleased.</summary>
    public static IntPtr Text(string value)
    {
        IntPtr bytes = Marshal.StringToCoTaskMemUTF8(value);
        try { return Call(Class("NSString"), "stringWithUTF8String:", bytes); }
        finally { Marshal.FreeCoTaskMem(bytes); }
    }

    /// <summary>What an NSError says; empty for none.</summary>
    public static string Describe(IntPtr error) => error == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(Call(Call(error, "localizedDescription"), "UTF8String")) ?? "";

    [StructLayout(LayoutKind.Sequential)]
    private struct Block { public IntPtr Type; public int Flags, Reserved; public IntPtr Code; public IntPtr Description; public IntPtr Context; }

    /// <summary>
    /// Calls a method whose last argument is a block that gets up to two objects, and waits for the block. The block lives
    /// outside the managed memory, as it is called from a thread of the system.
    /// </summary>
    public static async Task<T> WithBlockAsync<T>(Action<IntPtr> call, Func<IntPtr, IntPtr, T> answer)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<IntPtr, IntPtr> run = (a, b) =>
        {
            try { done.TrySetResult(answer(a, b)); }
            catch (Exception exception) { done.TrySetException(exception); }
        };
        var (block, handle) = NewBlock(run);
        call(block);
        // Without an answer the system may still call: the small block is left behind then.
        T result = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        handle.Free();
        return result;
    }

    private static unsafe (IntPtr, GCHandle) NewBlock(Action<IntPtr, IntPtr> run)
    {
        const int global = 1 << 28; // never copied, never freed by the system
        var handle = GCHandle.Alloc(run);
        nuint* description = (nuint*)NativeMemory.Alloc(2, (nuint)sizeof(nuint));
        (description[0], description[1]) = (0, (nuint)sizeof(Block));
        Block* block = (Block*)NativeMemory.Alloc((nuint)sizeof(Block));
        *block = new Block { Type = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock"), Flags = global, Code = (IntPtr)(delegate* unmanaged<Block*, IntPtr, IntPtr, void>)&RunBlock, Description = (IntPtr)description, Context = GCHandle.ToIntPtr(handle) };
        return ((IntPtr)block, handle);
    }

    [UnmanagedCallersOnly]
    private static unsafe void RunBlock(Block* block, IntPtr a, IntPtr b) => (GCHandle.FromIntPtr(block->Context).Target as Action<IntPtr, IntPtr>)?.Invoke(a, b);
}
