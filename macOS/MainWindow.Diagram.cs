using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

// One picture of everything: the screens above, the computers below, and a wire for each connection in the color of its screen.
public partial class MainWindow
{
    private const double CardWidth = 150, CardSpace = 168, ScreenSpace = 230, TagHeight = 24, WireTop = 201, LaneHeight = 17;
    private static readonly string[] ScreenColors = ["#3F74CB", "#D9772B", "#2F9468", "#8A5FC4", "#C04A6B"];

    /// <summary>A screen of the picture. <see cref="Display"/> or <see cref="Tablet"/> is what it stands for.</summary>
    private sealed class ScreenNode
    {
        public required string Name { get; init; }
        public required string Color { get; init; }
        public DisplayInfo? Display { get; init; }
        public Tablet? Tablet { get; init; }
        public List<Connection> Connections { get; } = [];
        public double Center;
    }

    private sealed class ComputerNode
    {
        public required string Key { get; init; }
        public required Device Device { get; init; }
        public List<Connection> Connections { get; } = [];
        public double Center;
    }

    /// <summary>A screen can show a computer. <see cref="Switch"/> is null when this computer cannot bring that about.</summary>
    private sealed record Connection(ScreenNode Screen, ComputerNode Computer, string Label, bool Active, Func<Task>? Switch, InputEntry? Entry)
    {
        /// <summary>Opens the guide, for a computer that has to be set up first. <see cref="Switch"/> is null then.</summary>
        public Action? SetUp { get; init; }
        public double X;
    }

    // The connections that are being made now. The picture is often drawn anew meanwhile, so they are known by what they connect.
    private readonly HashSet<string> moving = [];
    private static string KeyOf(Connection connection) => $"{connection.Screen.Tablet?.Id ?? connection.Screen.Display!.Selector}|{connection.Computer.Key}|{connection.Label}";
    private bool IsMoving(Connection connection) => !connection.Active && moving.Contains(KeyOf(connection));

    /// <summary>Switches the screens of these connections and shows that meanwhile. A display and a tablet do not wait for each other.</summary>
    private async Task SwitchAsync(IEnumerable<Connection> connections)
    {
        var all = connections.Where(connection => moving.Add(KeyOf(connection))).ToList();
        if (all.Count == 0) return;
        Render();
        async Task OneByOne(IEnumerable<Connection> some)
        {
            foreach (var connection in some)
                try { await connection.Switch!(); }
                finally { moving.Remove(KeyOf(connection)); Render(); }
        }
        try { await Task.WhenAll(all.GroupBy(connection => connection.Screen.Tablet != null).Select(OneByOne).ToList()); }
        finally { foreach (var connection in all) moving.Remove(KeyOf(connection)); }
    }

    private (List<ScreenNode>, List<ComputerNode>) Connections()
    {
        var screens = new List<ScreenNode>();
        var computers = new Dictionary<string, ComputerNode>();
        ComputerNode Computer(string key, Device device) => computers.TryGetValue(key, out var known) ? known : computers[key] = new ComputerNode { Key = key, Device = device };
        ComputerNode Own() => Computer(settings.PeerId, new Device(MachineName, DisplayService.ThisSystem, DisplayService.ThisForm is { Length: > 0 } form ? form : DeviceArt.FormOf(MachineName), true, false));
        ComputerNode Other(Peer peer) => Computer(peer.Id, new Device(peer.Name, peer.System, peer.Form.Length > 0 ? peer.Form : DeviceArt.FormOf(peer.Name), false, true));
        void Connect(ScreenNode screen, ComputerNode computer, string label, bool active, Func<Task>? change, InputEntry? entry = null, Action? setUp = null)
        {
            if (computer.Connections.Any(other => other.Screen == screen && other.Label == label)) return;
            var connection = new Connection(screen, computer, label, active, change, entry) { SetUp = setUp };
            screen.Connections.Add(connection);
            computer.Connections.Add(connection);
        }
        string NextColor() => ScreenColors[screens.Count % ScreenColors.Length];
        var online = peers?.Peers.Where(peer => peer.Online).ToList() ?? [];

        foreach (var display in displays)
        {
            var screen = new ScreenNode { Name = display.Name, Color = NextColor(), Display = display };
            screens.Add(screen);
            foreach (var entry in settings.ForDisplay(display))
            {
                var device = DeviceAt(display, entry);
                // What the user has typed names a computer that is known already, or one of its own.
                var typed = string.IsNullOrWhiteSpace(entry.Name) ? null : online.FirstOrDefault(peer => string.Equals(peer.Name, entry.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                var computer = device.Mine ? Own() : typed != null ? Other(typed)
                    : !string.IsNullOrWhiteSpace(entry.Name) ? Computer("name:" + entry.Name.Trim().ToLowerInvariant(), device)
                    : online.FirstOrDefault(peer => peer.Id == entry.PeerId) is { } peer ? Other(peer)
                    : entry.PeerId != null ? Computer(entry.PeerId, device) : Computer($"{display.Selector}:{entry.Code}", device);
                Connect(screen, computer, InputName(entry.Code), entry.Code == display.Current, () => SwitchDeviceAsync(display, entry), entry);
            }
            // Two computers can name the same input, as when one cable is moved between them. Both are in the picture then.
            foreach (var peer in online)
                if (peer.Displays.FirstOrDefault(place => IsSame(display, place.Key, place.Serial)) is { } at
                    && settings.ForDisplay(display).FirstOrDefault(entry => entry.Code == at.Input) is { } shared && !screen.Connections.Any(connection => connection.Entry == shared && connection.Computer.Key == peer.Id))
                    Connect(screen, Other(peer), InputName(shared.Code), false, () => SwitchDeviceAsync(display, shared), shared);
        }
        foreach (var tablet in AllTablets())
        {
            var screen = new ScreenNode { Name = tablet.Name, Color = NextColor(), Tablet = tablet };
            screens.Add(screen);
            var session = SessionOf(tablet);
            // To find a tablet is not enough: a computer that lacks the driver or the permission for it has to be set up first.
            if (tablets.Contains(tablet))
            {
                bool shows = session?.State == TabletState.Showing, ready = shows || ScreenAllowed();
                Connect(screen, Own(), "扩展屏幕", shows, ready ? () => SwitchTabletAsync(tablet, null) : null, setUp: ready ? null : () => ShowGuide(settings.PeerId, MachineName));
            }
            foreach (var peer in online)
                if (peer.Tablets.FirstOrDefault(other => other.Id == tablet.Id) is { } place)
                {
                    bool ready = place.Shows || !IsPaired(peer) || !peer.Missing.Any(Permission.IsForScreen);
                    Connect(screen, Other(peer), "扩展屏幕", place.Shows && session?.State != TabletState.Showing, IsPaired(peer) && ready ? () => SwitchTabletAsync(tablet, peer) : null, setUp: ready ? null : () => ShowGuide(peer.Id, peer.Name));
                }
            // A computer with another program for the tablet.
            if (session is { HolderName.Length: > 0, HolderId: { } holder } && online.All(peer => peer.Id != holder))
                Connect(screen, Computer(holder, new Device(session.HolderName, "macOS", DeviceArt.FormOf(session.HolderName), false, false)), "扩展屏幕", true, null);
        }
        // This computer and the paired ones are in the picture also without a screen, as one with its own panel only.
        Own();
        foreach (var peer in online.Where(IsPaired)) Other(peer);
        // The computers stand near their screens, so fewer wires cross. Those without one stand at the end.
        var ordered = computers.Values.Select((computer, place) => (computer, place)).OrderBy(item => item.computer.Connections.Select(connection => (double)screens.IndexOf(connection.Screen)).DefaultIfEmpty(screens.Count).Average()).ThenBy(item => item.place).Select(item => item.computer).ToList();
        return (screens, ordered);
    }

    private UIElement CreateSpace()
    {
        var (screens, computers) = Connections();
        double width = Math.Max(640, Math.Max(screens.Count * ScreenSpace, computers.Count * CardSpace)), cardTop = WireTop + 26 + screens.Count * LaneHeight + 20;
        for (int i = 0; i < screens.Count; i++) screens[i].Center = Math.Round(width * (i + 0.5) / screens.Count);
        for (int i = 0; i < computers.Count; i++)
        {
            var computer = computers[i];
            computer.Center = Math.Round(width * (i + 0.5) / computers.Count);
            computer.Connections.Sort((a, b) => screens.IndexOf(a.Screen).CompareTo(screens.IndexOf(b.Screen)));
            double step = Math.Min(74, (CardWidth - 4) / Math.Max(1, computer.Connections.Count));
            for (int n = 0; n < computer.Connections.Count; n++) computer.Connections[n].X = computer.Center + (n - (computer.Connections.Count - 1) / 2.0) * step;
        }

        var canvas = new Canvas { Width = width, HorizontalAlignment = HorizontalAlignment.Center };
        void Place(FrameworkElement element, double center, double top, double elementWidth)
        {
            element.Width = elementWidth;
            Canvas.SetLeft(element, center - elementWidth / 2); Canvas.SetTop(element, top);
            canvas.Children.Add(element);
        }
        var wires = new WireDiagram(width, cardTop - TagHeight / 2, screens.Select((screen, lane) => new WireDiagram.Group(screen.Color, screen.Center, WireTop + 24 + lane * LaneHeight, screen.Connections.Select(connection => new WireDiagram.Wire(connection.X, connection.Active, IsMoving(connection), connection.SetUp == null, Explain(connection), async () => await UseConnectionAsync(connection))).ToList())).ToList(), WireTop);
        wires.SharedClick += () => Status.Text = "这一段是几台电脑共用的。请点靠近电脑的那一段，或者电脑上面的接口。";
        canvas.Children.Add(wires);
        foreach (var screen in screens) Place(DrawScreen(screen), screen.Center, 0, ScreenSpace - 2);
        if (screens.Count == 0) Place(DrawNoScreen(), width / 2, 0, 420);
        foreach (var computer in computers) Place(DrawComputer(computer), computer.Center, cardTop, CardWidth);
        foreach (var connection in computers.SelectMany(computer => computer.Connections))
            Place(DrawTag(connection), connection.X, cardTop - TagHeight / 2, connection.Computer.Connections.Count > 1 ? Math.Min(72, CardWidth / connection.Computer.Connections.Count - 2) : 84);
        canvas.Height = cardTop + 138;

        var panel = new DockPanel();
        var hint = new TextBlock { Text = screens.Count == 0 ? "这里显示几台电脑共用的屏幕，点一下就能切换。" : "点电脑，把它连着的屏幕都切给它；点连线或接口，只切那一块。右键可以编辑。", Foreground = Brush("#6F7888"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 12) };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);
        panel.Children.Add(new Border
        {
            Background = Brush(WireDiagram.Ground), CornerRadius = new CornerRadius(18), Padding = new Thickness(6, 20, 6, 20), VerticalAlignment = VerticalAlignment.Top,
            Child = new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        return panel;
    }

    // The screen a computer has built in is used by that computer alone, so it is none of these.
    private FrameworkElement DrawNoScreen()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 22, 0) };
        text.Children.Add(Centered("还没有共用的屏幕", 16, FontWeights.SemiBold, "#4A5568", new Thickness(0, 0, 0, 10)));
        foreach (string way in new[] { "把一台外接显示器同时接到两台电脑（要支持 DDC/CI）", "或者在 iPad 上打开 OpenDisplay，当作扩展屏幕" })
        {
            var line = Centered(way, 12, FontWeights.Normal, "#6F7888", new Thickness(0, 0, 0, 5));
            line.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(line);
        }
        var connect = new Button { Content = "连接 iPad…", HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 10, 0, 0), Background = Brush("#3F74CB"), Foreground = Brushes.White };
        connect.Click += (_, _) => ShowGuide(settings.PeerId, MachineName);
        text.Children.Add(connect);
        var box = new Grid { Height = WireTop };
        box.Children.Add(new System.Windows.Shapes.Rectangle { RadiusX = 12, RadiusY = 12, Stroke = Brush("#A9B5C9"), StrokeThickness = 1.5, StrokeDashArray = [5, 4], Fill = Brush("#F3F6FB") });
        box.Children.Add(text);
        return box;
    }

    private FrameworkElement DrawScreen(ScreenNode node)
    {
        var active = node.Connections.FirstOrDefault(connection => connection.Active);
        string detail = node.Display is { } display
            ? Maker(display.Manufacturer) + (ControllersOf(display).FirstOrDefault() is { } controller ? $" · 由 {controller.Name} 切换" : " · 没有能切换它的电脑")
            : "平板" + (PanelOf(node.Tablet!) is { } size ? $" · {size.Width} × {size.Height}" : "");
        var panel = new StackPanel { Background = Brushes.Transparent, Height = WireTop };
        panel.Children.Add(Centered(node.Name, 16, FontWeights.SemiBold, "#242938"));
        panel.Children.Add(Centered(detail, 11, FontWeights.Normal, "#6F7888", new Thickness(0, 2, 0, 8)));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        if (active != null)
        {
            text.Children.Add(new Viewbox { Width = 28, Height = 28, Child = DeviceIcon(active.Computer.Device.Type, true, "#FFFFFF"), Margin = new Thickness(0, 0, 0, 6) });
            text.Children.Add(Centered(active.Computer.Device.Name, 14, FontWeights.SemiBold, "#FFFFFF"));
        }
        else text.Children.Add(Centered(node.Tablet != null ? "没有画面" : node.Display!.Current is int current ? InputName(current) : "当前接口未知", 13, FontWeights.SemiBold, "#FFFFFF"));
        if (node.Connections.FirstOrDefault(IsMoving) is { } next) text.Children.Add(Centered($"正在切到 {next.Computer.Device.Name}…", 11, FontWeights.Normal, "#FFFFFF", new Thickness(0, 5, 0, 0)));
        bool tablet = node.Tablet != null;
        bool upright = tablet && PanelOf(node.Tablet!) is { } held && held.Height > held.Width;
        var face = new Border { CornerRadius = new CornerRadius(5), Background = tablet && active == null ? Brush("#8A94A6") : Brush(node.Color), Child = text };
        // All screens end on one line, where their wires begin.
        var body = new StackPanel { Height = 158 };
        double height = tablet ? upright ? 158 : 128 : 135;
        body.Children.Add(new Border { Height = height, Width = tablet ? upright ? 120 : 168 : 226, Margin = new Thickness(0, 158 - height - (tablet ? 0 : 15), 0, 0), Padding = new Thickness(tablet ? 8 : 5), CornerRadius = new CornerRadius(tablet ? 13 : 9), Background = Brush("#3F4A5E"), HorizontalAlignment = HorizontalAlignment.Center, Child = face });
        if (!tablet)
        {
            body.Children.Add(new Border { Width = 24, Height = 10, Background = Brush("#AEB9CC"), HorizontalAlignment = HorizontalAlignment.Center });
            body.Children.Add(new Border { Width = 82, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Brush("#9EABC1"), HorizontalAlignment = HorizontalAlignment.Center });
        }
        panel.Children.Add(body);
        if (node.Display is { } shown)
        {
            var add = new MenuItem { Header = "添加接口…" };
            add.Click += (_, _) => { var entries = settings.ForDisplay(shown); var entry = new InputEntry(); if (EditEntry(entry, true, entries)) { entries.Add(entry); Save(); Render(); } };
            panel.ContextMenu = new ContextMenu { Items = { add } };
            panel.ToolTip = "右键添加接口";
        }
        else if (SessionOf(node.Tablet!) != null || PeerShowing(node.Tablet!.Id) != null)
        {
            var end = new MenuItem { Header = $"断开 {node.Name}" };
            end.Click += async (_, _) => await LeaveTabletAsync(node.Tablet!);
            panel.ContextMenu = new ContextMenu { Items = { end } };
            panel.ToolTip = "右键断开";
        }
        return panel;
    }

    private Button DrawComputer(ComputerNode computer)
    {
        var device = computer.Device;
        bool shown = computer.Connections.Any(connection => connection.Active);
        var content = new StackPanel();
        content.Children.Add(DeviceArt.Draw(device.Form, DeviceIcon(device.Type, shown), device.Type != "未知"));
        content.Children.Add(Centered(device.Name, 13, FontWeights.SemiBold, "#3F4C63", new Thickness(0, 7, 0, 1)));
        content.Children.Add(Centered(device.Mine ? computer.Connections.Count > 0 ? "这台电脑" : "这台电脑 · 连接 iPad…" : device.Online ? "● 在线" : " ", 11, FontWeights.Normal, device.Online ? "#3E8F60" : "#6F7F98"));
        var others = computer.Connections.Where(connection => !connection.Active && connection.Switch != null).DistinctBy(connection => connection.Screen).ToList();
        // The guide is for this computer and the paired ones, which have their id as the key.
        bool canGuide = device.Mine || PairedOnline().Any(peer => peer.Id == computer.Key);
        bool hasTablet = computer.Connections.Any(connection => connection.Screen.Tablet != null);
        bool needsGuide = canGuide && others.Count == 0 && (computer.Connections.Count == 0 || computer.Connections.Any(connection => connection.SetUp != null));
        var card = new Button
        {
            Content = content, Padding = new Thickness(7, 20, 7, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brush(shown ? "#FFFFFF" : "#F3F6FB"), BorderBrush = Brush(shown ? "#8795AE" : "#D5DDEA"), BorderThickness = new Thickness(shown ? 2 : 1),
            ToolTip = needsGuide ? $"把 iPad 接到 {device.Name}" : others.Count > 0 ? $"把 {string.Join("、", others.Select(connection => connection.Screen.Name))} 切给 {device.Name}" : computer.Connections.Count > 0 ? $"{device.Name} 没有可以切换的屏幕" : $"{device.Name} 没有接共用的屏幕",
        };
        System.Windows.Automation.AutomationProperties.SetName(card, device.Name);
        card.Click += async (_, _) => { if (needsGuide) ShowGuide(computer.Key, device.Name); else await SwitchAsync(others); };
        if (canGuide && !hasTablet)
        {
            var connect = new MenuItem { Header = "连接 iPad…" };
            connect.Click += (_, _) => ShowGuide(computer.Key, device.Name);
            card.ContextMenu = new ContextMenu { Items = { connect } };
        }
        return card;
    }

    private static string Explain(Connection connection)
    {
        string name = connection.Computer.Device.Name;
        return connection.Active ? $"{connection.Screen.Name} 正在显示 {name}" : connection.SetUp != null ? $"{name} 还没设置好，点这里开始设置，就能用 {connection.Screen.Name} 当屏幕" : connection.Switch != null ? $"{connection.Screen.Name} 切到 {name}（{connection.Label}）" : $"先和 {name} 配对，才能把 {connection.Screen.Name} 切给它";
    }

    private async Task UseConnectionAsync(Connection connection)
    {
        if (connection.SetUp != null) connection.SetUp();
        else if (!connection.Active && connection.Switch != null) await SwitchAsync([connection]);
        else Status.Text = Explain(connection) + "。";
    }

    private Button DrawTag(Connection connection)
    {
        string name = connection.Computer.Device.Name, muted = connection.SetUp != null ? DeviceArt.Mix(connection.Screen.Color, WireDiagram.Ground) : connection.Screen.Color;
        var tag = new Button
        {
            Content = new TextBlock { Text = connection.Label.Replace("DisplayPort", "DP"), FontSize = 10.5, FontWeight = connection.Active ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = connection.Active ? Brushes.White : Brush(muted) },
            Height = TagHeight, Padding = new Thickness(4, 0, 4, 0), Background = connection.Active ? Brush(connection.Screen.Color) : connection.SetUp != null ? Brush(WireDiagram.Ground) : Brushes.White, BorderBrush = Brush(muted), BorderThickness = new Thickness(connection.Active ? 0 : 1),
            ToolTip = Explain(connection),
        };
        System.Windows.Automation.AutomationProperties.SetName(tag, $"{connection.Screen.Name}，{name}，{connection.Label}");
        tag.Click += async (_, _) => await UseConnectionAsync(connection);
        if (connection is { Entry: { } entry, Screen.Display: { } display })
        {
            var entries = settings.ForDisplay(display);
            var edit = new MenuItem { Header = "编辑设备…" };
            edit.Click += (_, _) => { if (EditEntry(entry, false, entries)) { Save(); Render(); } };
            var remove = new MenuItem { Header = "删除接口" };
            remove.Click += (_, _) => { entries.Remove(entry); Save(); Render(); };
            tag.ContextMenu = new ContextMenu { Items = { edit, remove } };
        }
        return tag;
    }
}
