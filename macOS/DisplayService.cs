using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace MonitorSwitch.Mac;

/// <summary>Finds the displays and sets their input: DDC/CI of Windows itself, m1ddc on a Mac.</summary>
internal static class DisplayService
{
    /// <summary>The device type of this computer, as the device list names it.</summary>
    public static string ThisSystem => OperatingSystem.IsWindows() ? "Windows" : "macOS";

    /// <summary>What kind of computer this is, one of the forms of <see cref="DeviceArt"/>; empty until the displays were listed, or when nothing tells it.</summary>
    public static string ThisForm { get; private set; } = OperatingSystem.IsWindows() ? WindowsDisplay.FormOfThisComputer() : "";

    /// <summary>Why the last list of a Mac is empty, as far as known.</summary>
    public static string? Problem { get; private set; }

    // Talking DDC/CI takes up to some seconds, so it never runs on the UI thread.
    public static Task<List<DisplayInfo>> ListAsync() => TestDisplay.File != null ? Task.FromResult(TestDisplay.List()) : OperatingSystem.IsWindows() ? Task.Run(ListWindows) : ListMacAsync();

    /// <summary>The selectors of the displays <see cref="ListAsync"/> would find now: quick enough to ask again and again.</summary>
    public static async Task<List<string>> SelectorsAsync()
    {
        if (TestDisplay.File != null) return TestDisplay.List().Select(display => display.Selector).ToList();
        if (OperatingSystem.IsWindows()) return await Task.Run(Ddc.Ids);
        try { return DisplayInfo.Parse(await M1Ddc.RunAsync("display", "list", "detailed")).Select(display => display.Selector).ToList(); }
        catch (Exception) { return []; }
    }

    /// <summary>The name of this computer in a test; null otherwise.</summary>
    public static string? TestName => TestDisplay.Name;

    /// <summary>The input a display shows now; null when it does not answer.</summary>
    public static async Task<int?> ReadInputAsync(DisplayInfo display)
    {
        if (TestDisplay.File != null) return TestDisplay.Read();
        if (OperatingSystem.IsWindows()) return (int?)await Task.Run(() => Ddc.ReadInput(display.Selector));
        try { return int.TryParse((await M1Ddc.RunAsync("display", display.Selector, "get", "input")).Trim(), out int value) && value is > 0 and < 256 ? value : null; }
        catch (Exception) { return null; } // Some monitors do not support input readback.
    }

    public static async Task SetInputAsync(DisplayInfo display, int input)
    {
        if (TestDisplay.File != null) TestDisplay.Set(input);
        else if (!OperatingSystem.IsWindows())
            await M1Ddc.RunAsync("display", display.Selector, "set", "input", input.ToString());
        else if (!await Task.Run(() => Ddc.SetInput(display.Selector, (uint)input)))
            throw new InvalidOperationException("显示器没有接受指令。请检查连接和 DDC/CI 设置。");
    }

    [SupportedOSPlatform("windows")]
    private static List<DisplayInfo> ListWindows() => Ddc.Query().Select(monitor =>
    {
        var display = new DisplayInfo
        {
            Name = monitor.Name,
            Selector = monitor.Id,
            Manufacturer = Manufacturer(monitor.Id),
            Read = (int)monitor.Current,
            CanControl = true,
            Inputs = monitor.Inputs.Select(input => (int)input).ToList(),
        };
        if (WindowsDisplay.Edid(monitor.Id) is { } edid)
        {
            display.PeerKey = Convert.ToHexString(edid, 8, 2) + "-" + Convert.ToHexString(edid, 16, 2);
            display.Serial = WindowsDisplay.Serial(edid);
        }
        // The display can be showing another computer. The cable says where this one is, unless an adapter changes the plug:
        // it is sure only when both agree.
        var cable = display.Inputs.Intersect(WindowsDisplay.InputsOfCable(monitor.Id)).ToList();
        display.OwnInput = cable.Count == 0 || cable.Contains(display.Read.Value) ? display.Read : cable.Count == 1 ? cable[0] : null;
        display.OwnInputSure = cable.Count == 1 && cable[0] == display.Read;
        display.OwnInputRead = cable.Count != 1;
        display.InputEvidence = cable.Count == 1 ? "cable" : "current";
        return display;
    }).ToList();

    // \\?\DISPLAY#GSM7706#...: the maker's three letters, then the number of the product.
    private static string Manufacturer(string id)
    {
        string[] parts = id.Split('#');
        return parts.Length > 1 && parts[1].Length >= 3 ? parts[1][..3] : "未知厂商";
    }

    // "Model Name: Mac mini"; the model number of a new Mac does not say what it is.
    private static async Task<string> MacModelAsync()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/sbin/system_profiler", "SPHardwareDataType") { UseShellExecute = false, RedirectStandardOutput = true })!;
            string output = await process.StandardOutput.ReadToEndAsync();
            string model = Regex.Match(output, @"Model Name:\s*(.+)").Groups[1].Value.Trim();
            return model == "Mac Pro" ? "tower" : model;
        }
        catch (Exception) { return ""; }
    }

    private static async Task<List<DisplayInfo>> ListMacAsync()
    {
        if (ThisForm.Length == 0) ThisForm = DeviceArt.FormOf(await MacModelAsync());
        List<DisplayInfo> found;
        Problem = null;
        try { found = DisplayInfo.Parse(await M1Ddc.RunAsync("display", "list", "detailed")); }
        catch (Exception e) { Problem = e.Message; return new List<DisplayInfo>(); }
        var identifications = MacEdid.Connected();
        foreach (var display in found)
        {
            display.Read = await ReadInputAsync(display);
            display.CanControl = display.Read != null;
            // Many displays say 1.0.0.0 at every HDMI input, so only the second one is sure.
            int? hdmi = MacEdid.HdmiInput(identifications, display.Edid);
            (display.OwnInput, display.OwnInputRead, display.OwnInputSure) = (hdmi ?? display.Read, hdmi == null, hdmi == 18);
            display.InputEvidence = hdmi.HasValue ? "edid" : display.Read.HasValue ? "current" : "unknown";
        }
        return found;
    }
}
