using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitorSwitch.Mac;

/// <summary>Packs pictures as H.264 with the video chip of the Mac, each one at once and none out of order.</summary>
internal sealed unsafe class PictureEncoder : IDisposable
{
    private const string VT = Apple.VideoToolbox, CM = Apple.CoreMedia;
    [DllImport(VT)] private static extern int VTCompressionSessionCreate(IntPtr allocator, int width, int height, uint codec, IntPtr encoder, IntPtr source, IntPtr memory, delegate* unmanaged<IntPtr, IntPtr, int, uint, IntPtr, void> done, IntPtr context, out IntPtr session);
    [DllImport(VT)] private static extern int VTSessionSetProperty(IntPtr session, IntPtr key, IntPtr value);
    [DllImport(VT)] private static extern int VTCompressionSessionEncodeFrame(IntPtr session, IntPtr picture, AppleTime time, AppleTime duration, IntPtr options, IntPtr context, out uint flags);
    [DllImport(VT)] private static extern int VTCompressionSessionCompleteFrames(IntPtr session, AppleTime until);
    [DllImport(VT)] private static extern void VTCompressionSessionInvalidate(IntPtr session);
    [DllImport(CM)] private static extern IntPtr CMSampleBufferGetDataBuffer(IntPtr sample);
    [DllImport(CM)] private static extern IntPtr CMSampleBufferGetFormatDescription(IntPtr sample);
    [DllImport(CM)] private static extern nint CMBlockBufferGetDataLength(IntPtr block);
    [DllImport(CM)] private static extern int CMBlockBufferCopyDataBytes(IntPtr block, nint offset, nint length, byte* target);
    [DllImport(CM)] private static extern int CMVideoFormatDescriptionGetH264ParameterSetAtIndex(IntPtr format, nint index, out byte* data, out nint length, out nint count, out int lengthBytes);

    private readonly Action<byte[]?> encoded;
    private readonly GCHandle self;
    private readonly long started = Environment.TickCount64;
    private IntPtr session;
    private long last = -1;

    /// <param name="encoded">Gets each packed picture, null when one failed. Called once for every successful <see cref="Encode"/>, on any thread.</param>
    public PictureEncoder(int width, int height, Action<byte[]?> encoded)
    {
        this.encoded = encoded;
        self = GCHandle.Alloc(this);
        const uint h264 = 0x61766331;
        int result = VTCompressionSessionCreate(IntPtr.Zero, width, height, h264, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, &Done, GCHandle.ToIntPtr(self), out session);
        if (result != 0) { self.Free(); throw new InvalidOperationException($"视频编码器没有启动（{result}）。"); }
        Set("RealTime", Apple.True);
        Set("AllowFrameReordering", Apple.False);
        Set("ProfileLevel", Apple.Constant(VT, "kVTProfileLevel_H264_High_AutoLevel"));
        SetNumber("AverageBitRate", 20_000_000);
        SetNumber("ExpectedFrameRate", 60);
        // A full picture costs much, so there is one only when the tablet asks for it.
        SetNumber("MaxKeyFrameInterval", 60 * 60 * 10);
    }

    private void Set(string name, IntPtr value) => VTSessionSetProperty(session, Apple.Constant(VT, "kVTCompressionPropertyKey_" + name), value);
    private void SetNumber(string name, int value) { IntPtr number = Apple.Number(value); Set(name, number); Apple.Release(number); }

    /// <param name="whole">Pack it so that it can be shown without the pictures before.</param>
    public bool Encode(IntPtr picture, bool whole)
    {
        // The times have to grow.
        last = Math.Max(last + 1, Environment.TickCount64 - started);
        IntPtr options = whole ? Apple.Dictionary(Apple.Constant(VT, "kVTEncodeFrameOptionKey_ForceKeyFrame"), Apple.True) : IntPtr.Zero;
        try { return VTCompressionSessionEncodeFrame(session, picture, AppleTime.Of(last, 1000), default, options, IntPtr.Zero, out _) == 0; }
        finally { Apple.Release(options); }
    }

    [UnmanagedCallersOnly]
    private static void Done(IntPtr context, IntPtr frame, int result, uint flags, IntPtr sample)
    {
        if (GCHandle.FromIntPtr(context).Target is not PictureEncoder encoder) return;
        byte[]? data = null;
        try { if (result == 0 && sample != IntPtr.Zero) data = Pack(sample); }
        catch (Exception exception) { System.Diagnostics.Trace.WriteLine("MonitorSwitch tablet: " + exception.Message); }
        encoder.encoded(data);
    }

    // VideoToolbox writes the length before each unit. The tablet wants the mark 0 0 0 1 there, and the parameters before a whole picture.
    private static byte[]? Pack(IntPtr sample)
    {
        IntPtr block = CMSampleBufferGetDataBuffer(sample);
        if (block == IntPtr.Zero) return null;
        byte[] data = new byte[CMBlockBufferGetDataLength(block)];
        fixed (byte* target = data) if (CMBlockBufferCopyDataBytes(block, 0, data.Length, target) != 0) return null;
        bool whole = MarkUnits(data);
        var packed = new MemoryStream(data.Length + 256);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        packed.Write(Encoding.ASCII.GetBytes($"{{\"cap\":{now},\"snd\":{now}}}"));
        if (whole)
        {
            IntPtr format = CMSampleBufferGetFormatDescription(sample);
            nint count = 1;
            for (nint i = 0; i < count; i++)
            {
                if (CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, i, out byte* set, out nint length, out count, out _) != 0) return null;
                packed.Write([0, 0, 0, 1]);
                packed.Write(new ReadOnlySpan<byte>(set, (int)length));
            }
        }
        packed.Write(data);
        return packed.ToArray();
    }

    /// <summary>Puts the mark in place of each length, which takes the same four bytes. True when it is a whole picture.</summary>
    internal static bool MarkUnits(Span<byte> data)
    {
        bool whole = false;
        while (data.Length > 4)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(data);
            if (length <= 0 || length > data.Length - 4) throw new InvalidDataException("damaged picture");
            BinaryPrimitives.WriteInt32BigEndian(data, 1);
            const int wholePicture = 5;
            whole |= (data[4] & 31) == wholePicture;
            data = data[(4 + length)..];
        }
        return whole;
    }

    public void Dispose()
    {
        if (session == IntPtr.Zero) return;
        VTCompressionSessionCompleteFrames(session, default); // no call comes after this
        VTCompressionSessionInvalidate(session);
        Apple.Release(session);
        session = IntPtr.Zero;
        self.Free();
    }
}
