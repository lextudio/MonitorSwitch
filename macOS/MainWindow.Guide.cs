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
        var (dialog, panel) = NewDialog($"把 iPad 接到 {name}");
        dialog.Width = 460;
        var list = new StackPanel();
        var answer = Note("");
        answer.Foreground = Brush("#3F5F95");
        answer.Visibility = Visibility.Collapsed;
        var close = new Button { Content = "关闭", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 10, 0, 0) };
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
            close.Content = done ? "完成" : "关闭";
            (close.Background, close.Foreground) = done ? (Brush("#3F74CB"), Brushes.White) : (Brush("#E4E8F0"), Brush("#596579"));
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
        if (!own && peer == null) return [new($"{name} 现在不在线", "打开它上面的 MonitorSwitch，再回到这里。", false)];
        bool windows = (own ? DisplayService.ThisSystem : peer!.System) == "Windows";
        // Versions before could not use an iPad on Windows.
        if (peer != null && windows && peer.AppVersion < new Version(1, 5))
            return [new($"{name} 要先更新", $"它的 MonitorSwitch 是 {peer.AppVersion}，从 1.5.0 起才能在 Windows 上用 iPad 当屏幕。", false)];

        var found = own ? tablets : AllTablets().Where(tablet => peer!.Tablets.Any(other => other.Id == tablet.Id)).ToList();
        var lacks = own ? missing : peer!.Missing;
        string? needed = own ? MissingForScreen() : lacks.FirstOrDefault(Permission.IsForScreen);
        bool lacksNeeded = needed != null, isRemote = needed == Permission.Remote, lacksDriver = lacksNeeded && !isRemote;
        Task Ask(string permission)
        {
            if (peer != null) return AskPermissionOfAsync(peer, permission);
            Status.Text = AskPermission(permission);
            return Task.CompletedTask;
        }

        // These windows open on the other computer, where somebody has to answer them.
        string there = own ? "" : $"在 {name} 上操作：";
        var steps = new List<GuideStep>();
        if (found.Count > 0) steps.Add(new("在 iPad 上打开 OpenDisplay", $"找到了 {string.Join("、", found.Select(tablet => tablet.Name))}。", true));
        else if (lacks.Contains(Permission.Network)) steps.Add(new("允许使用本地网络", $"{there}没有它，{name} 找不到 iPad。", false, "申请权限", () => Ask(Permission.Network)));
        else steps.Add(new("在 iPad 上打开 OpenDisplay", $"在 iPad 的 App Store 里搜索 OpenDisplay，装好后打开它，让它留在屏幕上。iPad 和 {name} 要在同一个网络里。正在找…", false));

        // A paired computer says what it lacks only after it has found a tablet.
        bool isKnown = own || found.Count > 0;
        if (needed == Permission.DriverForWindows10)
            steps.Add(new("安装 24.12.24 版的虚拟显示器驱动", $"{there}{name} 是 Windows 10。更新的版本在它上面能装上，但不会给出屏幕。\n① 在打开的网页里下载 Signed-Driver-v24.12.24-x64.zip。\n② 装过别的版本的话，先在“设备管理器 › 显示适配器”里卸载 Virtual Display Driver，并勾选删除驱动程序。\n③ 解压，把 MttVDD.inf 所在文件夹里的文件和 vdd_settings.xml 都放进 C:\\VirtualDisplayDriver。\n④ 在“设备管理器 › 操作 › 添加过时硬件”里，依次选手动安装、显示适配器、从磁盘安装，再选这个文件夹里的 MttVDD.inf。\n装好后，这里会自己打勾；没有的话，重启一次 {name}。", false, "打开下载页", () => Ask(needed)));
        else steps.Add(windows
            ? new("安装虚拟显示器驱动", lacksDriver ? $"{there}Windows 自己不能多出一块屏幕，要靠 Virtual Display Driver 这个免费的驱动。\n① 在打开的网页里，从 Assets 下载 VirtualDriverControl-…-x64.exe，然后运行它。\n② 点 Download & install。Windows 会问一次是否允许，选“是”。\n装好后，这里会自己打勾。" : isKnown ? "已经装好。" : "找到 iPad 后再检查。", isKnown && !lacksDriver, "打开下载页", () => Ask(Permission.Driver))
            : new("允许录屏", lacksNeeded ? there + "MonitorSwitch 要把这块扩展屏幕的画面送到 iPad。允许后要重新打开 MonitorSwitch。" : isKnown ? "已经允许。" : "找到 iPad 后再检查。", isKnown && !lacksNeeded, "申请权限", () => Ask(Permission.Screen)));
        if (isRemote)
            steps.Add(new("把画面从远程桌面还给这台电脑", $"{name} 正在被远程桌面使用，这时 Windows 不让程序用虚拟屏幕。\n点下面的按钮，再在 {name} 的远程桌面里允许一次。远程桌面会断开，{name} 会保持登录、不锁屏，在它旁边的人都能用它。\n以后再用远程桌面连它，iPad 上的画面会停，要再做一次这一步。", false, "还给本机", () => Ask(Permission.Remote)));

        var size = new GuideStep("让画面铺满 iPad", $"{there}要把 iPad 的尺寸告诉驱动，Windows 会再问一次是否允许。不设也能用，只是画面铺不满。", false, "设置尺寸", () => Ask(Permission.Size), CanSkip: true);
        bool lacksSize = !lacksNeeded && lacks.Contains(Permission.Size);
        var showing = found.FirstOrDefault(tablet => own ? SessionOf(tablet)?.State == TabletState.Showing : peer!.Tablets.Any(other => other.Id == tablet.Id && other.Shows));
        if (showing == null && lacksSize) steps.Add(size);
        if (showing != null)
            steps.Add(new("把画面切过去", $"{showing.Name} 正在显示 {name}。位置在“{(windows ? "设置 › 系统 › 屏幕" : "系统设置 › 显示器")}”里调整。", true));
        else if (found.Count == 0) steps.Add(new("把画面切过去", $"iPad 会成为 {name} 的扩展屏幕。", false));
        else
            foreach (var tablet in found)
            {
                string? holder = SessionOf(tablet)?.State == TabletState.Showing ? MachineName : PeerShowing(tablet.Id)?.Name;
                steps.Add(new("把画面切过去", holder != null ? $"{tablet.Name} 现在显示 {holder}，会切到 {name}。" : $"{tablet.Name} 会成为 {name} 的扩展屏幕。", false, found.Count > 1 ? $"切 {tablet.Name}" : "切过去", () => SwitchTabletAsync(tablet, peer)));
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
            Background = Brush(step.IsDone ? "#3E8F60" : isNext ? "#3F74CB" : "#A9B5C9"),
            Child = new TextBlock { Text = step.IsDone ? "✓" : number.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = step.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brush("#242938"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 3) });
        text.Children.Add(new TextBlock { Text = step.Note, FontSize = 12, Foreground = Brush("#596579"), TextWrapping = TextWrapping.Wrap });
        if (isNext && step.Do != null)
        {
            var button = new Button { Content = working ? "请稍等…" : step.Action, IsEnabled = !working, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 8, 0, 0), Background = Brush("#3F74CB"), Foreground = Brushes.White };
            button.Click += async (_, _) => await run();
            text.Children.Add(button);
        }
        row.Children.Add(text);
        return row;
    }
}
