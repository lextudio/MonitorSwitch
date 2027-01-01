using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSwitch;

/// <summary>One display that answers DDC/CI, with the input sources it says it has.</summary>
public sealed record MonitorInfo(int Index, string Id, string Name, uint Current, IReadOnlyList<uint> Inputs);

/// <summary>Reads and sets the input source (VCP code 0x60) over DDC/CI.</summary>
public static class Ddc
{
    private const byte InputSource = 0x60;

    public static string InputName(uint code) => code switch
    {
        0x01 => "VGA 1",
        0x02 => "VGA 2",
        0x03 => "DVI 1",
        0x04 => "DVI 2",
        0x0F => "DisplayPort 1",
        0x10 => "DisplayPort 2",
        0x11 => "HDMI 1",
        0x12 => "HDMI 2",
        _ => $"输入 0x{code:X2}",
    };

    public static List<MonitorInfo> Query()
    {
        var result = new List<MonitorInfo>();
        ForEachMonitor((index, id, monitor) =>
        {
            if (!GetVCPFeatureAndVCPFeatureReply(monitor.Handle, InputSource, IntPtr.Zero, out uint current, out _))
                return;
            string capabilities = Capabilities(monitor.Handle);
            var list = Regex.Match(capabilities, @"[ )]60\(([0-9A-Fa-f ]+)\)");
            var inputs = list.Success
                ? list.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => Convert.ToUInt32(v, 16)).ToList()
                : new List<uint> { 0x0F, 0x11, 0x12 };
            var model = Regex.Match(capabilities, @"model\(([^)]*)\)");
            result.Add(new MonitorInfo(index, id, model.Success ? model.Groups[1].Value : monitor.Description, current & 0xFF, inputs));
        });
        return result;
    }

    /// <summary>The <see cref="MonitorInfo.Id"/> of every monitor <see cref="Query"/> would list, without the slow question for its inputs.</summary>
    public static List<string> Ids()
    {
        var result = new List<string>();
        ForEachMonitor((index, id, monitor) =>
        {
            if (GetVCPFeatureAndVCPFeatureReply(monitor.Handle, InputSource, IntPtr.Zero, out _, out _)) result.Add(id);
        });
        return result;
    }

    /// <summary>The input the monitor with this <see cref="MonitorInfo.Id"/> shows now; null when it does not answer.</summary>
    public static uint? ReadInput(string monitorId)
    {
        uint? result = null;
        ForEachMonitor((index, id, monitor) =>
        {
            if (id == monitorId && GetVCPFeatureAndVCPFeatureReply(monitor.Handle, InputSource, IntPtr.Zero, out uint current, out _) && (current & 0xFF) != 0) result = current & 0xFF;
        });
        return result;
    }

    /// <summary>Asks the monitor with this index to show another input. False when it refuses the command.</summary>
    public static bool SetInput(int monitorIndex, uint input) => SetInput((index, _) => index == monitorIndex, input);

    /// <summary>The same for the monitor with this <see cref="MonitorInfo.Id"/>, whatever was plugged in or out since.</summary>
    public static bool SetInput(string monitorId, uint input) => SetInput((_, id) => id == monitorId, input);

    private static bool SetInput(Func<int, string, bool> isMonitor, uint input)
    {
        bool done = false;
        ForEachMonitor((index, id, monitor) =>
        {
            if (isMonitor(index, id))
                done = SetVCPFeature(monitor.Handle, InputSource, input);
        });
        return done;
    }

    private static string Capabilities(IntPtr handle)
    {
        if (!GetCapabilitiesStringLength(handle, out uint length) || length == 0)
            return "";
        var text = new StringBuilder((int)length);
        return CapabilitiesRequestAndCapabilitiesReply(handle, text, length) ? text.ToString() : "";
    }

    private static void ForEachMonitor(Action<int, string, PhysicalMonitor> action)
    {
        int index = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (screen, _, _, _) =>
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out uint count) || count == 0)
                return true;
            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors))
                return true;
            try
            {
                for (uint i = 0; i < count; i++)
                    action(index++, DeviceId(screen, i), monitors[i]);
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }
            return true;
        }, IntPtr.Zero);
    }

    // \\?\DISPLAY#GSM7706#...: model and connection of a monitor.
    private static string DeviceId(IntPtr screen, uint number)
    {
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        const uint interfaceName = 1;
        return GetMonitorInfo(screen, ref info) && EnumDisplayDevices(info.Device, number, ref device, interfaceName) && device.Id.Length > 0
            ? device.Id : $"{info.Device}#{number}";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ScreenInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Key;
    }

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref ScreenInfo info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint number, ref DisplayDevice result, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    private delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc callback, IntPtr data);

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetCapabilitiesStringLength(IntPtr monitor, out uint length);

    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)]
    private static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr monitor, StringBuilder capabilities, uint length);

    [DllImport("dxva2.dll")]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, IntPtr type, out uint current, out uint maximum);

    [DllImport("dxva2.dll")]
    private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}
