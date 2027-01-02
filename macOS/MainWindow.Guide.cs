using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

// Leads the user from a computer without a shared screen to an iPad as its screen. Each step looks by itself whether it is done.
public partial class MainWindow
{
    private sealed record GuideStep(string Title, string Note, bool IsDone, string Action = "", Func<Task>? Do = null, bool CanSkip = false);

    private Window? guide;

    /// <param name="id">The computer that gets the iPad: this one or a paired one.</param>
    private void ShowGuide(string id, string name)
    {
        var (dialog, panel) = NewDialog(Texts.Get("Guide.Title", name));
        dialog.Width = 460;
        var list = new StackPanel();
        var answer = Note("");
        answer.Foreground = Brush("#0066CC");
        answer.Visibility = Visibility.Collapsed;
        var close = new Button { Content = Texts.Get("Button.Close"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(list);
        panel.Children.Add(answer);
        panel.Children.Add(close);

        string shown = "";
        bool working = false;
        void Look()
        {
            var steps = GuideSteps(id, name);
            // Drawn anew only for a change, or a click could get lost.
            string now = working + string.Join("|", steps.Select(step => $"{step.Title}{step.Note}{step.IsDone}{step.Action}"));
            if (now == shown) return;
            shown = now;
            list.Children.Clear();
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                // One step at a time: the later ones wait for it.
                bool isNext = !step.IsDone && steps.Take(i).All(before => before.IsDone || before.CanSkip || before.Title == step.Title);
                list.Children.Add(DrawStep(i + 1, step, isNext, working, async () =>
                {
                    working = true;
                    Look();
                    try { await step.Do!(); }
                    finally { working = false; }
                    answer.Text = Status.Text;
                    answer.Visibility = Visibility.Visible;
                    Look();
                }));
            }
            bool done = steps.All(step => step.IsDone || step.CanSkip);
            if (done) answer.Visibility = Visibility.Collapsed; // the last step says it
            close.Content = done ? Texts.Get("Button.Done") : Texts.Get("Button.Close");
            (close.Background, close.Foreground) = done ? (Brush("#0071E3"), Brushes.White) : (Brush("#E8E8ED"), Brush("#424245"));
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Look();
        timer.Start();
        Look();
        guide = dialog;
        try { dialog.ShowDialog(); }
        finally { guide = null; timer.Stop(); }
    }

    private List<GuideStep> GuideSteps(string id, string name)
    {
        bool own = id == settings.PeerId;
        var peer = own ? null : PairedOnline().FirstOrDefault(other => other.Id == id);
        if (!own && peer == null) return [new(Texts.Get("Guide.Offline", name), Texts.Get("Guide.OfflineText"), false)];
        bool windows = (own ? DisplayService.ThisSystem : peer!.System) == "Windows";
        // Versions before could not use an iPad on Windows.
        if (peer != null && windows && peer.AppVersion < new Version(1, 5))
            return [new(Texts.Get("Guide.Old", name), Texts.Get("Guide.OldText", peer.AppVersion), false)];

        var found = own ? tablets : AllTablets().Where(tablet => peer!.Tablets.Any(other => other.Id == tablet.Id)).ToList();
        var lacks = own ? missing : peer!.Missing;
        string? needed = own ? MissingForScreen() : lacks.FirstOrDefault(Permission.IsForScreen);
        bool lacksNeeded = needed != null, isRemote = needed == Permission.Remote, lacksDriver = lacksNeeded && !isRemote;
        Task Ask(string permission)
        {
            if (peer != null) return AskPermissionOfAsync(peer, permission);
            Tell(AskPermission(permission));
            return Task.CompletedTask;
        }

        // These windows open on the other computer, where somebody has to answer them.
        string there = own ? "" : Texts.Get("Guide.There", name);
        var steps = new List<GuideStep>();
        if (found.Count > 0) steps.Add(new(Texts.Get("Guide.Tablet"), Texts.Get("Guide.TabletFound", Texts.List(found.Select(tablet => tablet.Name))), true));
        else if (lacks.Contains(Permission.Network)) steps.Add(new(Texts.Get("Guide.Network"), Texts.Get("Guide.NetworkText", there, name), false, Texts.Get("Guide.Ask"), () => Ask(Permission.Network)));
        else steps.Add(new(Texts.Get("Guide.Tablet"), Texts.Get("Guide.TabletText", name), false));

        // A paired computer says what it lacks only after it has found a tablet.
        bool isKnown = own || found.Count > 0;
        if (needed == Permission.DriverForWindows10)
            steps.Add(new(Texts.Get("Guide.Driver10"), Texts.Get("Guide.Driver10Text", there, name), false, Texts.Get("Guide.OpenDownload"), () => Ask(needed)));
        else steps.Add(windows
            ? new(Texts.Get("Guide.Driver"), lacksDriver ? Texts.Get("Guide.DriverText", there) : isKnown ? Texts.Get("Guide.Installed") : Texts.Get("Guide.CheckLater"), isKnown && !lacksDriver, Texts.Get("Guide.OpenDownload"), () => Ask(Permission.Driver))
            : new(Texts.Get("Guide.Screen"), lacksNeeded ? there + Texts.Get("Guide.ScreenText") : isKnown ? Texts.Get("Guide.Allowed") : Texts.Get("Guide.CheckLater"), isKnown && !lacksNeeded, Texts.Get("Guide.Ask"), () => Ask(Permission.Screen)));
        if (isRemote)
            steps.Add(new(Texts.Get("Guide.Remote"), Texts.Get("Guide.RemoteText", name), false, Texts.Get("Guide.Return"), () => Ask(Permission.Remote)));

        var size = new GuideStep(Texts.Get("Guide.Size"), Texts.Get("Guide.SizeText", there), false, Texts.Get("Guide.SetSize"), () => Ask(Permission.Size), CanSkip: true);
        bool lacksSize = !lacksNeeded && lacks.Contains(Permission.Size);
        var showing = found.FirstOrDefault(tablet => own ? SessionOf(tablet)?.State == TabletState.Showing : peer!.Tablets.Any(other => other.Id == tablet.Id && other.Shows));
        if (showing == null && lacksSize) steps.Add(size);
        if (showing != null)
            steps.Add(new(Texts.Get("Guide.Move"), Texts.Get("Guide.Showing", showing.Name, name, windows ? Texts.Get("Pane.DisplaysWindows") : Texts.Get("Pane.DisplaysMac")), true));
        else if (found.Count == 0) steps.Add(new(Texts.Get("Guide.Move"), Texts.Get("Guide.WillBe", name), false));
        else
            foreach (var tablet in found)
            {
                string? holder = SessionOf(tablet)?.State == TabletState.Showing ? MachineName : PeerShowing(tablet.Id)?.Name;
                steps.Add(new(Texts.Get("Guide.Move"), holder != null ? Texts.Get("Guide.WillLeave", tablet.Name, holder, name) : Texts.Get("Guide.WillBeNamed", tablet.Name, name), false, found.Count > 1 ? Texts.Get("Guide.SwitchNamed", tablet.Name) : Texts.Get("Guide.Switch"), () => SwitchTabletAsync(tablet, peer)));
            }
        if (showing != null && lacksSize) steps.Add(size);
        return steps;
    }

    private static FrameworkElement DrawStep(int number, GuideStep step, bool isNext, bool working, Func<Task> run)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Opacity = step.IsDone || isNext ? 1 : 0.55 };
        var mark = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 0),
            Background = Brush(step.IsDone ? "#3E8F60" : isNext ? "#0071E3" : "#AEAEB2"),
            Child = new TextBlock { Text = step.IsDone ? "✓" : number.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = step.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1D1D1F"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 3) });
        text.Children.Add(new TextBlock { Text = step.Note, FontSize = 12, Foreground = Brush("#424245"), TextWrapping = TextWrapping.Wrap });
        if (isNext && step.Do != null)
        {
            var button = new Button { Content = working ? Texts.Get("Guide.Working") : step.Action, IsEnabled = !working, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 8, 0, 0), Background = Brush("#0071E3"), Foreground = Brushes.White };
            button.Click += async (_, _) => await run();
            text.Children.Add(button);
        }
        row.Children.Add(text);
        return row;
    }
}
