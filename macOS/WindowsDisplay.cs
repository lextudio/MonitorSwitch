using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace MonitorSwitch.Mac;

/// <summary>What Windows knows about a display beside DDC/CI: its EDID and the kind of cable to it.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDisplay
{
    /// <summary>The EDID of a display by its device name, <c>\\?\DISPLAY#GSM7706#...</c>; null without one.</summary>
    public static byte[]? Edid(string id)
    {
        string[] parts = id.Split('#');
        if (parts.Length < 3) return null;
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
        return key?.GetValue("EDID") is byte[] { Length: >= 128 } edid ? edid : null;
    }

    /// <summary>The serial number in letters, which not every display has.</summary>
    public static string Serial(byte[] edid)
    {
        for (int at = 54; at <= 108; at += 18)
            if (edid[at] == 0 && edid[at + 1] == 0 && edid[at + 3] == 0xFF)
                return Encoding.ASCII.GetString(edid, at + 5, 13).Split('\n')[0].Trim();
        return "";
    }

    /// <summary>The input codes that fit the plug this computer uses for the display; empty when that is not known.</summary>
    public static int[] InputsOfCable(string id)
    {
        const uint activePaths = 2;
        if (GetDisplayConfigBufferSizes(activePaths, out uint pathCount, out uint modeCount) != 0) return [];
        const int pathSize = 72, modeSize = 64, targetOffset = 20;
        var paths = new byte[pathCount * pathSize];
        if (QueryDisplayConfig(activePaths, ref pathCount, paths, ref modeCount, new byte[modeCount * modeSize], IntPtr.Zero) != 0) return [];
        for (int i = 0; i < pathCount; i++)
        {
            // DISPLAYCONFIG_TARGET_DEVICE_NAME: type, size, adapter and target; then flags, connector, ids, name and device name.
            var name = new byte[420];
            BitConverter.GetBytes(2).CopyTo(name, 0);
            BitConverter.GetBytes(name.Length).CopyTo(name, 4);
            Array.Copy(paths, i * pathSize + targetOffset, name, 8, 12);
            if (DisplayConfigGetDeviceInfo(name) != 0) continue;
            if (!string.Equals(Encoding.Unicode.GetString(name, 164, 256).Split('\0')[0], id, StringComparison.OrdinalIgnoreCase)) continue;
            return BitConverter.ToInt32(name, 24) switch
            {
                0 => [1, 2],    // VGA
                4 => [3, 4],    // DVI
                5 => [17, 18],  // HDMI
                10 => [15, 16], // DisplayPort
                _ => [],
            };
        }
        return [];
    }

    public static string FormOfThisComputer()
    {
        const byte noBattery = 128, unknown = 255;
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string named = DeviceArt.FormOf($"{bios?.GetValue("SystemFamily")} {bios?.GetValue("SystemProductName")}");
        if (named is DeviceArt.Mini or DeviceArt.Laptop) return named;
        return !GetSystemPowerStatus(out var power) || power.Battery == unknown ? named : power.Battery == noBattery ? DeviceArt.Tower : DeviceArt.Laptop;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Line, Battery, Percent, Saver;
        public int Seconds, FullSeconds;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] byte[] paths, ref uint modeCount, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] request);
}
