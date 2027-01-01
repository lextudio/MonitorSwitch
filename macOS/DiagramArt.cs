using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MonitorSwitch.Mac;

/// <summary>
/// The wires between the screens, above and below, and the computers in the middle. Each screen has its color and its own height
/// for the way across, so wires only cross and never run along each other. The ones in use are thick and lie on top.
/// </summary>
internal sealed class WireDiagram : FrameworkElement
{
    /// <param name="Start">Where the wires leave the screen.</param>
    /// <param name="From">The height of the edge of the screen they leave.</param>
    /// <param name="Lane">The height at which they go across.</param>
    /// <param name="To">The height of the edge of the computers.</param>
    public sealed record Group(string Color, double Start, double From, double Lane, double To, List<Wire> Wires);
    /// <param name="Computer">What it leads to, see <see cref="Show"/>; the same for the screen it comes from.</param>
    /// <param name="Moving">The screen is being switched to it, which takes some seconds: the wire flows from the computer to the screen.</param>
    /// <param name="Ready">False draws it dashed: the computer has to be set up before the screen can show it.</param>
    /// <param name="Quiet">Drawn only when it is in use or asked for, as there would be too many.</param>
    public sealed record Wire(object Screen, object Computer, double End, bool Active, bool Moving, bool Ready, bool Quiet, string Tip, Action Click);

    public const string Ground = "#E8EDF7";
    private readonly List<Group> groups;
    private Wire? under;
    private Func<Wire, bool>? asked;

    /// <summary>A click where the wires of a screen still run together, so it does not say which one is meant.</summary>
    public event Action? SharedClick;

    public WireDiagram(double width, double height, List<Group> groups)
    {
        (Width, Height, this.groups) = (width, height, groups);
        if (!groups.Any(group => group.Wires.Any(wire => wire.Moving))) return;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    /// <summary>Shows all these wires and lets the others fade; null goes back.</summary>
    public void Show(Func<Wire, bool>? which)
    {
        asked = which;
        InvalidateVisual();
    }

    private bool IsAsked(Wire wire) => asked != null && asked(wire);
    private bool IsDrawn(Wire wire) => wire.Active || wire.Moving || !wire.Quiet || IsAsked(wire);

    // A wire leaving a screen must not hide in one of another screen that ends right there.
    private double Start(Group group)
    {
        var taken = groups.Where(other => other != group && other.To == group.To).SelectMany(other => other.Wires).Where(IsDrawn).Select(wire => wire.End).ToList();
        return new double[] { 0, 12, -12, 24, -24 }.Select(shift => group.Start + shift).FirstOrDefault(x => taken.All(end => Math.Abs(end - x) > 8), group.Start);
    }

    private Wire? Find(Point point, out bool isShared)
    {
        isShared = false;
        const double reach = 7;
        var near = new List<(double Distance, Group Group, Wire Wire)>();
        foreach (var group in groups)
            foreach (var wire in group.Wires.Where(IsDrawn))
            {
                double start = Start(group);
                double To(double x1, double y1, double x2, double y2) => Math.Sqrt(Math.Pow(point.X - Math.Clamp(point.X, Math.Min(x1, x2), Math.Max(x1, x2)), 2) + Math.Pow(point.Y - Math.Clamp(point.Y, Math.Min(y1, y2), Math.Max(y1, y2)), 2));
                double distance = Math.Min(To(start, group.From, start, group.Lane), Math.Min(To(start, group.Lane, wire.End, group.Lane), To(wire.End, group.Lane, wire.End, group.To)));
                if (distance <= reach) near.Add((distance, group, wire));
            }
        if (near.Count == 0) return null;
        var best = near.MinBy(item => item.Distance);
        isShared = near.Any(item => item.Wire != best.Wire && item.Group == best.Group && item.Distance - best.Distance < 1);
        return isShared ? null : best.Wire;
    }

    private void PointAt(Wire? wire)
    {
        if (wire == under) return;
        under = wire;
        (Cursor, ToolTip) = (wire == null ? null : System.Windows.Input.Cursors.Hand, wire?.Tip);
        InvalidateVisual();
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { base.OnMouseMove(e); PointAt(Find(e.GetPosition(this), out _)); }
    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { base.OnMouseLeave(e); PointAt(null); }
    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (Find(e.GetPosition(this), out bool isShared) is { } wire) wire.Click();
        else if (isShared) SharedClick?.Invoke();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        // Without something drawn there the mouse would only be seen on the thin lines.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Width, Height));
        void Draw(Group group, Wire wire, string color, double width)
            => drawing.DrawGeometry(null, new Pen(DeviceArt.Brush(color), width) { LineJoin = PenLineJoin.Round, DashStyle = wire.Ready ? DashStyles.Solid : new DashStyle([3.5, 3], 0), DashCap = PenLineCap.Flat }, Path(group, wire));
        // Mixed with the ground and not transparent: wires of one screen share a part of the way, which must not get darker.
        void DrawThin(Group group)
        {
            string pale = DeviceArt.Mix(group.Color, Ground);
            foreach (var wire in group.Wires.Where(wire => !wire.Active && IsDrawn(wire)).OrderBy(IsAsked))
                Draw(group, wire, IsAsked(wire) ? group.Color : asked != null ? DeviceArt.Mix(pale, Ground) : pale, IsAsked(wire) ? 2.4 : 1.8);
        }
        void DrawActive(Group group, string color, double width) { foreach (var wire in group.Wires.Where(wire => wire.Active)) Draw(group, wire, color, width); }

        foreach (var group in groups) DrawThin(group);
        foreach (var group in groups.Where(group => group.Wires.Any(wire => wire.Active)))
        {
            // The gap around a wire in use tells a crossing from a joint, so the other wires of its own screen go over it.
            DrawActive(group, Ground, 10);
            DrawThin(group);
        }
        foreach (var group in groups) DrawActive(group, asked == null || group.Wires.Any(wire => wire.Active && IsAsked(wire)) ? group.Color : DeviceArt.Mix(group.Color, Ground), 5);
        foreach (var group in groups)
            foreach (var wire in group.Wires.Where(wire => wire.Moving))
            {
                // By the clock, so that it goes on evenly when the whole picture is made anew meanwhile.
                const double thick = 5, dash = 2.4;
                var flow = new DashStyle([dash, dash], Environment.TickCount64 % 600 / 600.0 * dash * 2);
                var way = Path(group, wire);
                drawing.DrawGeometry(null, new Pen(DeviceArt.Brush(DeviceArt.Mix(group.Color, Ground)), thick) { LineJoin = PenLineJoin.Round }, way);
                drawing.DrawGeometry(null, new Pen(DeviceArt.Brush(group.Color), thick) { LineJoin = PenLineJoin.Round, DashStyle = flow, DashCap = PenLineCap.Flat }, way);
            }
        if (under is { Active: false, Moving: false } && groups.First(group => group.Wires.Contains(under)) is { } pointed)
            drawing.DrawGeometry(null, new Pen(DeviceArt.Brush(pointed.Color), 3.5) { LineJoin = PenLineJoin.Round }, Path(pointed, under));
    }

    private StreamGeometry Path(Group group, Wire wire)
    {
        double start = Start(group), lane = group.Lane, end = wire.End, down = Math.Sign(group.To - group.From);
        double side = Math.Sign(end - start), radius = Math.Min(9, Math.Abs(end - start) / 2);
        var path = new StreamGeometry();
        using (var line = path.Open())
        {
            line.BeginFigure(new Point(start, group.From), false, false);
            if (radius >= 1)
            {
                line.LineTo(new Point(start, lane - down * radius), true, true);
                line.QuadraticBezierTo(new Point(start, lane), new Point(start + side * radius, lane), true, true);
                line.LineTo(new Point(end - side * radius, lane), true, true);
                line.QuadraticBezierTo(new Point(end, lane), new Point(end, lane + down * radius), true, true);
            }
            line.LineTo(new Point(end, group.To), true, true);
        }
        path.Freeze();
        return path;
    }
}

/// <summary>Draws a computer as what it is. Every picture has the same size and stands on the same line.</summary>
internal static class DeviceArt
{
    public const string Laptop = "laptop", Mini = "mini", Tower = "tower", AllInOne = "all-in-one";

    public static Brush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    public static string Mix(string one, string other)
    {
        var (a, b) = ((Color)ColorConverter.ConvertFromString(one), (Color)ColorConverter.ConvertFromString(other));
        return Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2)).ToString();
    }

    /// <summary>The form that a name tells, for devices that do not say it themselves.</summary>
    public static string FormOf(string name)
    {
        bool Has(params string[] words) => words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        return Has("macbook", "laptop", "notebook", "笔记本") ? Laptop
            : Has("mini", "studio", "nuc", "tiny", "micro") ? Mini
            : Has("imac") ? AllInOne
            : Has("desktop", "tower", "workstation", "台式") || name.EndsWith("pc", StringComparison.OrdinalIgnoreCase) ? Tower : "";
    }

    /// <param name="form">One of the forms here; anything else becomes a screen on a stand, or an empty place without a system.</param>
    public static UIElement Draw(string form, FrameworkElement icon, bool known)
    {
        var canvas = new Canvas { Width = 84, Height = 62, HorizontalAlignment = HorizontalAlignment.Center };
        void Add(string data, string fill, string? stroke = null)
            => canvas.Children.Add(new Path { Data = Geometry.Parse(data), Fill = Brush(fill), Stroke = stroke == null ? null : Brush(stroke), StrokeThickness = stroke == null ? 0 : 1 });
        void Box(double x, double y, double width, double height, double radius, string fill, string? stroke = null)
        {
            var box = new Rectangle { Width = width, Height = height, RadiusX = radius, RadiusY = radius, Fill = Brush(fill), Stroke = stroke == null ? null : Brush(stroke), StrokeThickness = stroke == null ? 0 : 1 };
            Canvas.SetLeft(box, x); Canvas.SetTop(box, y); canvas.Children.Add(box);
        }
        void Icon(double centerX, double centerY, double size)
        {
            var place = new Viewbox { Width = size, Height = size, Child = icon };
            Canvas.SetLeft(place, centerX - size / 2); Canvas.SetTop(place, centerY - size / 2); canvas.Children.Add(place);
        }

        switch (form)
        {
            case Laptop:
                Box(13, 8, 58, 42, 4, "#4F5D73");
                Box(16, 11, 52, 35, 1.5, "#F8FAFD");
                Icon(42, 28.5, 22);
                // The base from the front, with the notch for a finger.
                Add("M4,50 L80,50 L80,52 Q80,56 74,56 L10,56 Q4,56 4,52 Z", "#C3CDDC", "#A3B0C4");
                Add("M34,50 L50,50 Q50,52.5 47,52.5 L37,52.5 Q34,52.5 34,50 Z", "#A3B0C4");
                break;
            case Mini:
                // A flat case seen from slightly above.
                Add("M19,16 L65,16 Q69,16 70,19 L77,41 L7,41 L14,19 Q15,16 19,16 Z", "#EEF2F8", "#A9B5C8");
                Add("M7,41 L77,41 L77,51 Q77,55 72,55 L12,55 Q7,55 7,51 Z", "#C9D2E0", "#A9B5C8");
                Icon(42, 28.5, 19);
                Box(14, 46.5, 7, 2.6, 1.3, "#8592A8");
                Box(24, 46.5, 7, 2.6, 1.3, "#8592A8");
                Box(68, 46.5, 2.6, 2.6, 1.3, "#5FB37D");
                break;
            case Tower:
                Box(25, 3, 34, 52, 4, "#4F5D73");
                Box(28, 54, 7, 3, 1, "#39455A");
                Box(49, 54, 7, 3, 1, "#39455A");
                Box(29, 7, 26, 25, 2.5, "#F8FAFD");
                Icon(42, 19.5, 18);
                Box(30, 37, 24, 1.8, 0.9, "#8592A8");
                Box(30, 41, 24, 1.8, 0.9, "#8592A8");
                Box(30, 45, 24, 1.8, 0.9, "#8592A8");
                Box(40.5, 49, 3, 3, 1.5, "#5FB37D");
                break;
            case AllInOne:
                Box(10, 3, 64, 44, 4, "#E3E8F1", "#A9B5C8");
                Box(13, 6, 58, 32, 1.5, "#F8FAFD", "#4F5D73");
                Icon(42, 22, 21);
                Add("M36,47 L48,47 L50,55 L34,55 Z", "#C3CDDC");
                Box(28, 54.5, 28, 2.5, 1.2, "#A3B0C4");
                break;
            default:
                if (known)
                {
                    Box(12, 5, 60, 40, 4, "#4F5D73");
                    Box(15, 8, 54, 34, 1.5, "#F8FAFD");
                    Icon(42, 25, 22);
                    Box(39, 45, 6, 9, 0, "#A3B0C4");
                    Box(29, 53.5, 26, 3, 1.5, "#A3B0C4");
                    break;
                }
                var empty = new Rectangle { Width = 58, Height = 44, RadiusX = 8, RadiusY = 8, Stroke = Brush("#A9B8D0"), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 2.5 }, Fill = Brush("#F0F4FA") };
                Canvas.SetLeft(empty, 13); Canvas.SetTop(empty, 11); canvas.Children.Add(empty);
                Icon(42, 33, 22);
                break;
        }
        return canvas;
    }
}
