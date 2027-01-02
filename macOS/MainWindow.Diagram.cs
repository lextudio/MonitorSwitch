using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

// One picture of everything: the computers in the middle, the screens above and below them, and a wire for each connection in the color of its screen.
public partial class MainWindow
{
    private const double CardWidth = 150, CardSpace = 168, CardHeight = 136, ScreenSpace = 230, TitleHeight = 40, TagHeight = 24, LaneHeight = 15;
    // By eye after the first iMac, Bondi Blue, and the last iPhones, pink, ultramarine, sage and lavender; dark enough for white letters.
    private static readonly string[] ScreenColors = ["#0088AA", "#DB5A92", "#5468D4", "#64904A", "#9A6BC4"];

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

        // By name, so that nothing moves when a screen is switched.
        foreach (var display in displays.OrderBy(display => display.Name, StringComparer.CurrentCulture).ThenBy(KeyOf, StringComparer.Ordinal))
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
        foreach (var tablet in AllTablets().OrderBy(tablet => tablet.Name, StringComparer.CurrentCulture).ThenBy(tablet => tablet.Id, StringComparer.Ordinal))
        {
            var screen = new ScreenNode { Name = tablet.Name, Color = NextColor(), Tablet = tablet };
            screens.Add(screen);
            var session = SessionOf(tablet);
            // To find a tablet is not enough: a computer that lacks the driver or the permission for it has to be set up first.
            if (tablets.Contains(tablet))
            {
                bool shows = session?.State == TabletState.Showing, ready = shows || MissingForScreen() == null;
                Connect(screen, Own(), Texts.Get("Screen.Extended"), shows, ready ? () => SwitchTabletAsync(tablet, null) : null, setUp: ready ? null : () => ShowGuide(settings.PeerId, MachineName));
            }
            foreach (var peer in online)
                if (peer.Tablets.FirstOrDefault(other => other.Id == tablet.Id) is { } place)
                {
                    bool ready = place.Shows || !IsPaired(peer) || !peer.Missing.Any(Permission.IsForScreen);
                    Connect(screen, Other(peer), Texts.Get("Screen.Extended"), place.Shows && session?.State != TabletState.Showing, IsPaired(peer) && ready ? () => SwitchTabletAsync(tablet, peer) : null, setUp: ready ? null : () => ShowGuide(peer.Id, peer.Name));
                }
            // A computer with another program for the tablet.
            if (session is { HolderName.Length: > 0, HolderId: { } holder } && online.All(peer => peer.Id != holder))
                Connect(screen, Computer(holder, new Device(session.HolderName, "macOS", DeviceArt.FormOf(session.HolderName), false, false)), Texts.Get("Screen.Extended"), true, null);
        }
        // This computer and the paired ones are in the picture also without a screen, as one with its own panel only.
        Own();
        foreach (var peer in online.Where(IsPaired)) Other(peer);
        // This one first, then those with a name. A switch does not change the order.
        var ordered = computers.Values.OrderBy(computer => computer.Device.Mine ? 0 : computer.Device.Type == DeviceType.Unknown ? 2 : 1).ThenBy(computer => computer.Device.Name, StringComparer.CurrentCulture).ThenBy(computer => computer.Key, StringComparer.Ordinal).ToList();
        return (screens, ordered);
    }

    private static string KeyOf(DisplayInfo display) => display.PeerKey.Length > 0 ? display.PeerKey + "/" + display.SerialHash : display.Selector;
    private static string KeyOf(ScreenNode screen) => screen.Tablet?.Id ?? KeyOf(screen.Display!);

    // Displays go above and tablets below, and the fuller side gives to the other. What the user has moved stays where it was put.
    private (List<ScreenNode> Above, List<ScreenNode> Below) Arrange(List<ScreenNode> screens)
    {
        int half = (screens.Count + 1) / 2;
        if (settings.Arrangement is not { } placed) return (screens.Take(half).ToList(), screens.Skip(half).ToList());
        List<ScreenNode> Of(List<string> keys) => keys.Select(key => screens.FirstOrDefault(screen => KeyOf(screen) == key)).OfType<ScreenNode>().ToList();
        var (above, below) = (Of(placed.Above), Of(placed.Below));
        foreach (var screen in screens.Except(above).Except(below).ToList())
            (above.Count < below.Count || above.Count == below.Count && screen.Display != null ? above : below).Add(screen);
        return (above, below);
    }

    private void MoveScreen(ScreenNode screen, bool toAbove, int place)
    {
        var (above, below) = Arrange(Connections().Item1);
        string key = KeyOf(screen);
        var (up, down) = (above.Select(KeyOf).ToList(), below.Select(KeyOf).ToList());
        // Those that are away now keep their side.
        var all = up.Concat(down).ToHashSet();
        var away = settings.Arrangement;
        up.Remove(key);
        down.Remove(key);
        var side = toAbove ? up : down;
        side.Insert(Math.Clamp(place, 0, side.Count), key);
        up.AddRange(away?.Above.Where(other => !all.Contains(other)) ?? []);
        down.AddRange(away?.Below.Where(other => !all.Contains(other)) ?? []);
        settings.Arrangement = new ScreenArrangement { Above = up, Below = down };
        Save();
        Render();
    }

    private UIElement CreateSpace()
    {
        var (screens, computers) = Connections();
        var (above, below) = Arrange(screens);
        bool isMany = screens.Count > 2, isSingle = screens.Count == 1;
        double size = isSingle ? 1 : 0.72, screenHeight = TitleHeight + Math.Round(150 * size);
        double width = Math.Max(690, Math.Max(Math.Max(above.Count, below.Count) * ScreenSpace, computers.Count * CardSpace));
        double Zone(int count) => 22 + (count - 1) * LaneHeight + 34;
        double cardTop = screens.Count == 0 ? 212 : above.Count > 0 ? screenHeight + Zone(above.Count) : 14, cardBottom = cardTop + CardHeight;
        double belowTop = cardBottom + Zone(below.Count), height = below.Count > 0 ? belowTop + screenHeight : cardBottom + 14;

        foreach (var side in new[] { above, below })
            for (int i = 0; i < side.Count; i++) side[i].Center = Math.Round(width * (i + 0.5) / side.Count);
        // The tags of the screens above are at the upper edge of a card, the others at the lower one.
        List<Connection> TagsOf(ComputerNode computer, List<ScreenNode> side) => computer.Connections.Where(connection => side.Contains(connection.Screen)).OrderBy(connection => side.IndexOf(connection.Screen)).ToList();
        for (int i = 0; i < computers.Count; i++)
        {
            computers[i].Center = Math.Round(width * (i + 0.5) / computers.Count);
            foreach (var side in new[] { above, below })
            {
                var tags = TagsOf(computers[i], side);
                double step = Math.Min(74, (CardWidth - 4) / Math.Max(1, tags.Count));
                for (int n = 0; n < tags.Count; n++) tags[n].X = computers[i].Center + (n - (tags.Count - 1) / 2.0) * step;
            }
        }

        var canvas = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center };
        void Place(FrameworkElement element, double center, double top, double elementWidth)
        {
            element.Width = elementWidth;
            Canvas.SetLeft(element, center - elementWidth / 2); Canvas.SetTop(element, top);
            canvas.Children.Add(element);
        }
        WireDiagram.Group Wires(ScreenNode screen, double from, double lane, double to) => new(screen.Color, screen.Center, from, lane, to, screen.Connections.Select(connection
            => new WireDiagram.Wire(screen, connection.Computer, connection.X, connection.Active, IsMoving(connection), connection.SetUp == null, isMany, Explain(connection), async () => await UseConnectionAsync(connection))).ToList());
        var wires = new WireDiagram(width, height,
        [
            .. above.Select((screen, lane) => Wires(screen, screenHeight, screenHeight + 22 + lane * LaneHeight, cardTop)),
            .. below.Select((screen, lane) => Wires(screen, belowTop, belowTop - 22 - lane * LaneHeight, cardBottom)),
        ]);
        wires.SharedClick += () => Tell(Texts.Say("Map.SharedWire"));
        canvas.Children.Add(wires);
        // With many screens only the wires in use are drawn, and the pointer or the keyboard brings the others.
        void Ask(FrameworkElement element, Func<WireDiagram.Wire, bool> which)
        {
            if (!isMany) return;
            element.MouseEnter += (_, _) => wires.Show(which);
            element.MouseLeave += (_, _) => wires.Show(null);
            element.GotKeyboardFocus += (_, _) => wires.Show(which);
            element.LostKeyboardFocus += (_, _) => wires.Show(null);
        }
        if (screens.Count == 0) Place(DrawNoScreen(), width / 2, 0, 420);
        foreach (var screen in screens)
        {
            bool isAbove = above.Contains(screen);
            var drawn = DrawScreen(screen, size, isAbove);
            Ask(drawn, wire => wire.Screen == screen);
            Place(drawn, screen.Center, isAbove ? 0 : belowTop, ScreenSpace - 2);
            if (screens.Count > 1) LetDrag(drawn, canvas, point =>
            {
                bool toAbove = point.Y < (cardTop + cardBottom) / 2;
                MoveScreen(screen, toAbove, (toAbove ? above : below).Count(other => other != screen && other.Center < point.X));
            });
        }
        foreach (var computer in computers)
        {
            var card = DrawComputer(computer);
            Ask(card, wire => wire.Computer == computer);
            Place(card, computer.Center, cardTop, CardWidth);
        }
        foreach (var (side, edge) in new[] { (above, cardTop), (below, cardBottom) })
            foreach (var computer in computers)
            {
                var tags = TagsOf(computer, side);
                foreach (var connection in tags)
                {
                    var tag = DrawTag(connection);
                    Ask(tag, wire => wire.Screen == connection.Screen && wire.Computer == computer);
                    Place(tag, connection.X, edge - TagHeight / 2, tags.Count > 1 ? Math.Min(72, CardWidth / tags.Count - 2) : 84);
                }
            }

        var panel = new DockPanel();
        string text = screens.Count == 0 ? Texts.Get("Map.HintEmpty")
            : Texts.Get("Map.Hint") + (isMany ? Texts.Get("Map.HintMany") : Texts.Get("Map.HintFew")) + (isSingle ? Texts.Get("Map.HintSingle") : Texts.Get("Map.HintDrag"));
        var hint = new TextBlock { Text = text, Foreground = Brush("#6E6E73"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 12) };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);
        // In a small window the picture gets smaller. Only with very many screens it would be too small to read.
        const int most = 6;
        panel.Children.Add(new Border
        {
            Background = Brush(WireDiagram.Ground), CornerRadius = new CornerRadius(18), Padding = new Thickness(6, 14, 6, 14), VerticalAlignment = VerticalAlignment.Top,
            Child = screens.Count <= most ? new Viewbox { Child = canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }
                : new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        return panel;
    }

    // The picture is not made anew while the user drags a part of it.
    private bool dragging;

    private void LetDrag(FrameworkElement element, Canvas canvas, Action<Point> dropped)
    {
        Point? start = null;
        element.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(canvas); element.CaptureMouse(); };
        element.MouseMove += (_, e) =>
        {
            if (start is not { } from) return;
            var shift = e.GetPosition(canvas) - from;
            if (!dragging && shift.Length < 8) return;
            dragging = true;
            Panel.SetZIndex(element, 1);
            element.Opacity = 0.75;
            element.RenderTransform = new TranslateTransform(shift.X, shift.Y);
        };
        element.MouseLeftButtonUp += (_, e) =>
        {
            bool wasDragged = dragging;
            var point = e.GetPosition(canvas);
            (start, dragging) = (null, false);
            element.ReleaseMouseCapture();
            if (wasDragged) dropped(point);
        };
        // Something else took the mouse, as a message of the system.
        element.LostMouseCapture += (_, _) =>
        {
            if (start == null) return;
            bool wasDragged = dragging;
            (start, dragging) = (null, false);
            if (wasDragged) Render();
        };
    }

    // The screen a computer has built in is used by that computer alone, so it is none of these.
    private FrameworkElement DrawNoScreen()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 22, 0) };
        text.Children.Add(Centered(Texts.Get("Map.NoScreens"), 16, FontWeights.SemiBold, "#424245", new Thickness(0, 0, 0, 10)));
        foreach (string way in new[] { Texts.Get("Map.WayDisplay"), Texts.Get("Map.WayTablet") })
        {
            var line = Centered(way, 12, FontWeights.Normal, "#6E6E73", new Thickness(0, 0, 0, 5));
            line.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(line);
        }
        var connect = new Button { Content = Texts.Get("Map.ConnectTablet"), HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 10, 0, 0), Background = Brush("#0071E3"), Foreground = Brushes.White };
        connect.Click += (_, _) => ShowGuide(settings.PeerId, MachineName);
        text.Children.Add(connect);
        var box = new Grid { Height = 180 };
        box.Children.Add(new System.Windows.Shapes.Rectangle { RadiusX = 12, RadiusY = 12, Stroke = Brush("#AEAEB2"), StrokeThickness = 1.5, StrokeDashArray = [5, 4], Fill = Brush("#FAFAFC") });
        box.Children.Add(text);
        return box;
    }

    /// <param name="scale">1 is as large as it gets.</param>
    /// <param name="isAbove">Its name is above it, and its lower edge is where the wires begin; otherwise the other way round.</param>
    private FrameworkElement DrawScreen(ScreenNode node, double scale, bool isAbove)
    {
        var active = node.Connections.FirstOrDefault(connection => connection.Active);
        string detail = node.Display is { } display
            ? Maker(display.Manufacturer) + (display.IsReleased ? Texts.Get("Map.Released") : ControllersOf(display).FirstOrDefault() is { } controller ? Texts.Get("Map.SwitchedBy", controller.Name) : Texts.Get("Map.SwitchedByNone"))
            : Texts.Get("Map.Tablet") + (PanelOf(node.Tablet!) is { } size ? $" · {size.Width} × {size.Height}" : "");
        double whole = Math.Round(150 * scale);
        var panel = new StackPanel { Background = Brushes.Transparent, Height = TitleHeight + whole };
        var title = new StackPanel { Height = TitleHeight };
        title.Children.Add(Centered(node.Name, 15, FontWeights.SemiBold, "#1D1D1F", new Thickness(0, isAbove ? 0 : 5, 0, 0)));
        title.Children.Add(Centered(detail, 11, FontWeights.Normal, "#6E6E73", new Thickness(0, 1, 0, 0)));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        if (active != null)
        {
            var sign = (DeviceArt.IconOfSystem(active.Computer.Device.Type) ?? DeviceArt.IconOf(active.Computer.Device.Form)).Draw(32 * scale, "#FFFFFF");
            sign.Margin = new Thickness(0, 0, 0, 4 * scale);
            text.Children.Add(sign);
            text.Children.Add(Centered(active.Computer.Device.Name, scale < 1 ? 12 : 14, FontWeights.SemiBold, "#FFFFFF"));
        }
        else text.Children.Add(Centered(node.Tablet != null ? Texts.Get("Map.NoPicture") : node.Display!.Current is int current ? InputName(current) : Texts.Get("Map.InputUnknown"), 13, FontWeights.SemiBold, "#FFFFFF"));
        if (node.Connections.FirstOrDefault(IsMoving) is { } next) text.Children.Add(Centered(Texts.Get("Map.Moving", next.Computer.Device.Name), 11, FontWeights.Normal, "#FFFFFF", new Thickness(0, 5 * scale, 0, 0)));
        bool tablet = node.Tablet != null;
        bool upright = tablet && PanelOf(node.Tablet!) is { } held && held.Height > held.Width;
        var face = new Border { CornerRadius = new CornerRadius(5), Background = tablet && active == null ? Brush("#8E8E93") : Brush(node.Color), Child = text };
        // All screens of a side end on one line, where their wires begin.
        var body = new StackPanel { Height = whole };
        double wide = Math.Round((tablet ? upright ? 112 : 168 : 226) * scale), high = Math.Round((tablet ? upright ? 150 : 128 : 135) * scale);
        body.Children.Add(new Border { Height = high, Width = wide, Margin = new Thickness(0, isAbove ? whole - high - (tablet ? 0 : Math.Round(15 * scale)) : 0, 0, 0), Padding = new Thickness(tablet ? 8 * scale : 5 * scale), CornerRadius = new CornerRadius((tablet ? 13 : 9) * scale), Background = Brush("#1D1D1F"), HorizontalAlignment = HorizontalAlignment.Center, Child = face });
        if (!tablet)
        {
            body.Children.Add(new Border { Width = 24 * scale, Height = Math.Round(15 * scale) - 4, Background = Brush("#D1D1D6"), HorizontalAlignment = HorizontalAlignment.Center });
            body.Children.Add(new Border { Width = 82 * scale, Height = 4, CornerRadius = new CornerRadius(2), Background = Brush("#C7C7CC"), HorizontalAlignment = HorizontalAlignment.Center });
        }
        foreach (var part in isAbove ? new[] { title, body } : [body, title]) panel.Children.Add(part);
        if (node.Display is { } shown)
        {
            var add = new MenuItem { Header = Texts.Get("Map.AddInput") };
            add.Click += (_, _) => { var entries = settings.ForDisplay(shown); var entry = new InputEntry(); if (EditEntry(entry, true, entries)) { entries.Add(entry); Save(); Render(); } };
            panel.ContextMenu = new ContextMenu { Items = { add } };
            if (CanRelease(shown))
            {
                var release = new MenuItem { Header = Texts.Get("Release.Option"), IsCheckable = true, IsChecked = settings.ReleaseWhenAway.Contains(shown.Selector), ToolTip = Texts.Get("Release.OptionTip") };
                release.Click += (_, _) => SetRelease(shown, release.IsChecked);
                panel.ContextMenu.Items.Add(release);
            }
            panel.ToolTip = Texts.Get("Map.AddInputTip");
        }
        else if (SessionOf(node.Tablet!) != null || PeerShowing(node.Tablet!.Id) != null)
        {
            var end = new MenuItem { Header = Texts.Get("Map.Disconnect", node.Name) };
            end.Click += async (_, _) => await LeaveTabletAsync(node.Tablet!);
            panel.ContextMenu = new ContextMenu { Items = { end } };
            panel.ToolTip = Texts.Get("Map.DisconnectTip");
        }
        // The same as dragging it there.
        var move = new MenuItem { Header = isAbove ? Texts.Get("Map.MoveDown") : Texts.Get("Map.MoveUp") };
        move.Click += (_, _) => MoveScreen(node, !isAbove, int.MaxValue);
        (panel.ContextMenu ??= new ContextMenu()).Items.Add(move);
        return panel;
    }

    private Button DrawComputer(ComputerNode computer)
    {
        var device = computer.Device;
        bool shown = computer.Connections.Any(connection => connection.Active);
        // Silver, and in use the color of the screen it has: the display before the tablet.
        string body = computer.Connections.Where(connection => connection.Active).OrderBy(connection => connection.Screen.Tablet != null).FirstOrDefault()?.Screen.Color is { } color ? DeviceArt.Mix(color, "#FFFFFF") : "#E3E4E6";
        var content = new StackPanel();
        content.Children.Add((device.Type == DeviceType.Unknown ? Pictogram.Unknown : DeviceArt.IconOf(device.Form)).Draw(66, shown ? "#1D1D1F" : "#86868B", body));
        var name = Centered(device.Name, 13, FontWeights.SemiBold, "#1D1D1F");
        var line = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 1) };
        if (DeviceArt.IconOfSystem(device.Type) is { } system)
        {
            var sign = system.Draw(16, shown ? "#1D1D1F" : "#86868B");
            sign.Margin = new Thickness(0, 0, 4, 0);
            line.Children.Add(sign);
        }
        line.Children.Add(name);
        content.Children.Add(line);
        content.Children.Add(Centered(device.Mine ? computer.Connections.Count > 0 ? Texts.Get("Map.ThisComputer") : Texts.Get("Map.ThisComputerConnect") : device.Online ? Texts.Get("Map.Online") : " ", 11, FontWeights.Normal, device.Online ? "#3E8F60" : "#6E6E73"));
        var others = computer.Connections.Where(connection => !connection.Active && connection.Switch != null).DistinctBy(connection => connection.Screen).ToList();
        // The guide is for this computer and the paired ones, which have their id as the key.
        bool canGuide = device.Mine || PairedOnline().Any(peer => peer.Id == computer.Key);
        bool hasTablet = computer.Connections.Any(connection => connection.Screen.Tablet != null);
        bool needsGuide = canGuide && others.Count == 0 && (computer.Connections.Count == 0 || computer.Connections.Any(connection => connection.SetUp != null));
        var card = new Button
        {
            Content = content, Height = CardHeight, Padding = new Thickness(7, 14, 7, 14), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brush(shown ? "#FFFFFF" : "#FAFAFC"), BorderBrush = Brush(shown ? "#86868B" : "#D2D2D7"), BorderThickness = new Thickness(shown ? 2 : 1),
            ToolTip = needsGuide ? Texts.Get("Map.TipGuide", device.Name) : others.Count > 0 ? Texts.Get("Map.TipSwitch", Texts.List(others.Select(connection => connection.Screen.Name)), device.Name) : computer.Connections.Count > 0 ? Texts.Get("Map.TipNothing", device.Name) : Texts.Get("Map.TipUnconnected", device.Name),
        };
        System.Windows.Automation.AutomationProperties.SetName(card, device.Name);
        card.Click += async (_, _) => { if (needsGuide) ShowGuide(computer.Key, device.Name); else await SwitchAsync(others); };
        if (canGuide && !hasTablet)
        {
            var connect = new MenuItem { Header = Texts.Get("Map.ConnectTablet") };
            connect.Click += (_, _) => ShowGuide(computer.Key, device.Name);
            card.ContextMenu = new ContextMenu { Items = { connect } };
        }
        if (canGuide)
        {
            var report = new MenuItem { Header = Texts.Get("Map.Report") };
            report.Click += (_, _) => ShowReport(device.Mine ? null : PairedOnline().FirstOrDefault(peer => peer.Id == computer.Key), device.Name);
            (card.ContextMenu ??= new ContextMenu()).Items.Add(report);
        }
        return card;
    }

    private static string Explain(Connection connection)
    {
        string name = connection.Computer.Device.Name;
        return connection.Active ? Texts.Get("Wire.Shows", connection.Screen.Name, name) : connection.SetUp != null ? Texts.Get("Wire.SetUp", name, connection.Screen.Name) : connection.Switch != null ? Texts.Get("Wire.Switch", connection.Screen.Name, name, connection.Label) : Texts.Get("Wire.PairFirst", name, connection.Screen.Name);
    }

    private async Task UseConnectionAsync(Connection connection)
    {
        if (connection.SetUp != null) connection.SetUp();
        else if (!connection.Active && connection.Switch != null) await SwitchAsync([connection]);
        else Tell(Explain(connection) + "。");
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
        if (connection.SetUp != null)
        {
            // The same dashes as its wire has.
            var frame = new Grid { Height = TagHeight };
            frame.Children.Add(new System.Windows.Shapes.Rectangle { RadiusX = 10, RadiusY = 10, Stroke = Brush(muted), StrokeThickness = 1.2, StrokeDashArray = [3.5, 3] });
            var label = (TextBlock)tag.Content;
            tag.Content = null;
            (label.HorizontalAlignment, label.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            frame.Children.Add(label);
            (tag.Content, tag.Padding, tag.BorderThickness, tag.HorizontalContentAlignment) = (frame, default, default, HorizontalAlignment.Stretch);
        }
        System.Windows.Automation.AutomationProperties.SetName(tag, $"{connection.Screen.Name}，{name}，{connection.Label}");
        tag.Click += async (_, _) => await UseConnectionAsync(connection);
        if (connection is { Entry: { } entry, Screen.Display: { } display })
        {
            var entries = settings.ForDisplay(display);
            var edit = new MenuItem { Header = Texts.Get("Map.EditDevice") };
            edit.Click += (_, _) => { if (EditEntry(entry, false, entries)) { Save(); Render(); } };
            var remove = new MenuItem { Header = Texts.Get("Map.RemoveInput") };
            remove.Click += (_, _) => { entries.Remove(entry); Save(); Render(); };
            tag.ContextMenu = new ContextMenu { Items = { edit, remove } };
        }
        return tag;
    }
}
