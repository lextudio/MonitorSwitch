using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

// What is known of the computers at a display, and the dialogs of the window.
public partial class MainWindow
{
    /// <summary>What is known of the computer at an input. What the user typed goes before what was learned.</summary>
    private sealed record Device(string Name, string Type, string Form, bool Mine, bool Online);

    private Device DeviceAt(DisplayInfo display, InputEntry entry)
    {
        bool named = !string.IsNullOrWhiteSpace(entry.Name);
        bool mine = entry.Code == display.OwnInput;
        string type = entry.Type != DeviceType.Unknown ? entry.Type : mine ? DisplayService.ThisSystem : entry.PeerType;
        string name = named ? entry.Name : mine ? MachineName : entry.PeerName.Length > 0 ? entry.PeerName : type == DeviceType.Unknown ? Texts.Get("Device.Unknown") : Texts.Get("Device.OfType", DeviceType.NameOf(type));
        string form = mine ? DisplayService.ThisForm : entry.PeerForm;
        return new Device(name, type, form.Length > 0 ? form : DeviceArt.FormOf(name), mine, !mine && IsOnline(entry.PeerId));
    }

    private static TextBlock Centered(string text, double size, FontWeight weight, string color, Thickness margin = default)
        => new() { Text = text, FontSize = size, FontWeight = weight, Foreground = Brush(color), Margin = margin, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static string Maker(string code) => code switch
    {
        "VSC" => "ViewSonic", "DEL" => "Dell", "GSM" => "LG", "SAM" => "Samsung", "ACR" => "Acer", "AUS" => "ASUS", "BNQ" => "BenQ", "PHL" => "Philips",
        "AOC" => "AOC", "LEN" => "Lenovo", "HWP" or "HPN" => "HP", "EIZ" or "ENC" => "EIZO", "APP" => "Apple", "SNY" => "Sony", "XMI" => "Xiaomi", "HUY" or "HWV" => "Huawei",
        "" or "未知厂商" => Texts.Get("Display.UnknownMaker"), // the second is from computers with a version before 1.6.0
        _ => code,
    };

    private bool EditEntry(InputEntry entry, bool adding, List<InputEntry> entries)
    {
        var (dialog, panel) = NewDialog(adding ? Texts.Get("Edit.AddInput") : Texts.Get("Edit.Device"));
        panel.Children.Add(Caption(Texts.Get("Edit.Input")));
        // Any code can be typed; the list has the usual ones.
        var code = new ComboBox { IsEditable = true, FontSize = 13, Padding = new Thickness(7, 6, 7, 6), Margin = new Thickness(0, 0, 0, 14) };
        int[] usual = [15, 16, 17, 18, 27, 1, 3];
        foreach (int value in usual) code.Items.Add(CodeText(value));
        int shown = adding ? usual.FirstOrDefault(value => entries.All(other => other.Code != value), 17) : entry.Code;
        code.Text = CodeText(shown);
        panel.Children.Add(code);
        panel.Children.Add(Caption(entry.PeerName.Length > 0 ? Texts.Get("Edit.NameLearned", entry.PeerName) : Texts.Get("Edit.Name")));
        var name = Box(entry.Name);
        panel.Children.Add(name);
        panel.Children.Add(Caption(Texts.Get("Edit.System")));
        var type = new ComboBox { FontSize = 13, Padding = new Thickness(7, 6, 7, 6) };
        foreach (string value in new[] { DeviceType.Unknown, "macOS", "Windows", "Linux", DeviceType.Console, DeviceType.Other }) type.Items.Add(new ComboBoxItem { Content = value == DeviceType.Unknown ? Texts.Get("Device.Automatic") : DeviceType.NameOf(value), Tag = value });
        type.SelectedItem = type.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == entry.Type) ?? type.Items[0];
        panel.Children.Add(type);
        var error = Note("");
        error.Foreground = Brush("#B4483C");
        panel.Children.Add(error);
        AddDialogButtons(dialog, panel, adding ? Texts.Get("Edit.Add") : Texts.Get("Edit.Save"), () =>
        {
            if (!int.TryParse(code.Text.Split('·')[^1].Trim(), out int value) || value is < 1 or > 255) { error.Text = Texts.Get("Edit.BadCode"); return false; }
            if (entries.Any(other => other != entry && other.Code == value)) { error.Text = Texts.Get("Edit.Exists", InputName(value)); return false; }
            if (value != entry.Code) entry.ForgetPeer();
            (entry.Code, entry.Name, entry.Type) = (value, name.Text.Trim(), (string)((ComboBoxItem)type.SelectedItem).Tag);
            return true;
        });
        return dialog.ShowDialog() == true;
    }

    private static string CodeText(int code) => code is not (15 or 16 or 17 or 18 or 27) ? code.ToString() : $"{InputName(code)} · {code}";

    private (Window, StackPanel) NewDialog(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1D1D1F"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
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
        buttons.Children.Add(new Button { Content = Texts.Get("Button.Close"), IsCancel = true, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 0, 8, 0) });
        var ok = new Button { Content = action, IsDefault = true, Padding = new Thickness(18, 8, 18, 8), Background = Brush("#0071E3"), Foreground = Brushes.White };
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

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("#6E6E73"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("#424245"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };
    private static TextBox Box(string text) => new() { Text = text, FontSize = 13, Padding = new Thickness(7, 6, 7, 6), Margin = new Thickness(0, 0, 0, 14) };
}
