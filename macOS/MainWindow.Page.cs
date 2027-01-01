using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

// What the window shows for one display, and its dialogs.
public partial class MainWindow
{
    private const double CardWidth = 128, ColumnWidth = 136;

    /// <summary>What is known of the computer at an input. What the user typed goes before what was learned.</summary>
    private sealed record Device(string Name, string Type, string Form, bool Mine, bool Online);

    private Device DeviceAt(DisplayInfo display, InputEntry entry)
    {
        bool named = !string.IsNullOrWhiteSpace(entry.Name);
        bool mine = entry.Code == display.OwnInput;
        string type = entry.Type != "未知" ? entry.Type : mine ? DisplayService.ThisSystem : entry.PeerType;
        string name = named ? entry.Name : mine ? MachineName : entry.PeerName.Length > 0 ? entry.PeerName : type == "未知" ? "未知设备" : type + " 设备";
        string form = mine ? DisplayService.ThisForm : entry.PeerForm;
        return new Device(name, type, form.Length > 0 ? form : DeviceArt.FormOf(name), mine, !mine && IsOnline(entry.PeerId));
    }

    private UIElement CreateMonitorPage(DisplayInfo display)
    {
        var entries = settings.ForDisplay(display);
        var active = entries.FirstOrDefault(entry => entry.Code == display.Current);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = display.Name, FontSize = 29, FontWeight = FontWeights.SemiBold, Foreground = Brush("#242938"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = display.Selector });
        panel.Children.Add(new TextBlock { Text = Maker(display.Manufacturer) + (active != null ? $"  ·  正在显示 {DeviceAt(display, active).Name}" : "") + (ControllersOf(display).FirstOrDefault() is { } controller ? $"  ·  由 {controller.Name} 切换" : "  ·  没有能切换它的电脑"), FontSize = 13, Foreground = Brush("#6F7888"), Margin = new Thickness(1, 4, 0, 20) });

        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var add = new Button { Content = "+  添加接口", Padding = new Thickness(12, 7, 12, 7), Background = Brush("#E9EDF5"), Foreground = Brush("#4D668D"), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(add, Dock.Right); toolbar.Children.Add(add);
        toolbar.Children.Add(new TextBlock { Text = "点击设备切换画面，右键编辑", Foreground = Brush("#6F7888"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(toolbar);
        add.Click += (_, _) => { var entry = new InputEntry(); if (EditEntry(entry, true, entries)) { entries.Add(entry); Save(); Render(); } };
        panel.Children.Add(CreateConnectionDiagram(display, entries, active));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private UIElement CreateConnectionDiagram(DisplayInfo display, List<InputEntry> entries, InputEntry? active)
    {
        // All of it scrolls together, so the wires always meet the display.
        var diagram = new StackPanel { MinWidth = entries.Count * ColumnWidth };
        diagram.Children.Add(CreateScreen(display, active));
        diagram.Children.Add(new Border { Width = 24, Height = 12, Background = Brush("#AEB9CC"), HorizontalAlignment = HorizontalAlignment.Center });
        diagram.Children.Add(new Border { Width = 82, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Brush("#9EABC1"), HorizontalAlignment = HorizontalAlignment.Center });
        if (entries.Count > 0)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < entries.Count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var wires = new WireDiagram(entries.Count, active == null ? -1 : entries.IndexOf(active));
            Grid.SetColumnSpan(wires, entries.Count); Panel.SetZIndex(wires, 1); grid.Children.Add(wires);
            for (int i = 0; i < entries.Count; i++)
            {
                var card = CreateCard(display, entries, entries[i]);
                Grid.SetColumn(card, i); Grid.SetRow(card, 1); grid.Children.Add(card);
            }
            diagram.Children.Add(grid);
        }
        return new Border
        {
            Background = Brush("#E8EDF7"), CornerRadius = new CornerRadius(18), Padding = new Thickness(0, 24, 0, 22), Margin = new Thickness(0, 0, 0, 12),
            Child = new ScrollViewer { Content = diagram, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
    }

    // The screen shows whose picture is on it.
    private UIElement CreateScreen(DisplayInfo display, InputEntry? active)
    {
        var picture = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        picture.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#4C78C4"), 0));
        picture.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#6B6FBE"), 0.6));
        picture.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9A78B8"), 1));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        if (active != null)
        {
            var device = DeviceAt(display, active);
            text.Children.Add(new Viewbox { Width = 30, Height = 30, Child = DeviceIcon(device.Type, true, "#FFFFFF"), Margin = new Thickness(0, 0, 0, 7) });
            text.Children.Add(Centered(device.Name, 14, FontWeights.SemiBold, "#FFFFFF"));
            text.Children.Add(Centered(InputName(active.Code), 11, FontWeights.Normal, "#E6EBF8"));
        }
        else
            text.Children.Add(Centered(display.Current is int current ? InputName(current) : "当前接口未知", 13, FontWeights.SemiBold, "#FFFFFF"));
        return new Border { Width = 236, Height = 138, Padding = new Thickness(5), CornerRadius = new CornerRadius(10), Background = Brush("#3F4A5E"), HorizontalAlignment = HorizontalAlignment.Center, Child = new Border { Background = picture, CornerRadius = new CornerRadius(5), Child = text } };
    }

    private Button CreateCard(DisplayInfo display, List<InputEntry> entries, InputEntry entry)
    {
        bool active = entry.Code == display.Current;
        var device = DeviceAt(display, entry);
        var content = new StackPanel();
        content.Children.Add(DeviceArt.Draw(device.Form, DeviceIcon(device.Type, active), device.Type != "未知"));
        content.Children.Add(Centered(device.Name, 12, FontWeights.SemiBold, "#3F4C63", new Thickness(0, 8, 0, 2)));
        content.Children.Add(Centered(InputName(entry.Code), 11, FontWeights.Normal, "#6F7F98"));
        content.Children.Add(Centered(device.Mine ? display.OwnInputSure ? "这台电脑" : "这台电脑（推测）" : device.Online ? "● 在线" : " ", 11, FontWeights.Normal, device.Online ? "#3E8F60" : "#6F7F98", new Thickness(0, 2, 0, 0)));
        var card = new Button
        {
            Content = content, Width = CardWidth, Padding = new Thickness(7, 12, 7, 9), HorizontalAlignment = HorizontalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brush(active ? "#FFFFFF" : "#F3F6FB"), BorderBrush = Brush(active ? "#4A80D6" : "#D5DDEA"), BorderThickness = new Thickness(active ? 2 : 1),
            ToolTip = active ? $"{device.Name}：正在显示" : $"切换到 {device.Name}（{InputName(entry.Code)}）",
        };
        System.Windows.Automation.AutomationProperties.SetName(card, $"{device.Name}，{InputName(entry.Code)}");
        card.Click += async (_, _) => await SwitchDeviceAsync(display, entry);
        var edit = new MenuItem { Header = "编辑设备…" };
        edit.Click += (_, _) => { if (EditEntry(entry, false, entries)) { Save(); Render(); } };
        var remove = new MenuItem { Header = "删除接口" };
        remove.Click += (_, _) => { entries.Remove(entry); Save(); Render(); };
        card.ContextMenu = new ContextMenu { Items = { edit, remove } };
        return card;
    }

    private static TextBlock Centered(string text, double size, FontWeight weight, string color, Thickness margin = default)
        => new() { Text = text, FontSize = size, FontWeight = weight, Foreground = Brush(color), Margin = margin, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static string Maker(string code) => code switch
    {
        "VSC" => "ViewSonic", "DEL" => "Dell", "GSM" => "LG", "SAM" => "Samsung", "ACR" => "Acer", "AUS" => "ASUS", "BNQ" => "BenQ", "PHL" => "Philips",
        "AOC" => "AOC", "LEN" => "Lenovo", "HWP" or "HPN" => "HP", "EIZ" or "ENC" => "EIZO", "APP" => "Apple", "SNY" => "Sony", "XMI" => "Xiaomi", "HUY" or "HWV" => "Huawei", _ => code,
    };

    private bool EditEntry(InputEntry entry, bool adding, List<InputEntry> entries)
    {
        var (dialog, panel) = NewDialog(adding ? "添加接口" : "编辑设备");
        panel.Children.Add(Caption("显示器接口"));
        // Any code can be typed; the list has the usual ones.
        var code = new ComboBox { IsEditable = true, FontSize = 13, Padding = new Thickness(7, 6, 7, 6), Margin = new Thickness(0, 0, 0, 14) };
        int[] usual = [15, 16, 17, 18, 27, 1, 3];
        foreach (int value in usual) code.Items.Add(CodeText(value));
        int shown = adding ? usual.FirstOrDefault(value => entries.All(other => other.Code != value), 17) : entry.Code;
        code.Text = CodeText(shown);
        panel.Children.Add(code);
        panel.Children.Add(Caption(entry.PeerName.Length > 0 ? $"设备名称（空着就用学到的 {entry.PeerName}）" : "设备名称（空着会自动学习）"));
        var name = Box(entry.Name);
        panel.Children.Add(name);
        panel.Children.Add(Caption("系统"));
        var type = new ComboBox { FontSize = 13, Padding = new Thickness(7, 6, 7, 6) };
        foreach (string value in new[] { "未知", "macOS", "Windows", "Linux", "游戏机", "其他" }) type.Items.Add(new ComboBoxItem { Content = value == "未知" ? "自动" : value, Tag = value });
        type.SelectedItem = type.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == entry.Type) ?? type.Items[0];
        panel.Children.Add(type);
        var error = Note("");
        error.Foreground = Brush("#B4483C");
        panel.Children.Add(error);
        AddDialogButtons(dialog, panel, adding ? "添加" : "保存", () =>
        {
            if (!int.TryParse(code.Text.Split('·')[^1].Trim(), out int value) || value is < 1 or > 255) { error.Text = "请选择一个接口，或输入 1 到 255 的代码。"; return false; }
            if (entries.Any(other => other != entry && other.Code == value)) { error.Text = $"{InputName(value)} 已经在图上了。"; return false; }
            if (value != entry.Code) entry.ForgetPeer();
            (entry.Code, entry.Name, entry.Type) = (value, name.Text.Trim(), (string)((ComboBoxItem)type.SelectedItem).Tag);
            return true;
        });
        return dialog.ShowDialog() == true;
    }

    private static string CodeText(int code) => InputName(code).StartsWith("输入") ? code.ToString() : $"{InputName(code)} · {code}";

    private (Window, StackPanel) NewDialog(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brush("#242938"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var dialog = new Window
        {
            Title = title, Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, FontFamily = FontFamily, Foreground = Foreground, Content = panel,
        };
        // The look of the buttons.
        dialog.Resources.MergedDictionaries.Add(Resources);
        return (dialog, panel);
    }

    private static void AddDialogButtons(Window dialog, Panel panel, string action, Func<bool> accept) => AddDialogButtons(dialog, panel, action, () => Task.FromResult(accept()));

    private static void AddDialogButtons(Window dialog, Panel panel, string action, Func<Task<bool>> accept)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 0, 8, 0) });
        var ok = new Button { Content = action, IsDefault = true, Padding = new Thickness(18, 8, 18, 8), Background = Brush("#3F74CB"), Foreground = Brushes.White };
        ok.Click += async (_, _) =>
        {
            ok.IsEnabled = false;
            bool done = await accept();
            ok.IsEnabled = true;
            if (done && dialog.IsVisible) dialog.DialogResult = true;
        };
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
    }

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("#6F7888"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("#596579"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };
    private static TextBox Box(string text) => new() { Text = text, FontSize = 13, Padding = new Thickness(7, 6, 7, 6), Margin = new Thickness(0, 0, 0, 14) };
}
