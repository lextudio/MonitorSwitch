namespace MonitorSwitch.Mac;

/// <summary>Finds the displays and sets their input: DDC/CI of Windows itself, m1ddc on a Mac.</summary>
internal static class DisplayService
{
    /// <summary>The device type of this computer, as the device list names it.</summary>
    public static string ThisSystem => OperatingSystem.IsWindows() ? "Windows" : "macOS";

    // Talking DDC/CI takes up to some seconds, so it never runs on the UI thread.
    public static Task<List<DisplayInfo>> ListAsync() => OperatingSystem.IsWindows() ? Task.Run(ListWindows) : ListMacAsync();

    public static async Task SetInputAsync(DisplayInfo display, int input)
    {
        if (!OperatingSystem.IsWindows())
            await M1Ddc.RunAsync("display", display.Selector, "set", "input", input.ToString());
        else if (!await Task.Run(() => Ddc.SetInput(display.Selector, (uint)input)))
            throw new InvalidOperationException("显示器没有接受指令。请检查连接和 DDC/CI 设置。");
    }

    private static List<DisplayInfo> ListWindows() => Ddc.Query().Select(monitor => new DisplayInfo
    {
        Name = monitor.Name,
        Selector = monitor.Id,
        Manufacturer = Manufacturer(monitor.Id),
        Current = (int)monitor.Current,
        Inputs = monitor.Inputs.Select(input => (int)input).ToList(),
    }).ToList();

    // \\?\DISPLAY#GSM7706#...: the maker's three letters, then the number of the product.
    private static string Manufacturer(string id)
    {
        string[] parts = id.Split('#');
        return parts.Length > 1 && parts[1].Length >= 3 ? parts[1][..3] : "未知厂商";
    }

    private static async Task<List<DisplayInfo>> ListMacAsync()
    {
        List<DisplayInfo> found;
        try { found = DisplayInfo.Parse(await M1Ddc.RunAsync("display", "list", "detailed")); }
        catch (Exception) { return new List<DisplayInfo>(); }
        foreach (var display in found)
        {
            try
            {
                string current = (await M1Ddc.RunAsync("display", display.Selector, "get", "input")).Trim();
                if (int.TryParse(current, out int value)) display.Current = value;
            }
            catch (Exception) { /* Some monitors do not support input readback. */ }
        }
        return found;
    }
}
