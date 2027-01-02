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

    private Task<ITabletPicture> StartPictureAsync(Tablet tablet, TabletPanel panel, TabletLink link, Action<Said> failed)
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
        catch (InvalidOperationException exception) { Tell(Said.Of(exception)); }
    }

    private void TabletStateChanged(Tablet tablet)
    {
        if (closing) return;
        peers?.Update(now: true);
        Render();
        Tell(TabletStatus(tablet));
    }

    /// <summary>The tablets this computer finds, and those that only paired computers do.</summary>
    private List<Tablet> AllTablets() => tablets.Concat(PairedOnline().SelectMany(peer => peer.Tablets).Select(tablet => new Tablet(tablet.Id, tablet.Name, "", 0))).DistinctBy(tablet => tablet.Id).ToList();

    private TabletPanel? PanelOf(Tablet tablet) => SessionOf(tablet)?.Panel
        ?? (PairedOnline().SelectMany(peer => peer.Tablets).FirstOrDefault(other => other.Id == tablet.Id && other.Width > 0) is { } told ? new TabletPanel(told.Width, told.Height, 1) : null);

    private Peer? PeerShowing(string tablet) => PairedOnline().FirstOrDefault(peer => peer.Tablets.Any(other => other.Id == tablet && other.Shows));

    // Often something has to be done on the other computer, and a click on a computer switches its display at the same time: the
    // line at the bottom alone is easily missed.
    private void TellNotMoved(Tablet tablet, string name, Said problem)
    {
        Tell(problem);
        moving.RemoveWhere(key => key.StartsWith(tablet.Id + "|")); // not while the message waits
        Render();
        if (guide != null) return; // it shows the line at the bottom itself
        MessageBox.Show(this, problem, Texts.Get("Tablet.NotSwitched", tablet.Name, name), MessageBoxButton.OK, MessageBoxImage.Warning);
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
            if (own ? to == null : from?.Id == target) { Tell(Texts.Say("Tablet.Already", tablet.Name, name)); return; }
            Tell(Texts.Say("Tablet.Switching", tablet.Name, name));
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
            if (to == null) Tell(TabletStatus(tablet));
            else if (!taken.Problem.IsEmpty && !own && from == null) TellNotMoved(tablet, name, taken.Problem);
            else Tell(Texts.Say("Tablet.Switched", tablet.Name, name));
        }
        finally { movingTablet = false; }
    }

    private async Task LeaveTabletAsync(Tablet tablet)
    {
        var from = SessionOf(tablet) != null ? null : PeerShowing(tablet.Id);
        if (from == null && SessionOf(tablet) == null) return;
        var left = await AskTabletAsync(from, TabletAction.Leave, tablet.Id);
        Tell(left.Sent ? Texts.Say("Tablet.Disconnected", tablet.Name) : left.Problem);
    }

    private async Task<SwitchResult> AskTabletAsync(Peer? peer, string action, string tablet, string to = "")
    {
        if (peer == null) return await DoTabletAsync(action, tablet, to);
        try { return update == null ? new SwitchResult(false, Texts.Say("Peer.DiscoveryIsOff")) : await update.TabletAsync(peer, action, tablet, to); }
        catch (Exception) { return new SwitchResult(false, Texts.Say("Peer.NoReply", peer.Name)); }
    }

    // Another computer asks. Only paired ones get here, see PeerUpdate.
    private async Task<SwitchResult> TabletForPeerAsync(string from, string action, string tablet, string to)
    {
        if (action == TabletAction.Report) return new SwitchResult(true, OwnReport());
        if (installing || closing) return new SwitchResult(false, Texts.Say("Peer.Restarting", MachineName));
        if (action == TabletAction.Ask)
            return missing.Contains(tablet) ? new SwitchResult(true, AskPermission(tablet)) : new SwitchResult(false, Texts.Say("Permission.NotLacking", MachineName));
        return await DoTabletAsync(action, tablet, to);
    }

    /// <summary>Does here what <see cref="TabletAction"/> says.</summary>
    private async Task<SwitchResult> DoTabletAsync(string action, string id, string to)
    {
        for (int i = 0; i < 40 && tabletBusy; i++) await Task.Delay(250);
        if (tabletBusy) return new SwitchResult(false, Texts.Say("Peer.Busy", MachineName));
        tabletBusy = true;
        try
        {
            var tablet = tablets.FirstOrDefault(tablet => tablet.Id == id);
            var session = tabletSession is { State: not TabletState.Ended } running && running.Tablet.Id == id ? running : null;
            switch (action)
            {
                case TabletAction.Take:
                    if (tablet == null) return new SwitchResult(false, Texts.Say("Tablet.NotFound", MachineName));
                    if (session == null)
                    {
                        if (MissingForScreen() is { } needed)
                        {
                            return new SwitchResult(false, Texts.Say("Tablet.Lacks", MachineName, Permission.ProblemOf(needed), needed == Permission.Remote ? Texts.Say("Tablet.ReturnFirst") : AskPermission(needed)));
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
                    Said problem = !session.Problem.IsEmpty ? session.Problem : Texts.Say("Tablet.CannotReach", MachineName, tablet.Name);
                    await ForgetTabletAsync();
                    return new SwitchResult(false, problem);
                case TabletAction.Give:
                    if (session == null) return new SwitchResult(false, Texts.Say("Tablet.NotInUse", MachineName));
                    if (!await session.GiveAsync(to)) return new SwitchResult(false, Texts.Say("Tablet.NotGiven", session.Tablet.Name, MachineName));
                    await ForgetTabletAsync();
                    return new SwitchResult(true, "");
                case TabletAction.Leave:
                    if (session != null) await ForgetTabletAsync();
                    return new SwitchResult(true, "");
                default: return new SwitchResult(false, Texts.Say("Peer.TooOld", MachineName));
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

    private Said TabletStatus(Tablet tablet) => SessionOf(tablet) is { } session
        ? session.State switch
        {
            TabletState.Connecting => !session.Problem.IsEmpty ? Texts.Say("Tablet.Reconnecting", session.Problem) : Texts.Say("Tablet.Connecting", tablet.Name),
            TabletState.Waiting => session.HolderName.Length > 0 ? Texts.Say("Tablet.ShowsOther", tablet.Name, session.HolderName) : Texts.Say("Tablet.Reserved", tablet.Name, MachineName),
            TabletState.Starting => !session.Problem.IsEmpty ? session.Problem : Texts.Say("Tablet.Starting"),
            _ => Texts.Say("Tablet.InUse", tablet.Name, Texts.Say(OperatingSystem.IsWindows() ? "Pane.DisplaysWindows" : "Pane.DisplaysMac")),
        }
        : tabletSession is { State: TabletState.Ended, Problem.IsEmpty: false } ended && ended.Tablet.Id == tablet.Id ? ended.Problem : Texts.Say("Tablet.CanBe", tablet.Name);
}
