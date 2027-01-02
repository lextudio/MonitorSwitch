using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

public partial class MainWindow : Window
{
    private readonly Settings settings = Settings.Load();
    private bool busy;

    public MainWindow()
    {
        InitializeComponent();
        PlatformText.Text = $"MonitorSwitch {PeerUpdate.ThisVersion}  ·  {MachineName}";
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(System.Windows.Controls.TextBlock.TextProperty, typeof(System.Windows.Controls.TextBlock)).AddValueChanged(Status, (_, _) => Diagnostics.Note(Status.Text));
        SourceInitialized += (_, _) => WindowsTray.Attach(this);
        Loaded += async (_, _) => { KeepChrome(); await RefreshAsync(); StartPeers(); WatchDisplays(); StartTablets(); Started(); };
        Closed += (_, _) => StopPeers();
    }

    // OpenAvalon gives the window its own title bar again whenever it applies a change of the window, also after it was loaded.
    private void KeepChrome()
    {
        if (!OperatingSystem.IsMacOS()) return;
        void Later() => Dispatcher.BeginInvoke(() => MacWindowChrome.Apply(Title), System.Windows.Threading.DispatcherPriority.Background);
        Activated += (_, _) => Later();
        Deactivated += (_, _) => Later();
        IsEnabledChanged += (_, _) => Later();
        StateChanged += (_, _) => Later();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => MacWindowChrome.Apply(Title);
        timer.Start();
        MacWindowChrome.Apply(Title);
    }

    private async void Started()
    {
        PeerUpdate.ReportStarted();
        if (Environment.GetCommandLineArgs().Contains("--minimized")) WindowState = WindowState.Minimized;
        if (Environment.GetCommandLineArgs().Contains("--updated")) Status.Text = $"已更新到 {PeerUpdate.ThisVersion}。";
        // The program before needs a moment to end.
        await Task.Delay(TimeSpan.FromSeconds(10));
        try { PeerUpdate.RemovePrevious(); } catch (Exception) { /* next time */ }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private readonly List<DisplayInfo> displays = new();
    private static Brush Brush(string value) => (Brush)new BrushConverter().ConvertFromString(value)!;

    private async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        RefreshButton.IsEnabled = false;
        try
        {
            var found = await DisplayService.ListAsync();
            displays.RemoveAll(display => !display.IsRemote || found.Any(other => IsSame(other, display.PeerKey, display.SerialHash)));
            displays.InsertRange(0, found);
            LearnOwnInputs(displays);
            foreach (var display in found) TakeOver(display, display.Read);
            SyncDisplays();
            LearnFromPeers();
            Render();
            peers?.Update();
            Status.Text = DisplayStatus();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { busy = false; RefreshButton.IsEnabled = true; }
    }

    private void Render()
    {
        if (dragging) return; // it is drawn when the user lets go
        RenderPeers();
        PageHost.Content = CreateSpace();
    }

    private async Task ReleaseSignalAsync(DisplayInfo display)
    {
        if (busy) return;
        if (MessageBox.Show("将暂时停止此 Mac 向这台显示器输出视频，并在约 8 秒后尝试恢复。显示器会自动选择输入，无法保证选择目标设备。必须保持 MacBook 内建屏幕开启。\n\n如果恢复失败，可能需要重新连接显示器或重启。继续吗？", "实验性自动切换", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        string helper = Path.Combine(AppContext.BaseDirectory, "recovery-helper", "SignalRecovery.dll");
        if (!File.Exists(helper)) { Status.Text = "找不到信号恢复程序，请重新构建应用。"; return; }
        string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "/usr/local/share/dotnet", "dotnet");
        if (!File.Exists(dotnet)) { Status.Text = "找不到 .NET 运行时，无法启动恢复程序。"; return; }
        busy = true;
        try
        {
            using var process = new Process { StartInfo = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
            process.StartInfo.ArgumentList.Add(helper); process.StartInfo.ArgumentList.Add(display.Selector);
            process.Start();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is string line) Status.Text = line;
            await process.WaitForExitAsync();
            string error = await stderr;
            if (process.ExitCode != 0 && !string.IsNullOrWhiteSpace(error)) Status.Text = error.Trim();
        }
        catch (Exception ex) { Status.Text = $"恢复程序无法启动：{ex.Message}"; }
        finally { busy = false; }
    }

    private static FrameworkElement DeviceIcon(string type, bool active, string? tint = null)
    {
        var canvas = new Canvas { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Brush color = Brush(tint ?? (active ? "#3F74CB" : "#66738A"));
        void Shape(string data, Brush fill)
        {
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Fill = fill });
        }

        switch (type)
        {
            case "Windows":
                Shape("M2,3 L11,3 L11,11 L2,11 Z M13,3 L22,3 L22,11 L13,11 Z M2,13 L11,13 L11,21 L2,21 Z M13,13 L22,13 L22,21 L13,21 Z", color);
                break;
            case "macOS":
                Shape("M12,6 C9,3.5 4,5.4 4,10 C4,13.7 6.2,18.7 8.7,20 C10,20.6 11,19.6 12.2,19.6 C13.5,19.6 14.3,20.6 15.7,20 C17.5,19.2 19,16.4 19.6,14.7 C17.1,13.4 17,10.2 19.3,8.7 C17.8,5.7 14.7,4.3 12,6 Z M12.2,4.7 C12.4,2.4 14.3,0.8 16.4,1 C16.3,3.1 14.7,4.9 12.2,4.7 Z", color);
                break;
            case "Linux":
                Shape("M12,2 C8,2 6.8,5.3 6.8,9 C6.8,11.8 5.1,13.8 4.6,17.1 C4.2,19.9 6.5,21.3 12,21.3 C17.5,21.3 19.8,19.9 19.4,17.1 C18.9,13.8 17.2,11.8 17.2,9 C17.2,5.3 16,2 12,2 Z", color);
                Shape("M12,10 C8.9,10 7.7,13.6 7.7,16.5 C7.7,18.5 9.3,19.5 12,19.5 C14.7,19.5 16.3,18.5 16.3,16.5 C16.3,13.6 15.1,10 12,10 Z M9,6 L10.4,6 L10.4,8 L9,8 Z M13.6,6 L15,6 L15,8 L13.6,8 Z", Brushes.White);
                Shape("M10,9 L14,9 L12,11 Z", Brush("#E6A444"));
                break;
            default:
                Shape("M3,4 L21,4 L21,17 L3,17 Z M5,6 L5,15 L19,15 L19,6 Z M9,18 L15,18 L16,20 L8,20 Z", color);
                break;
        }
        return canvas;
    }

    private void Save() { try { settings.Save(); } catch (Exception ex) { MessageBox.Show($"无法保存设置：{ex.Message}"); } }
    private static string InputName(int value) => value switch { 15 => "DisplayPort 1", 16 => "DisplayPort 2", 17 => "HDMI 1", 18 => "HDMI 2", 27 => "USB-C", _ => $"输入 {value}" };
}

internal static class MacWindowChrome
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendUnsigned(IntPtr receiver, IntPtr selector, nuint value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr receiver, IntPtr selector, bool value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendObject(IntPtr receiver, IntPtr selector, IntPtr value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetObject(IntPtr receiver, IntPtr selector, IntPtr value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr StringFromUtf8(IntPtr receiver, IntPtr selector, string value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Color(IntPtr receiver, IntPtr selector, double red, double green, double blue, double alpha);

    /// <summary>Lets the title bar look like a part of the window with this title, whether or not it is the one in front: after an update
    /// the program starts behind the others. Does nothing when it is so already.</summary>
    public static void Apply(string title)
    {
        if (!OperatingSystem.IsMacOS()) return;
        IntPtr app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        IntPtr windows = Send(app, sel_registerName("windows")), wanted = StringFromUtf8(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), title), window = IntPtr.Zero;
        for (nint i = 0, count = Send(windows, sel_registerName("count")); i < count && window == IntPtr.Zero; i++)
        {
            IntPtr one = SendObject(windows, sel_registerName("objectAtIndex:"), i);
            if ((byte)SendObject(Send(one, sel_registerName("title")), sel_registerName("isEqualToString:"), wanted) != 0) window = one;
        }
        if (window == IntPtr.Zero || (byte)Send(window, sel_registerName("titlebarAppearsTransparent")) != 0) return;
        IntPtr name = StringFromUtf8(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), "NSAppearanceNameAqua");
        IntPtr appearance = SendObject(objc_getClass("NSAppearance"), sel_registerName("appearanceNamed:"), name);
        SetObject(window, sel_registerName("setAppearance:"), appearance);
        IntPtr color = Color(objc_getClass("NSColor"), sel_registerName("colorWithSRGBRed:green:blue:alpha:"), 238.0 / 255, 240.0 / 255, 245.0 / 255, 1);
        SetObject(window, sel_registerName("setBackgroundColor:"), color);
        SendBool(window, sel_registerName("setTitlebarAppearsTransparent:"), true);
        SendUnsigned(window, sel_registerName("setTitleVisibility:"), 1);
    }
}

internal sealed class DisplayInfo
{
    public string Name { get; set; } = "显示器";
    public string Selector { get; set; } = "";
    public string Manufacturer { get; set; } = "未知厂商";
    public string Edid { get; set; } = "未知";
    /// <summary>The input it shows, as the computer in charge says.</summary>
    public int? Current { get; set; }
    /// <summary>The input this computer has read itself.</summary>
    public int? Read { get; set; }
    /// <summary>This computer gets answers from the display, so it can switch it.</summary>
    public bool CanControl { get; set; }
    /// <summary>How many times in a row the display has not answered.</summary>
    public int Missed { get; set; }
    /// <summary>Known from another computer only: the hash of its serial number; null for a display of this computer.</summary>
    public string? RemoteSerial { get; set; }
    public bool IsRemote => RemoteSerial != null;
    /// <summary>The others only have to compare serial numbers, not to read them.</summary>
    public string SerialHash => RemoteSerial ?? (Serial.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Serial)), 0, 8));
    /// <summary>The inputs the monitor says it has; null when nobody asked it.</summary>
    public List<int>? Inputs { get; set; }
    /// <summary>Maker and time of making from the EDID. The product number is left out: many displays have another one for each input.</summary>
    public string PeerKey { get; set; } = "";
    public string Serial { get; set; } = "";
    /// <summary>The input this computer is connected to, as far as known.</summary>
    public int? OwnInput { get; set; }
    public bool OwnInputSure { get; set; }
    /// <summary>It is only the input the display showed when this computer first asked. Nothing else tells it.</summary>
    public bool OwnInputRead { get; set; }
    public string InputEvidence { get; set; } = "unknown";
    public static List<DisplayInfo> Parse(string output)
    {
        var displays = new List<DisplayInfo>(); DisplayInfo? current = null;
        var internalPort = new HashSet<DisplayInfo>();
        foreach (string line in output.Split('\n'))
        {
            var header = Regex.Match(line, @"^\[(\d+)\]\s+(.+?)\s+\(([0-9A-Fa-f-]{36})\)\s*$");
            if (header.Success) { current = new DisplayInfo { Name = header.Groups[2].Value, Selector = header.Groups[3].Value }; displays.Add(current); continue; }
            if (current == null) continue;
            var detail = Regex.Match(line, @"^\s*-\s*([^:]+):\s*(.*)$");
            if (!detail.Success) continue;
            if (detail.Groups[2].Value.Contains("/disp0@")) internalPort.Add(current);
            if (detail.Groups[1].Value.Trim() == "Manufacturer") current.Manufacturer = detail.Groups[2].Value.Trim();
            if (detail.Groups[1].Value.Trim() == "AN Serial" && detail.Groups[2].Value.Trim() is var serial && serial != "(null)") current.Serial = serial;
            if (detail.Groups[1].Value.Trim() == "EDID UUID")
            {
                current.Edid = detail.Groups[2].Value.Trim();
                // 5A6330AE-0000-0000-021B-0104A5341D78: the maker and product, then the week and year of making.
                var parts = current.Edid.Split('-');
                if (parts.Length == 5 && parts[0].Length == 8) current.PeerKey = (parts[0][..4] + "-" + parts[3]).ToUpperInvariant();
            }
        }
        // The built-in screen of a MacBook has no EDID and no input to switch. The port alone does not tell: a Mac without a
        // screen of its own can have a monitor there.
        displays.RemoveAll(display => display.Edid == "(null)" && internalPort.Contains(display));
        return displays;
    }
}

internal static class MacDisplays
{
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CG)] private static extern int CGGetActiveDisplayList(uint max, [Out] uint[] displays, out uint count);
    [DllImport(CG)] private static extern uint CGDisplayIsBuiltin(uint id);
    [DllImport("/System/Library/Frameworks/ColorSync.framework/ColorSync")] private static extern IntPtr CGDisplayCreateUUIDFromDisplayID(uint id);
    [DllImport(CF)] private static extern IntPtr CFUUIDCreateString(IntPtr allocator, IntPtr uuid);
    [DllImport(CF)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, int length, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);

    public static List<DisplayInfo> External()
    {
        var result = new List<DisplayInfo>();
        if (!OperatingSystem.IsMacOS()) return result;
        var ids = new uint[32];
        if (CGGetActiveDisplayList((uint)ids.Length, ids, out uint count) != 0) return result;
        for (int i = 0; i < count && i < ids.Length; i++)
        {
            if (CGDisplayIsBuiltin(ids[i]) != 0) continue;
            IntPtr uuid = CGDisplayCreateUUIDFromDisplayID(ids[i]);
            if (uuid == IntPtr.Zero) continue;
            IntPtr text = CFUUIDCreateString(IntPtr.Zero, uuid); CFRelease(uuid);
            if (text == IntPtr.Zero) continue;
            try
            {
                var buffer = new byte[128];
                if (!CFStringGetCString(text, buffer, buffer.Length, 0x08000100)) continue;
                string selector = System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0');
                result.Add(new DisplayInfo { Name = $"外接显示器 {result.Count + 1}", Selector = selector });
            }
            finally { CFRelease(text); }
        }
        return result;
    }
}

internal sealed class InputEntry
{
    public int Code { get; set; } = 17;
    public string Name { get; set; } = "";
    public string Type { get; set; } = "未知";
    // Learned from the computer itself over the network; what the user has typed above goes first.
    public string? PeerId { get; set; }
    public string PeerName { get; set; } = "";
    public string PeerType { get; set; } = "未知";
    public string PeerForm { get; set; } = "";
    public bool PeerSure { get; set; }
    public void ForgetPeer() => (PeerId, PeerName, PeerType, PeerForm, PeerSure) = (null, "", "未知", "", false);
}

internal sealed class Settings
{
#if DEBUG
    private const string UsualFolder = "MonitorSwitch-Debug"; // not the identity and pairings of the program in use, see LanPeers
#else
    private const string UsualFolder = "MonitorSwitch";
#endif
    /// <summary>MONITORSWITCH_DATA gives a second copy on one computer its own folder, for tests.</summary>
    public static readonly string Folder = Environment.GetEnvironmentVariable("MONITORSWITCH_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), UsualFolder);
    private static readonly string FileName = Path.Combine(Folder, OperatingSystem.IsWindows() ? "windows-settings.json" : "macos-settings.json");
    public Dictionary<string, List<InputEntry>> Displays { get; set; } = new();
    /// <summary>The input of this computer on each display, kept for the times the display shows another one.</summary>
    public Dictionary<string, int> OwnInputs { get; set; } = new();
    /// <summary>The displays this computer has reached while they showed another one.</summary>
    public HashSet<string> ControlsAway { get; set; } = new();
    /// <summary>The tablet this computer uses as a screen, to go on with it after a restart.</summary>
    public string? TabletInUse { get; set; }
    /// <summary>macOS has shown its question about recording the screen, and will not show it again.</summary>
    public bool ScreenAsked { get; set; }
    /// <summary>Where the screen for a tablet was on the desktop of Windows, x and y.</summary>
    public int[]? ScreenPlace { get; set; }
    /// <summary>It is a part of the desktop now, and has to be taken out when this program did not do it.</summary>
    public bool ScreenAttached { get; set; }
    /// <summary>Where the user has put the screens in the picture; null for the usual places.</summary>
    public ScreenArrangement? Arrangement { get; set; }
    public string PeerId { get; set; } = Guid.NewGuid().ToString();
    public bool FindPeers { get; set; } = true;
    /// <summary>Signs the updates this computer hands over.</summary>
    public string? PrivateKey { get; set; }
    /// <summary>The paired computers, by id, with the key that has to sign their updates.</summary>
    public Dictionary<string, string> Trusted { get; set; } = new();
    /// <summary>The computers the user has unpaired here: no other computer can bring them back.</summary>
    public HashSet<string> Unpaired { get; set; } = new();
    public List<InputEntry> ForDisplay(DisplayInfo display)
    {
        if (!Displays.TryGetValue(display.Selector, out var list)) Displays[display.Selector] = list = (display.Inputs ?? new List<int> { 17, 18, 15 }).Select(code => new InputEntry { Code = code }).ToList();
        return list;
    }
    public static Settings Load()
    {
        try { return File.Exists(FileName) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) ?? new Settings() : new Settings(); }
        catch (Exception) { return new Settings(); }
    }
    public void Save() { Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        // It has the private key in it. On Windows the folder is private already.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new StreamWriter(FileName, options);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(FileName, UnixFileMode.UserRead | UnixFileMode.UserWrite); // it may be an older file
        file.Write(JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal static class M1Ddc
{
    public static async Task<string> RunAsync(params string[] arguments)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("此版本需要 macOS 和 m1ddc。");
        string? executable = new[] { "/opt/homebrew/bin/m1ddc", "/usr/local/bin/m1ddc" }.FirstOrDefault(File.Exists);
        if (executable == null) throw new FileNotFoundException("找不到 m1ddc。请先运行 brew install m1ddc。");
        using var process = new Process { StartInfo = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
        foreach (string argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(); Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw new TimeoutException("m1ddc 响应超时。请检查显示器连接和 DDC/CI 设置。"); }
        string output = await stdout; string error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"m1ddc 失败：{(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim())}");
        return output;
    }
}

/// <summary>The screens of each side from left to right, by what identifies them.</summary>
internal sealed class ScreenArrangement
{
    public List<string> Above { get; set; } = [];
    public List<string> Below { get; set; } = [];
}
