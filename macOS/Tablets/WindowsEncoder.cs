using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace MonitorSwitch.Mac;

/// <summary>Packs pictures as H.264 with the video chip of one graphics card. Everything is called on one thread.</summary>
internal sealed unsafe class WindowsEncoder : IDisposable
{
    private static readonly Guid CodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    private static readonly Guid RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423"), MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52"),
        LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"), GroupSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
        BetweenPictures = new("8d390aac-dc5c-4200-b57f-814d04babab2"), ForceWhole = new("398c1b98-8353-475a-9ef2-8f265d260345");
    private static readonly Guid Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"), Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11"),
        Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private const int BitRate = 20_000_000;
    private static readonly Lazy<Result> Started = new(() => MediaFactory.MFStartup(true));

    private readonly int width, height;
    private readonly Action<byte[]?> encoded;
    private readonly long started = Environment.TickCount64;
    private readonly IMFDXGIDeviceManager manager;
    private readonly IMFTransform transform;
    private IntPtr events, codec;
    private int wanted;
    private long last = -1;
    private byte[] parameters = [];
    // What SetUp does now, for the report.
    private string step = "";
    private static readonly Guid FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3");

    /// <param name="encoded">Gets each packed picture, called by <see cref="Work"/>.</param>
    public WindowsEncoder(ID3D11Device device, int width, int height, Action<byte[]?> encoded)
    {
        (this.width, this.height, this.encoded) = (width, height, encoded);
        Started.Value.CheckError();
        manager = MediaFactory.MFCreateDXGIDeviceManager();
        try
        {
            manager.ResetDevice(device).CheckError();
            transform = Choose();
        }
        catch { manager.Dispose(); throw; }
    }

    // A computer can have several cards, and the encoder of another one refuses this device.
    private IMFTransform Choose()
    {
        int count = 0;
        Said problem = Said.Nothing;
        using var found = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter),
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 },
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 });
        foreach (var activate in found)
        {
            IMFTransform? one = null;
            string name = "?";
            count++;
            try
            {
                step = "its name";
                try { name = activate.GetString(FriendlyName); } catch (SharpGenException) { }
                step = "activate";
                one = activate.ActivateObject<IMFTransform>();
                SetUp(one);
                Trace.WriteLine($"MonitorSwitch tablet: packed by {name}, {width}x{height}");
                return one;
            }
            catch (Exception exception) when (exception is SharpGenException or COMException or ArgumentException)
            {
                int code = exception is SharpGenException sharp ? sharp.ResultCode.Code : exception.HResult;
                problem = Texts.Say("Encoder.Code", code);
                Trace.WriteLine($"MonitorSwitch tablet: {name} refuses at \"{step}\": {code:X8}");
                Free(ref events);
                Free(ref codec);
                one?.Dispose();
                activate.ShutdownObject();
            }
        }
        throw new Failure(count == 0 ? Texts.Say("Encoder.None") : Texts.Say("Encoder.AllRefuse", count, problem));
    }

    private void SetUp(IMFTransform one)
    {
        step = "unlock";
        using (var attributes = one.Attributes) attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u).CheckError();
        step = "the card";
        one.ProcessMessage(TMessageType.MessageSetD3DManager, (nuint)(nint)manager.NativePointer);
        using (var output = MediaType(VideoFormatGuids.H264))
        {
            const uint high = 100;
            output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)BitRate);
            output.Set(MediaTypeAttributeKeys.Mpeg2Profile, high);
            step = "the type of the output";
            one.SetOutputType(0, output, 0);
        }
        step = "the type of the input";
        using (var input = MediaType(VideoFormatGuids.NV12)) one.SetInputType(0, input, 0);
        Guid id = CodecApi;
        if (Marshal.QueryInterface(one.NativePointer, in id, out codec) == 0)
        {
            // Not every chip knows all of them, and it works without.
            Tell(LowLatency, 11, 0xFFFF);
            Tell(RateControl, 19, 0);
            Tell(MeanBitRate, 19, BitRate);
            Tell(BetweenPictures, 19, 0);
            // A full picture costs much, so there is one only when the tablet asks for it.
            Tell(GroupSize, 19, 60 * 60 * 10);
        }
        step = "the events";
        Guid generator = typeof(IMFMediaEventGenerator).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(one.NativePointer, in generator, out events));
        step = "the start";
        one.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        one.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    private IMFMediaType MediaType(Guid format)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, format);
        type.Set(MediaTypeAttributeKeys.FrameSize, (ulong)(uint)width << 32 | (uint)height);
        type.Set(MediaTypeAttributeKeys.FrameRate, 60UL << 32 | 1);
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, 1UL << 32 | 1);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        // The colours of HDTV, which WindowsPicture makes.
        type.Set(Matrix, 1u);
        type.Set(Range, 2u);
        type.Set(Primaries, 2u);
        type.Set(Transfer, 5u);
        return type;
    }

    // ICodecAPI.SetValue, with a VARIANT.
    private void Tell(Guid what, ushort kind, uint value)
    {
        if (codec == IntPtr.Zero) return;
        ulong* variant = stackalloc ulong[3];
        (variant[0], variant[1], variant[2]) = (kind, value, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)(*(void***)codec)[9])(codec, &what, variant);
    }

    /// <summary>The chip can take a picture.</summary>
    public bool IsReady => wanted > 0;

    /// <summary>Takes what the chip has done. Call it often.</summary>
    public void Work()
    {
        const int nothing = unchecked((int)0xC00D3E80);
        while (true)
        {
            IntPtr pointer = IntPtr.Zero;
            // Called directly, as there is mostly no event and that would be an exception each time.
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)events)[3])(events, 1, &pointer);
            if (result == nothing) return;
            new Result(result).CheckError();
            using var happened = new IMFMediaEvent(pointer);
            switch (happened.EventType)
            {
                case MediaEventTypes.TransformNeedInput: wanted++; break;
                case MediaEventTypes.TransformHaveOutput: TakeOutput(); break;
                case MediaEventTypes.Error: happened.Status.CheckError(); break;
            }
        }
    }

    /// <param name="whole">Pack it so that it can be shown without the pictures before.</param>
    public void Encode(ID3D11Texture2D picture, bool whole)
    {
        // The times have to grow.
        last = Math.Max(last + 1, Environment.TickCount64 - started);
        if (whole) Tell(ForceWhole, 19, 1);
        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, picture, 0, false);
        buffer.CurrentLength = width * height * 3 / 2;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = last * 10_000;
        sample.SampleDuration = 10_000_000 / 60;
        transform.ProcessInput(0, sample, 0);
        wanted--;
    }

    private void TakeOutput()
    {
        const int bringsSample = 0x100;
        var info = transform.GetOutputStreamInfo(0);
        var output = new OutputDataBuffer { StreamID = 0 };
        if ((info.Flags & bringsSample) == 0)
        {
            output.Sample = MediaFactory.MFCreateSample();
            using var space = MediaFactory.MFCreateMemoryBuffer(Math.Max(info.Size, width * height * 3 / 2));
            output.Sample.AddBuffer(space);
        }
        var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
        output.Events?.Dispose();
        using var sample = output.Sample;
        if (result == Vortice.MediaFoundation.ResultCode.TransformStreamChange)
        {
            using var type = transform.GetOutputAvailableType(0, 0);
            transform.SetOutputType(0, type, 0);
            return; // the same picture comes with another event
        }
        result.CheckError();
        encoded(sample == null ? null : Pack(sample));
    }

    private byte[] Pack(IMFSample sample)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out IntPtr start, out _, out int length);
        byte[] data;
        try { data = new ReadOnlySpan<byte>((void*)start, length).ToArray(); }
        finally { buffer.Unlock(); }
        var units = new MemoryStream(data.Length + 64);
        var (whole, hasParameters) = MarkUnits(data, units);
        var packed = new MemoryStream(data.Length + 256);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        packed.Write(Encoding.ASCII.GetBytes($"{{\"cap\":{now},\"snd\":{now}}}"));
        if (whole && !hasParameters)
        {
            if (parameters.Length == 0)
            {
                using var type = transform.GetOutputCurrentType(0);
                parameters = type.GetBlob(MediaTypeAttributeKeys.MpegSequenceHeader);
            }
            MarkUnits(parameters, packed);
        }
        units.WriteTo(packed);
        return packed.ToArray();
    }

    /// <summary>
    /// Writes the units with the mark 0 0 0 1 before each, the only one the tablet looks for. Encoders put the short mark 0 0 1 before
    /// some, and such a unit would count as a part of the one before it. Those without a picture or parameters stay away: the tablet
    /// would take the mark of a new picture for a picture.
    /// </summary>
    /// <returns>Whether they are a whole picture, and whether they bring its parameters.</returns>
    internal static (bool Whole, bool HasParameters) MarkUnits(ReadOnlySpan<byte> data, Stream target)
    {
        const int wholePicture = 5, information = 6, parameters = 7, newPicture = 9, filler = 12;
        ReadOnlySpan<byte> mark = [0, 0, 1];
        bool whole = false, hasParameters = false;
        int at = data.IndexOf(mark);
        while (at >= 0)
        {
            data = data[(at + mark.Length)..];
            at = data.IndexOf(mark);
            // A unit never ends with 0: those belong to the next mark.
            var unit = (at < 0 ? data : data[..at]).TrimEnd((byte)0);
            if (unit.IsEmpty) continue;
            int kind = unit[0] & 31;
            if (kind is information or newPicture or filler) continue;
            whole |= kind == wholePicture;
            hasParameters |= kind == parameters;
            target.Write([0, 0, 0, 1]);
            target.Write(unit);
        }
        return (whole, hasParameters);
    }

    private static void Free(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero) Marshal.Release(pointer);
        pointer = IntPtr.Zero;
    }

    public void Dispose()
    {
        try { transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0); transform.ProcessMessage(TMessageType.MessageCommandFlush, 0); }
        catch (SharpGenException) { } // the card is gone
        // An asynchronous encoder lives on until it is told.
        using (var shutdown = transform.QueryInterfaceOrNull<IMFShutdown>()) { try { shutdown?.Shutdown(); } catch (SharpGenException) { } }
        Free(ref events);
        Free(ref codec);
        transform.Dispose();
        manager.Dispose();
    }
}
