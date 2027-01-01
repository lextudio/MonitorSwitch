using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MonitorSwitch.Mac;

/// <summary>The wires from a display to its devices, in equal columns. Each wire is one path, so it has no seams, and the one in use lies on top.</summary>
internal sealed class WireDiagram : FrameworkElement
{
    private readonly int count, active;
    private static readonly Pen Wire = Pen("#AFBDD3", 2), ActiveWire = Pen("#4A80D6", 3);

    public WireDiagram(int count, int active) => (this.count, this.active, Height) = (count, active, 52);

    protected override void OnRender(DrawingContext drawing)
    {
        for (int i = 0; i < count; i++)
            if (i != active) Draw(drawing, i, Wire, 3);
        if (active >= 0) Draw(drawing, active, ActiveWire, 4);
    }

    private void Draw(DrawingContext drawing, int column, Pen pen, double dot)
    {
        double top = ActualWidth / 2, end = (column + 0.5) * ActualWidth / count, turn = Math.Round(ActualHeight / 2), bottom = ActualHeight - dot;
        double side = Math.Sign(end - top), radius = Math.Min(12, Math.Abs(end - top) / 2);
        var path = new StreamGeometry();
        using (var line = path.Open())
        {
            line.BeginFigure(new Point(top, 0), false, false);
            if (radius >= 1)
            {
                line.LineTo(new Point(top, turn - radius), true, true);
                line.QuadraticBezierTo(new Point(top, turn), new Point(top + side * radius, turn), true, true);
                line.LineTo(new Point(end - side * radius, turn), true, true);
                line.QuadraticBezierTo(new Point(end, turn), new Point(end, turn + radius), true, true);
            }
            line.LineTo(new Point(end, bottom), true, true);
        }
        path.Freeze();
        drawing.DrawGeometry(null, pen, path);
        drawing.DrawEllipse(pen.Brush, null, new Point(end, bottom), dot, dot);
    }

    private static Pen Pen(string color, double width)
    {
        var pen = new Pen(DeviceArt.Brush(color), width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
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
