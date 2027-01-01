using System.Windows.Threading;

namespace MonitorSwitch.Mac;

// One computer switches each display. The others ask it and show what it says, so there is one truth about every display.
public partial class MainWindow
{
    /// <summary>A computer that can switch a display; <see cref="Peer"/> is null for this one.</summary>
    private sealed record Controller(string Id, Peer? Peer, PeerControl Display)
    {
        public string Name => Peer?.Name ?? MachineName;
    }

    private DispatcherTimer? watchTimer;
    private bool watching;

    /// <summary>
    /// The paired computers that can switch a display, the one in charge first. Every computer comes to the same order by itself:
    /// those that have done it while the display showed another computer go first, as others may lose the display then.
    /// </summary>
    private List<Controller> ControllersOf(DisplayInfo display)
    {
        var controllers = new List<Controller>();
        if (OwnControl(display) is { } own) controllers.Add(new Controller(settings.PeerId, null, own));
        foreach (var peer in PairedOnline())
            if (peer.Controls.FirstOrDefault(control => IsSame(display, control.Key, control.Serial)) is { } control) controllers.Add(new Controller(peer.Id, peer, control));
        return controllers.OrderByDescending(controller => controller.Display.Away).ThenBy(controller => controller.Id, StringComparer.Ordinal).ToList();
    }

    private IEnumerable<Peer> PairedOnline() => peers?.Peers.Where(peer => peer.Online && IsPaired(peer)) ?? [];

    private PeerControl? OwnControl(DisplayInfo display) => display.CanControl && display.Read is int read
        ? new PeerControl(display.PeerKey, display.SerialHash, display.Name, display.Manufacturer, read, display.Inputs, settings.ControlsAway.Contains(display.Selector)) : null;

    /// <summary>Takes over what the computers in charge say, with the displays that only they can reach.</summary>
    private void SyncDisplays()
    {
        foreach (var control in PairedOnline().SelectMany(peer => peer.Controls))
            if (!displays.Any(display => IsSame(display, control.Key, control.Serial)))
                displays.Add(new DisplayInfo { Name = control.Name, Manufacturer = control.Maker, Inputs = control.Inputs, PeerKey = control.Key, RemoteSerial = control.Serial, Selector = $"peer:{control.Key}:{control.Serial}" });
        foreach (var display in displays.ToList())
        {
            var controller = ControllersOf(display).FirstOrDefault();
            if (controller != null) display.Current = controller.Display.Current;
            else if (display.IsRemote) displays.Remove(display);
            else display.Current = display.Read;
        }
        if (selectedDisplay == null || !displays.Contains(selectedDisplay)) selectedDisplay = displays.FirstOrDefault();
    }

    private string DisplayStatus()
    {
        if (selectedDisplay == null) return DisplayService.Problem ?? "没有找到显示器。请检查连接和 DDC/CI 设置。";
        var controller = ControllersOf(selectedDisplay).FirstOrDefault();
        if (controller?.Peer != null) return $"这台显示器由 {controller.Name} 切换，在这里点击设备就会请它切换。";
        return selectedDisplay.Inputs != null ? "接口由显示器报告，可右键填写各接口所连的设备。" : "端口为常见输入代码，请按显示器的实际接口编辑。";
    }

    private async Task SwitchDeviceAsync(DisplayInfo display, InputEntry entry)
    {
        if (busy) return;
        string input = InputName(entry.Code);
        if (entry.Code == display.Current) { Status.Text = $"{input} 已是当前输入。"; return; }
        busy = true;
        try
        {
            var controllers = ControllersOf(display);
            if (controllers.Count == 0) { Status.Text = "现在没有电脑能控制这台显示器。请在接着它的电脑上打开 MonitorSwitch，并和这台配对。"; return; }
            foreach (var controller in controllers)
            {
                Status.Text = controller.Peer == null ? $"正在切换到 {input}…" : $"正在请 {controller.Name} 切换到 {input}…";
                SwitchResult result;
                try { result = controller.Peer == null ? await SwitchHereAsync(display, entry.Code) : await update!.SwitchAsync(controller.Peer, display.PeerKey, display.SerialHash, entry.Code); }
                catch (Exception) { result = new SwitchResult(false, $"连不上 {controller.Name}。"); }
                if (!result.Sent) { Status.Text = result.Problem; continue; } // the next one may be able to
                if (result.Problem.Length == 0) display.Current = entry.Code;
                Status.Text = result.Problem.Length > 0 ? result.Problem : $"{controller.Name} 已切换到 {input}。";
                Render();
                return;
            }
        }
        finally { busy = false; }
    }

    /// <summary>Switches a display from this computer, and looks whether it stays there. The caller has set <see cref="busy"/>.</summary>
    private async Task<SwitchResult> SwitchHereAsync(DisplayInfo display, int input)
    {
        try { await DisplayService.SetInputAsync(display, input); }
        catch (Exception ex) { return new SwitchResult(false, ex.Message); }
        int? read = null;
        for (int i = 0; i < 3 && read != input; i++)
        {
            await Task.Delay(2000);
            read = await DisplayService.ReadInputAsync(display);
        }
        // Without an answer the command was accepted all the same. The next looks tell whether this computer still reaches the display.
        TakeOver(display, read ?? input);
        ReadingsChanged();
        return new SwitchResult(true, read is int now && now != input ? $"显示器没有停在 {InputName(input)}，现在是 {InputName(now)}。那个接口可能没有信号。" : "");
    }

    // Another computer asks. Only paired ones get here, see PeerUpdate.
    private async Task<SwitchResult> SwitchForPeerAsync(string from, string key, string serial, int input)
    {
        for (int i = 0; i < 40 && busy; i++) await Task.Delay(250);
        var display = displays.FirstOrDefault(display => display.CanControl && IsSame(display, key, serial));
        if (busy || installing || display == null) return new SwitchResult(false, $"{MachineName} 现在控制不了这台显示器。");
        busy = true;
        try
        {
            string asks = peers?.Peers.FirstOrDefault(peer => peer.Id == from)?.Name ?? "另一台电脑";
            var result = await SwitchHereAsync(display, input);
            Status.Text = result.Problem.Length > 0 ? result.Problem : $"已按 {asks} 的请求切换到 {InputName(input)}。";
            return result;
        }
        finally { busy = false; }
    }

    private void TakeOver(DisplayInfo display, int? read)
    {
        // One missing answer says nothing yet: a display is deaf for a moment while it switches.
        display.Missed = read == null ? display.Missed + 1 : 0;
        if (display.Missed is > 0 and < 3) return;
        (display.Read, display.CanControl) = (read, read != null);
        if (read != null && display.OwnInput is int own && own != read && settings.ControlsAway.Add(display.Selector)) Save();
    }

    private void ReadingsChanged()
    {
        SyncDisplays();
        peers?.Update(now: true);
        Render();
    }

    /// <summary>
    /// Adds the displays that were connected since the last look. Those known already stay as they are, also when they do not
    /// answer: what they show now need not be this computer, and one that is switched away can be missing in the list.
    /// </summary>
    private async Task FindNewDisplaysAsync()
    {
        // One that has never answered counts as new too: nothing is known about it yet.
        bool IsNew(string selector) => displays.All(display => display.Selector != selector || display.Read == null && display.OwnInput == null);
        if (!(await DisplayService.SelectorsAsync()).Any(IsNew)) return;
        var listed = await DisplayService.ListAsync();
        if (busy || installing) return;
        // A display just connected can be deaf for a moment. Without an answer nothing tells the input of this computer, so it waits for the next look.
        var found = listed.Where(display => IsNew(display.Selector) && display.Read != null).ToList();
        if (found.Count == 0) return;
        // The same display can have been known from another computer, or at another port of this one.
        displays.RemoveAll(display => found.Any(other => other.Selector == display.Selector)
            || listed.All(other => other.Selector != display.Selector) && found.Any(other => IsSame(other, display.PeerKey, display.SerialHash)));
        displays.InsertRange(0, found);
        LearnOwnInputs(found);
        foreach (var display in found) TakeOver(display, display.Read);
        if (selectedDisplay == null || !displays.Contains(selectedDisplay)) selectedDisplay = found[0];
        SyncDisplays();
        LearnFromPeers();
        Save();
        Render();
        peers?.Update(now: true);
        Status.Text = DisplayStatus();
    }

    /// <summary>Notices a display that is connected, when somebody uses the buttons of one, or when one can no longer be reached.</summary>
    private void WatchDisplays()
    {
        if (watchTimer != null) return;
        watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        watchTimer.Tick += async (_, _) =>
        {
            if (busy || watching || installing) return;
            watching = true;
            try
            {
                await FindNewDisplaysAsync();
                if (busy || installing) return;
                bool changed = false;
                foreach (var display in displays.Where(display => !display.IsRemote).ToList())
                {
                    int? read = await DisplayService.ReadInputAsync(display);
                    if (busy || !displays.Contains(display)) return; // a switch has begun meanwhile and looks for itself
                    var before = (display.Read, display.CanControl);
                    TakeOver(display, read);
                    changed |= before != (display.Read, display.CanControl);
                }
                if (changed) ReadingsChanged();
            }
            finally { watching = false; }
        };
        watchTimer.Start();
    }
}
