using System.Runtime.InteropServices;

namespace MonitorSwitch.Mac;

/// <summary>
/// Tells the HDMI input a cable is in. A display gives each of its HDMI inputs an identification (EDID) of its own, with the
/// address of that input in it: 1.0.0.0 for the first one, 2.0.0.0 for the second.
/// </summary>
internal static class MacEdid
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit", CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(IOKit)] private static extern int IORegistryCreateIterator(uint port, byte[] plane, uint options, out uint iterator);
    [DllImport(IOKit)] private static extern uint IOIteratorNext(uint iterator);
    [DllImport(IOKit)] private static extern int IOObjectRelease(uint item);
    [DllImport(IOKit)] private static extern IntPtr IORegistryEntryCreateCFProperty(uint entry, IntPtr key, IntPtr allocator, uint options);
    [DllImport(IOKit)] private static extern IntPtr IOServiceMatching([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(IOKit)] private static extern int IOServiceGetMatchingServices(uint port, IntPtr matching, out uint iterator);
    [DllImport(IOKit)] private static extern IntPtr IOAVServiceCreateWithService(IntPtr allocator, uint service);
    [DllImport(IOKit)] private static extern int IOAVServiceCopyEDID(IntPtr service, out IntPtr data);
    [DllImport(CF)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(CF)] private static extern nuint CFGetTypeID(IntPtr value);
    [DllImport(CF)] private static extern nuint CFDataGetTypeID();
    [DllImport(CF)] private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(CF)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);

    /// <summary>The identifications of all displays connected to this Mac.</summary>
    public static List<byte[]> Connected()
    {
        var found = new List<byte[]>();
        // On Apple Silicon the EDID is often available from the AV service but not as an IORegistry property.
        // Each AV service is read separately; matching to a display happens below using its EDID UUID.
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            try
            {
                IntPtr matching = IOServiceMatching("DCPAVServiceProxy");
                if (matching != IntPtr.Zero && IOServiceGetMatchingServices(0, matching, out uint services) == 0)
                {
                    try
                    {
                        while (IOIteratorNext(services) is var service and not 0)
                        {
                            IntPtr av = IOAVServiceCreateWithService(IntPtr.Zero, service);
                            IOObjectRelease(service);
                            if (av == IntPtr.Zero) continue;
                            try
                            {
                                if (IOAVServiceCopyEDID(av, out IntPtr edid) != 0 || edid == IntPtr.Zero) continue;
                                try
                                {
                                    nint length = CFDataGetLength(edid);
                                    if (length is >= 128 and <= 4096)
                                    {
                                        var data = new byte[(int)length];
                                        Marshal.Copy(CFDataGetBytePtr(edid), data, 0, data.Length);
                                        found.Add(data);
                                    }
                                }
                                finally { CFRelease(edid); }
                            }
                            finally { CFRelease(av); }
                        }
                    }
                    finally { IOObjectRelease(services); }
                }
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
        }
        if (found.Count > 0) return found;
        byte[] plane = new byte[128]; // io_name_t
        "IOService"u8.CopyTo(plane);
        const uint recursively = 1, utf8 = 0x08000100;
        if (IORegistryCreateIterator(0, plane, recursively, out uint iterator) != 0) return found;
        IntPtr key = CFStringCreateWithCString(IntPtr.Zero, "EDID", utf8);
        try
        {
            while (IOIteratorNext(iterator) is var entry and not 0)
            {
                IntPtr value = IORegistryEntryCreateCFProperty(entry, key, IntPtr.Zero, 0);
                IOObjectRelease(entry);
                if (value == IntPtr.Zero) continue;
                if (CFGetTypeID(value) == CFDataGetTypeID())
                {
                    var data = new byte[CFDataGetLength(value)];
                    Marshal.Copy(CFDataGetBytePtr(value), data, 0, data.Length);
                    found.Add(data);
                }
                CFRelease(value);
            }
        }
        finally { CFRelease(key); IOObjectRelease(iterator); }
        return found;
    }

    /// <summary>The input code of the HDMI input a display is connected at; null when that is not told, or not clearly.</summary>
    /// <param name="uuid">As m1ddc writes it, 5A6330AE-0000-0000-021B-010380341D78: bytes 8 to 11 and 16 to 23.</param>
    public static int? HdmiInput(IEnumerable<byte[]> connected, string uuid)
    {
        var inputs = connected.Where(data => data.Length >= 128 && uuid.Equals($"{Convert.ToHexString(data, 8, 4)}-0000-0000-{Convert.ToHexString(data, 16, 2)}-{Convert.ToHexString(data, 18, 6)}", StringComparison.OrdinalIgnoreCase))
            .Select(HdmiInput).Distinct().ToList();
        // Identical EDID identities do not identify which physical connector was queried.
        return inputs.Count == 1 && connected.Count(data => data.Length >= 128 && uuid.Equals($"{Convert.ToHexString(data, 8, 4)}-0000-0000-{Convert.ToHexString(data, 16, 2)}-{Convert.ToHexString(data, 18, 6)}", StringComparison.OrdinalIgnoreCase)) == 1 ? inputs[0] : null;
    }

    private static int? HdmiInput(byte[] edid)
    {
        const int block = 128, vendorSpecific = 3;
        for (int start = block; start + block <= edid.Length; start += block)
        {
            if (edid[start] != 2) continue; // CTA-861, which has a list of data blocks from byte 4 on
            int end = start + Math.Min((int)edid[start + 2], block - 1);
            for (int at = start + 4; at < end; at += 1 + (edid[at] & 31))
                if (edid[at] >> 5 == vendorSpecific && (edid[at] & 31) >= 5 && at + 5 < end && edid[at + 1] == 0x03 && edid[at + 2] == 0x0C && edid[at + 3] == 0x00)
                    return (edid[at + 4], edid[at + 5]) switch { (0x10, 0) => 17, (0x20, 0) => 18, _ => null };
        }
        return null;
    }
}
