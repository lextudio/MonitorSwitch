using System.Windows;
using System.Windows.Controls;

namespace MonitorSwitch.Mac;

// The language of the window. It is chosen at the side and changes at once.
public partial class MainWindow
{
    private Said told = Said.Nothing;

    /// <summary>Shows something in the line at the bottom.</summary>
    private void Tell(Said what)
    {
        told = what;
        Status.Text = what;
    }

    private void ShowLanguage()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var sign = Pictogram.Translate.Draw(16, "#596579");
        sign.Margin = new Thickness(0, 0, 6, 0);
        content.Children.Add(sign);
        content.Children.Add(new TextBlock { Text = Texts.Languages.First(language => language.Code == Texts.Language).Name, VerticalAlignment = VerticalAlignment.Center });
        LanguageButton.Content = content;
        LanguageButton.ToolTip = Texts.Get("Window.Language");
        System.Windows.Automation.AutomationProperties.SetName(LanguageButton, Texts.Get("Window.Language"));
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Add(string name, string? language)
        {
            var item = new MenuItem { Header = name, IsChecked = settings.Language == language };
            item.Click += (_, _) => SetLanguage(language);
            menu.Items.Add(item);
        }
        Add(Texts.Get("Window.SystemLanguage"), null);
        menu.Items.Add(new Separator());
        foreach (var (code, name) in Texts.Languages) Add(name, code);
        menu.IsOpen = true;
    }

    private void SetLanguage(string? language)
    {
        settings.Language = language;
        Save();
        Texts.Choose(language);
        ShowLanguage();
        Tell(told);
        Render();
    }
}
