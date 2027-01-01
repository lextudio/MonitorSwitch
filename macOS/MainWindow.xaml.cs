using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
        Loaded += async (_, _) => { MacWindowChrome.Apply(); await RefreshAsync(); };
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private readonly List<DisplayInfo> displays = new();
    private DisplayInfo? selectedDisplay;
    private static Brush Brush(string value) => (Brush)new BrushConverter().ConvertFromString(value)!;

    private async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        RefreshButton.IsEnabled = false;
        string? previous = selectedDisplay?.Selector;
        try
        {
            List<DisplayInfo> found;
            try { found = DisplayInfo.Parse(await M1Ddc.RunAsync("display", "list", "detailed")); }
            catch (Exception) { found = new List<DisplayInfo>(); }
            foreach (var display in found)
            {
                try
                {
                    string current = (await M1Ddc.RunAsync("display", display.Selector, "get", "input")).Trim();
                    if (int.TryParse(current, out int value)) display.Current = value;
                }
                catch (Exception) { /* Some monitors do not support input readback. */ }
            }
            displays.Clear(); displays.AddRange(found);
            selectedDisplay = displays.FirstOrDefault(d => d.Selector == previous) ?? displays.FirstOrDefault();
            Render();
            Status.Text = displays.Count == 0 ? "没有找到显示器。请检查连接和 DDC/CI 设置。" : "端口为常见输入代码，请按显示器的实际接口编辑。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { busy = false; RefreshButton.IsEnabled = true; }
    }

    private void Render()
    {
        MonitorList.Children.Clear();
        foreach (var display in displays)
        {
            bool selected = display == selectedDisplay;
            var button = new Button { Content = "▣   " + display.Name, Padding = new Thickness(11, 10, 8, 10), Margin = new Thickness(0, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brush(selected ? "#DCE4F6" : "#F5F6F9"), Foreground = Brush(selected ? "#315C9F" : "#4E5665"), BorderThickness = new Thickness(0), FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal };
            button.Click += (_, _) => { selectedDisplay = display; Render(); };
            MonitorList.Children.Add(button);
        }
        PageHost.Content = selectedDisplay == null ? new TextBlock { Text = "连接一台显示器开始使用", Foreground = Brush("#8B93A2"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center } : CreateMonitorPage(selectedDisplay);
    }

    private UIElement CreateMonitorPage(DisplayInfo display)
    {
        var panel = new StackPanel();
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        panel.Children.Add(new TextBlock { Text = "显示器", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("#8C94A3"), Margin = new Thickness(0, 0, 0, 7) });
        panel.Children.Add(new TextBlock { Text = display.Name, FontSize = 29, FontWeight = FontWeights.SemiBold, Foreground = Brush("#242938") });
        panel.Children.Add(new TextBlock { Text = $"{display.Manufacturer}  ·  已连接", FontSize = 13, Foreground = Brush("#8A92A1"), Margin = new Thickness(1, 6, 0, 22) });

        var entries = settings.ForDisplay(display.Selector);
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var add = new Button { Content = "+  添加接口", Padding = new Thickness(12, 7, 12, 7), Background = Brush("#E9EDF5"), Foreground = Brush("#4D668D"), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(add, Dock.Right); toolbar.Children.Add(add);
        toolbar.Children.Add(new TextBlock { Text = "左键切换设备 · 右键编辑或删除", Foreground = Brush("#8C94A3"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(toolbar);
        add.Click += (_, _) => { var entry = new InputEntry(); if (EditEntry(entry, true)) { entries.Add(entry); Save(); Render(); } };
        panel.Children.Add(CreateConnectionDiagram(display, entries));
        panel.Children.Add(new TextBlock { Text = $"DISPLAY ID  {display.Selector}\nEDID  {display.Edid}", Foreground = Brush("#ADB3BE"), FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0) });
        return scroll;
    }

    private UIElement CreateConnectionDiagram(DisplayInfo display, List<InputEntry> entries)
    {
        var container = new Border { Background = Brush("#E8EDF7"), CornerRadius = new CornerRadius(18), Padding = new Thickness(20, 20, 20, 18), Margin = new Thickness(0, 0, 0, 25) };
        var diagram = new StackPanel(); container.Child = diagram;
        var screen = new Border { Width = 220, Height = 128, Padding = new Thickness(5), CornerRadius = new CornerRadius(10), Background = Brush("#424D61"), HorizontalAlignment = HorizontalAlignment.Center };
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#A9C4F0"), 0));
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#A3A8DE"), 0.55));
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#E3BFD3"), 1));
        screen.Child = new Border { Background = gradient, CornerRadius = new CornerRadius(4), Child = new TextBlock { Text = display.Name, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        diagram.Children.Add(screen);
        diagram.Children.Add(new Border { Width = 20, Height = 10, Background = Brush("#AEB9CC"), HorizontalAlignment = HorizontalAlignment.Center });
        diagram.Children.Add(new Border { Width = 75, Height = 5, CornerRadius = new CornerRadius(3), Background = Brush("#AEB9CC"), HorizontalAlignment = HorizontalAlignment.Center });
        if (entries.Count == 0) return container;
        int activeIndex = display.Current.HasValue ? entries.FindIndex(e => e.Code == display.Current.Value) : -1;
        Brush wire = Brush("#AABAD2");
        Brush activeWire = Brush("#5384D1");
        diagram.Children.Add(new Border { Width = activeIndex >= 0 ? 3 : 2, Height = 25, Background = activeIndex >= 0 ? activeWire : wire, HorizontalAlignment = HorizontalAlignment.Center });
        var grid = new Grid { MinWidth = entries.Count * 118.0, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < entries.Count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i]; bool active = entry.Code == display.Current;
            var junction = new Grid(); Grid.SetColumn(junction, i); grid.Children.Add(junction);
            junction.ColumnDefinitions.Add(new ColumnDefinition()); junction.ColumnDefinitions.Add(new ColumnDefinition());
            double root = entries.Count / 2.0;
            double target = activeIndex + 0.5;
            bool OnActivePath(double midpoint) => activeIndex >= 0 && midpoint > Math.Min(root, target) && midpoint < Math.Max(root, target);
            bool leftActive = OnActivePath(i + 0.25);
            bool rightActive = OnActivePath(i + 0.75);
            if (i > 0) junction.Children.Add(new Border { Background = leftActive ? activeWire : wire, Height = leftActive ? 3 : 2, VerticalAlignment = VerticalAlignment.Top });
            if (i < entries.Count - 1)
            {
                var right = new Border { Background = rightActive ? activeWire : wire, Height = rightActive ? 3 : 2, VerticalAlignment = VerticalAlignment.Top };
                Grid.SetColumn(right, 1); junction.Children.Add(right);
            }
            var branch = new Border { Background = i == activeIndex ? activeWire : wire, Width = i == activeIndex ? 3 : 2, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumnSpan(branch, 2); junction.Children.Add(branch);
            var device = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            string iconType = entry.Type == "未知" && active && string.IsNullOrWhiteSpace(entry.Name) ? "macOS" : entry.Type;
            bool mini = entry.Name.Contains("mini", StringComparison.OrdinalIgnoreCase);
            bool tower = entry.Name.Contains("pc", StringComparison.OrdinalIgnoreCase) || entry.Name.Contains("desktop", StringComparison.OrdinalIgnoreCase);
            if (mini)
            {
                device.Children.Add(new Border { Width = 65, Height = 40, CornerRadius = new CornerRadius(9), Background = Brush("#D4DCE9"), BorderBrush = Brush("#A9B5C8"), BorderThickness = new Thickness(1), Child = DeviceIcon(iconType, active), Margin = new Thickness(0, 4, 0, 4) });
            }
            else if (tower)
            {
                device.Children.Add(new Border { Width = 39, Height = 48, CornerRadius = new CornerRadius(5), Background = Brush("#637187"), Padding = new Thickness(4), Child = new Border { Background = Brush("#F8FAFD"), CornerRadius = new CornerRadius(2), Child = DeviceIcon(iconType, active) } });
            }
            else
            {
                var deviceScreen = new Border { Width = 62, Height = 43, Padding = new Thickness(3), CornerRadius = new CornerRadius(5), Background = Brush("#637187"), Child = new Border { Background = Brush("#F8FAFD"), CornerRadius = new CornerRadius(2), Child = DeviceIcon(iconType, active) } };
                device.Children.Add(deviceScreen);
                device.Children.Add(new Border { Width = 74, Height = 5, CornerRadius = new CornerRadius(2), Background = Brush("#A9B5C8"), HorizontalAlignment = HorizontalAlignment.Center });
            }
            string label = string.IsNullOrWhiteSpace(entry.Name) ? (iconType == "macOS" && active ? "这台 Mac（推测）" : entry.Type == "未知" ? "未知设备" : entry.Type + " 设备") : entry.Name;
            device.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = Brush("#4C5C76"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 112, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 2) });
            device.Children.Add(new TextBlock { Text = InputName(entry.Code), Foreground = Brush("#8798B1"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center });
            var deviceButton = new Button { Content = device, Background = Brushes.Transparent, Padding = new Thickness(6, 2, 6, 4), HorizontalContentAlignment = HorizontalAlignment.Center, ToolTip = $"{label} · 左键切换，右键编辑" };
            deviceButton.Click += async (_, _) => await SwitchDeviceAsync(display, entry);
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = "编辑设备…" };
            editItem.Click += (_, _) => { if (EditEntry(entry, false)) { Save(); Render(); } };
            var removeItem = new MenuItem { Header = "删除接口" };
            removeItem.Click += (_, _) => { settings.ForDisplay(display.Selector).Remove(entry); Save(); Render(); };
            menu.Items.Add(editItem); menu.Items.Add(removeItem); deviceButton.ContextMenu = menu;
            Grid.SetColumn(deviceButton, i); Grid.SetRow(deviceButton, 1); grid.Children.Add(deviceButton);
        }
        diagram.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return container;
    }

    private async Task SwitchDeviceAsync(DisplayInfo display, InputEntry entry)
    {
        if (busy) return;
        if (entry.Code == display.Current) { Status.Text = $"{InputName(entry.Code)} 已是当前输入。"; return; }
        busy = true;
        try
        {
            await M1Ddc.RunAsync("display", display.Selector, "set", "input", entry.Code.ToString());
            Status.Text = $"已发送切换到 {InputName(entry.Code)} 的指令；刷新可重新读取当前输入。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { busy = false; }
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

    private static UIElement DeviceIcon(string type, bool active)
    {
        var canvas = new Canvas { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Brush color = Brush(active ? "#5A83C5" : "#7B879B");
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

    private bool EditEntry(InputEntry entry, bool adding)
    {
        var dialog = new Window { Title = adding ? "添加输入接口" : "编辑设备", Width = 400, Height = 325, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("#F7F7FA") };
        var panel = new StackPanel { Margin = new Thickness(22) };
        dialog.Content = panel;
        panel.Children.Add(new TextBlock { Text = "输入代码（十进制，例如 HDMI 1 = 17）" });
        var code = new TextBox { Text = entry.Code.ToString(), Margin = new Thickness(0, 4, 0, 10) }; panel.Children.Add(code);
        panel.Children.Add(new TextBlock { Text = "设备名称" });
        var name = new TextBox { Text = entry.Name, Margin = new Thickness(0, 4, 0, 10) }; panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = "设备类型" });
        var type = new ComboBox { Margin = new Thickness(0, 4, 0, 16) };
        foreach (string value in new[] { "未知", "macOS", "Windows", "Linux", "游戏机", "其他" }) type.Items.Add(value);
        type.SelectedItem = entry.Type; if (type.SelectedIndex < 0) type.SelectedIndex = 0; panel.Children.Add(type);
        var save = new Button { Content = "保存", Padding = new Thickness(14, 7, 14, 7), Background = Brush("#DCE9FC"), Foreground = Brush("#315C9F"), HorizontalAlignment = HorizontalAlignment.Right }; panel.Children.Add(save);
        save.Click += (_, _) =>
        {
            if (!int.TryParse(code.Text, out int value) || value < 1 || value > 255) { MessageBox.Show("输入代码必须是 1 到 255 之间的整数。"); return; }
            entry.Code = value; entry.Name = name.Text.Trim(); entry.Type = (string)type.SelectedItem; dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true;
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

    public static void Apply()
    {
        if (!OperatingSystem.IsMacOS()) return;
        IntPtr app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        IntPtr window = Send(app, sel_registerName("keyWindow"));
        if (window == IntPtr.Zero) return;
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
    public int? Current { get; set; }
    public static List<DisplayInfo> Parse(string output)
    {
        var displays = new List<DisplayInfo>(); DisplayInfo? current = null;
        foreach (string line in output.Split('\n'))
        {
            var header = Regex.Match(line, @"^\[(\d+)\]\s+(.+?)\s+\(([0-9A-Fa-f-]{36})\)\s*$");
            if (header.Success) { current = new DisplayInfo { Name = header.Groups[2].Value, Selector = header.Groups[3].Value }; displays.Add(current); continue; }
            if (current == null) continue;
            var detail = Regex.Match(line, @"^\s*-\s*([^:]+):\s*(.*)$");
            if (!detail.Success) continue;
            if (detail.Groups[1].Value.Trim() == "Manufacturer") current.Manufacturer = detail.Groups[2].Value.Trim();
            if (detail.Groups[1].Value.Trim() == "EDID UUID") current.Edid = detail.Groups[2].Value.Trim();
        }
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
}

internal sealed class Settings
{
    private static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorSwitch", "macos-settings.json");
    public Dictionary<string, List<InputEntry>> Displays { get; set; } = new();
    public List<InputEntry> ForDisplay(string id)
    {
        if (!Displays.TryGetValue(id, out var list)) Displays[id] = list = new[] { 17, 18, 15 }.Select(code => new InputEntry { Code = code }).ToList();
        return list;
    }
    public static Settings Load()
    {
        try { return File.Exists(FileName) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) ?? new Settings() : new Settings(); }
        catch (Exception) { return new Settings(); }
    }
    public void Save() { Directory.CreateDirectory(Path.GetDirectoryName(FileName)!); File.WriteAllText(FileName, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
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
