using System.ComponentModel;
using System.Windows;

namespace MonitorSwitch.Mac;

/// <summary>What one computer asks another to do with a tablet.</summary>
internal static class TabletAction
{
    /// <summary>Connect to it, and show on it when it is free or given.</summary>
    public const string Take = "take";
    /// <summary>Hand it to a computer that is connected to it, and leave it.</summary>
    public const string Give = "give";
    public const string Leave = "leave";
    /// <summary>Ask the person there for a permission, see <see cref="Permission"/>, which is sent in place of the tablet.</summary>
    public const string Ask = "ask";
    /// <summary>Say what this computer sees and what has happened, see <see cref="Diagnostics"/>. It changes nothing.</summary>
    public const string Report = "report";
}

// The tablets in the network, and the one this computer uses as one more screen. Each computer finds the tablets itself and
// tells the others which it can use. To move one, the new computer connects first and the old one then hands it over.
public partial class MainWindow
{
    private ITabletFinder? tabletFinder;
    private TabletSession? tabletSession;
    private IReadOnlyList<Tablet> tablets = [];
    private bool tabletBusy, movingTablet, closing;

    private void StartTablets()
    {
        if (OperatingSystem.IsMacOS()) tabletFinder = new TabletFinder(() => Dispatcher.BeginInvoke(TabletsChanged));
        else if (OperatingSystem.IsWindows()) tabletFinder = new TabletQuery(() => Dispatcher.BeginInvoke(TabletsChanged));
        else return;
        // Left behind when this program was ended by force.
        if (settings.ScreenAttached) LeaveWindowsScreen();
        Closing += CloseWithTablet;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += ReturnToTablet;
        timer.Start();
        TabletsChanged();
        WatchPermissions();
    }

    private void TabletsChanged()
    {
        var before = tablets;
        tablets = tabletFinder?.Tablets ?? [];
        // One that was in use and comes back, as after an update of this program or when its app was opened again.
        if (tabletSession is null or { State: TabletState.Ended } && !tabletBusy && ScreenAllowed()
            && tablets.FirstOrDefault(tablet => tablet.Id == settings.TabletInUse && before.All(other => other.Id != tablet.Id)) is { } back) UseTablet(back);
        LookAtPermissions(); // the others have to hear of the tablet and of what is missing for it at once
        peers?.Update(now: true);
        Render();
    }

    // The tablet keeps the place for the computer it showed, and no other one gets it: so this one has to come back when the connection
    // was lost for longer. It looks first whether the tablet answers, so that the line at the bottom stays as it is until then.
    private async void ReturnToTablet(object? sender, EventArgs e)
    {
        bool IsWanted(Tablet tablet) => !closing && !installing && !tabletBusy && !movingTablet && ScreenAllowed()
            && tabletSession is { State: TabletState.Ended, IsLost: true } && settings.TabletInUse == tablet.Id && tablets.Contains(tablet);
        if (tabletSession?.Tablet.Id is not { } id || tablets.FirstOrDefault(tablet => tablet.Id == id) is not { } tablet || !IsWanted(tablet)) return;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(tablet.Host, tablet.Port, limit.Token);
        }
        catch (Exception exception) when (exception is System.Net.Sockets.SocketException or OperationCanceledException) { return; }
        if (IsWanted(tablet)) UseTablet(tablet);
    }

    private static bool ScreenAllowed() => TestTablet.DrawnPicture || (OperatingSystem.IsWindows() ? WindowsScreen.Find() != null : ScreenRecorder.IsAllowed);

    private TabletSession? SessionOf(Tablet tablet) => tabletSession is { State: not TabletState.Ended } session && session.Tablet.Id == tablet.Id ? session : null;

    private void UseTablet(Tablet tablet)
    {
        settings.TabletInUse = tablet.Id;
        Save();
        tabletSession = new TabletSession(tablet, settings.PeerId, MachineName,
            StartPictureAsync, () => Dispatcher.BeginInvoke(() => TabletStateChanged(tablet)));
        TabletStateChanged(tablet);
    }

    private Task<ITabletPicture> StartPictureAsync(Tablet tablet, TabletPanel panel, TabletLink link, Action<string> failed)
    {
        if (!OperatingSystem.IsWindows()) return MacPicture.StartAsync(tablet, panel, link, Dispatcher, failed);
        Dispatcher.BeginInvoke(() => { windowsPanel = panel; settings.ScreenAttached = true; Save(); LookAtPermissions(); });
        return WindowsPicture.StartAsync(panel, link, settings.ScreenPlace, KeepScreenPlace, failed);
    }

    // The size of the tablet, which the driver on Windows has to offer.
    private TabletPanel? windowsPanel;
    // Another computer that shows the tablet tells its size, so the driver can have it before the first picture here.
    private TabletPanel? WantedPanel => windowsPanel ?? tablets.Select(PanelOf).FirstOrDefault(panel => panel != null);

    private void KeepScreenPlace(int[] place) => Dispatcher.Invoke(() => { (settings.ScreenPlace, settings.ScreenAttached) = (place, false); Save(); });

    private async void LeaveWindowsScreen()
    {
        if (!OperatingSystem.IsWindows() || tabletSession is { State: not TabletState.Ended }) return;
        try
        {
            if (await Task.Run(WindowsScreen.Detach) is { } place) KeepScreenPlace(place);
            else { settings.ScreenAttached = false; Save(); }
        }
        catch (InvalidOperationException exception) { Status.Text = exception.Message; }
    }

    private void TabletStateChanged(Tablet tablet)
    {
        if (closing) return;
        peers?.Update(now: true);
        Render();
        Status.Text = TabletStatus(tablet);
    }

    /// <summary>The tablets this computer finds, and those that only paired computers do.</summary>
    private List<Tablet> AllTablets() => tablets.Concat(PairedOnline().SelectMany(peer => peer.Tablets).Select(tablet => new Tablet(tablet.Id, tablet.Name, "", 0))).DistinctBy(tablet => tablet.Id).ToList();

    private TabletPanel? PanelOf(Tablet tablet) => SessionOf(tablet)?.Panel
        ?? (PairedOnline().SelectMany(peer => peer.Tablets).FirstOrDefault(other => other.Id == tablet.Id && other.Width > 0) is { } told ? new TabletPanel(told.Width, told.Height, 1) : null);

    private Peer? PeerShowing(string tablet) => PairedOnline().FirstOrDefault(peer => peer.Tablets.Any(other => other.Id == tablet && other.Shows));

    // Often something has to be done on the other computer, and a click on a computer switches its display at the same time: the
    // line at the bottom alone is easily missed.
    private void TellNotMoved(Tablet tablet, string name, string problem)
    {
        Status.Text = problem;
        moving.RemoveWhere(key => key.StartsWith(tablet.Id + "|")); // not while the message waits
        Render();
        if (guide != null) return; // it shows the line at the bottom itself
        MessageBox.Show(this, problem, $"{tablet.Name} 没有切到 {name}", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Gives a tablet to a computer, this one when <paramref name="to"/> is null.</summary>
    private async Task SwitchTabletAsync(Tablet tablet, Peer? to)
    {
        if (movingTablet) return;
        movingTablet = true;
        try
        {
            string target = to?.Id ?? settings.PeerId, name = to?.Name ?? MachineName;
            bool own = SessionOf(tablet)?.State == TabletState.Showing;
            var from = own ? null : PeerShowing(tablet.Id);
            if (own ? to == null : from?.Id == target) { Status.Text = $"{tablet.Name} 已经在显示 {name}。"; return; }
            Status.Text = $"正在把 {tablet.Name} 切到 {name}…";
            var taken = await AskTabletAsync(to, TabletAction.Take, tablet.Id);
            if (!taken.Sent) { TellNotMoved(tablet, name, taken.Problem); return; }
            if (own || from != null)
            {
                var given = await AskTabletAsync(from, TabletAction.Give, tablet.Id, target);
                if (!given.Sent)
                {
                    await AskTabletAsync(to, TabletAction.Leave, tablet.Id);
                    TellNotMoved(tablet, name, given.Problem);
                    return;
                }
            }
            if (to == null) Status.Text = TabletStatus(tablet);
            else if (taken.Problem.Length > 0 && !own && from == null) TellNotMoved(tablet, name, taken.Problem);
            else Status.Text = $"{tablet.Name} 已切到 {name}。";
        }
        finally { movingTablet = false; }
    }

    private async Task LeaveTabletAsync(Tablet tablet)
    {
        var from = SessionOf(tablet) != null ? null : PeerShowing(tablet.Id);
        if (from == null && SessionOf(tablet) == null) return;
        var left = await AskTabletAsync(from, TabletAction.Leave, tablet.Id);
        Status.Text = left.Sent ? $"{tablet.Name} 已断开。" : left.Problem;
    }

    private async Task<SwitchResult> AskTabletAsync(Peer? peer, string action, string tablet, string to = "")
    {
        if (peer == null) return await DoTabletAsync(action, tablet, to);
        try { return update == null ? new SwitchResult(false, "局域网发现已关闭。") : await update.TabletAsync(peer, action, tablet, to); }
        catch (Exception) { return new SwitchResult(false, $"连不上 {peer.Name}。"); }
    }

    // Another computer asks. Only paired ones get here, see PeerUpdate.
    private async Task<SwitchResult> TabletForPeerAsync(string from, string action, string tablet, string to)
    {
        if (action == TabletAction.Report) return new SwitchResult(true, OwnReport());
        if (installing || closing) return new SwitchResult(false, $"{MachineName} 正在重启，请稍后再试。");
        if (action == TabletAction.Ask)
            return missing.Contains(tablet) ? new SwitchResult(true, AskPermission(tablet)) : new SwitchResult(false, $"{MachineName} 不缺这个权限。");
        return await DoTabletAsync(action, tablet, to);
    }

    /// <summary>Does here what <see cref="TabletAction"/> says.</summary>
    private async Task<SwitchResult> DoTabletAsync(string action, string id, string to)
    {
        for (int i = 0; i < 40 && tabletBusy; i++) await Task.Delay(250);
        if (tabletBusy) return new SwitchResult(false, $"{MachineName} 正忙，请稍后再试。");
        tabletBusy = true;
        try
        {
            var tablet = tablets.FirstOrDefault(tablet => tablet.Id == id);
            var session = tabletSession is { State: not TabletState.Ended } running && running.Tablet.Id == id ? running : null;
            switch (action)
            {
                case TabletAction.Take:
                    if (tablet == null) return new SwitchResult(false, $"{MachineName} 找不到这块平板。");
                    if (session == null)
                    {
                        if (MissingForScreen() is { } needed)
                        {
                            return new SwitchResult(false, $"{MachineName} {Permission.ProblemOf(needed)}，画面送不到平板。{(needed == Permission.Remote ? "点它和平板之间的虚线，按步骤把画面还给它。" : AskPermission(needed))}");
                        }
                        await StopTabletAsync();
                        UseTablet(tablet);
                        session = tabletSession!;
                    }
                    // Right after it is connected the tablet has not said yet whose turn it is, which is no answer for two seconds.
                    bool IsOpen(int unsaid) => session.State is TabletState.Connecting or TabletState.Starting || session.State == TabletState.Waiting && session.HolderName.Length == 0 && unsaid < 20;
                    for (int i = 0, unsaid = 0; i < 100 && IsOpen(unsaid); i++)
                    {
                        if (session.State == TabletState.Waiting) unsaid++;
                        await Task.Delay(100);
                    }
                    if (session.State is TabletState.Showing or TabletState.Waiting) return new SwitchResult(true, session.State == TabletState.Showing ? "" : TabletStatus(tablet));
                    string problem = session.Problem.Length > 0 ? session.Problem : $"{MachineName} 连不上 {tablet.Name}。";
                    await ForgetTabletAsync();
                    return new SwitchResult(false, problem);
                case TabletAction.Give:
                    if (session == null) return new SwitchResult(false, $"{MachineName} 没有在用这块平板。");
                    if (!await session.GiveAsync(to)) return new SwitchResult(false, $"{session.Tablet.Name} 没能移交，仍在显示 {MachineName}。");
                    await ForgetTabletAsync();
                    return new SwitchResult(true, "");
                case TabletAction.Leave:
                    if (session != null) await ForgetTabletAsync();
                    return new SwitchResult(true, "");
                default: return new SwitchResult(false, $"{MachineName} 的 MonitorSwitch 版本太旧。");
            }
        }
        finally { tabletBusy = false; }
    }

    private async Task ForgetTabletAsync()
    {
        await StopTabletAsync();
        settings.TabletInUse = null;
        Save();
        peers?.Update(now: true);
        Render();
    }
    private async Task StopTabletAsync()
    {
        if (tabletSession is not { } session) return;
        await session.StopAsync();
        tabletSession = null;
    }

    // The tablet has to hear that this computer leaves, or it keeps the place for it.
    private async void CloseWithTablet(object? sender, CancelEventArgs e)
    {
        if (tabletSession is not { State: not TabletState.Ended } || closing) { tabletFinder?.Dispose(); return; }
        e.Cancel = closing = true;
        await Task.WhenAny(StopTabletAsync(), Task.Delay(3000));
        Close();
    }

    private string TabletStatus(Tablet tablet) => SessionOf(tablet) is { } session
        ? session.State switch
        {
            TabletState.Connecting => session.Problem.Length > 0 ? session.Problem + "正在重新连接…" : $"正在连接 {tablet.Name}…",
            TabletState.Waiting => session.HolderName.Length > 0 ? $"{tablet.Name} 正在显示 {session.HolderName}。在 {session.HolderName} 上断开，或在平板上选择这台电脑。" : $"{tablet.Name} 把位置留给了另一台现在不在的电脑。打开那台电脑上的 MonitorSwitch，或者摇一摇平板打开 OpenDisplay 的设置，在 Playback 里点 {MachineName} 旁边的 Grant。",
            TabletState.Starting => session.Problem.Length > 0 ? session.Problem : "正在建立扩展屏幕…",
            _ => $"{tablet.Name} 是这台电脑的扩展屏幕，位置在“{(OperatingSystem.IsWindows() ? "设置 › 系统 › 屏幕" : "系统设置 › 显示器")}”里调整。",
        }
        : tabletSession is { State: TabletState.Ended, Problem.Length: > 0 } ended && ended.Tablet.Id == tablet.Id ? ended.Problem : $"{tablet.Name} 可以当作这台电脑的扩展屏幕。";
}
