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

    private PeerControl? OwnControl(DisplayInfo display) => !display.IsReleased && display.CanControl && display.Read is int read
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
    }

    private Said DisplayStatus()
    {
        if (displays.Count == 0) return DisplayService.Problem ?? Texts.Say("Display.NoneFound");
        var usual = displays.Where(display => display.Inputs == null).Select(display => display.Name).ToList();
        return usual.Count == 0 ? Texts.Say("Display.InputsReported") : Texts.Say("Display.InputsUsual", Texts.List(usual));
    }

    private async Task SwitchDeviceAsync(DisplayInfo display, InputEntry entry)
    {
        if (busy) return;
        string input = InputName(entry.Code);
        if (entry.Code == display.Current) { Tell(Texts.Say("Switch.Already", input)); return; }
        busy = true;
        try
        {
            if (display.IsReleased && entry.Code == display.OwnInput) await ReturnAsync(display);
            var controllers = ControllersOf(display);
            // A computer that has taken the display off its desktop sends no picture. It has to do so again first, so it is asked itself.
            if (ReleasedAt(display, entry.Code) is { } away) controllers = [away, .. controllers.Where(controller => controller.Id != away.Id)];
            if (controllers.Count == 0) { Tell(Texts.Say("Switch.NoController")); return; }
            foreach (var controller in controllers)
            {
                Tell(controller.Peer == null ? Texts.Say("Switch.Switching", input) : Texts.Say("Switch.Asking", controller.Name, input));
                SwitchResult result;
                try { result = controller.Peer == null ? await SwitchHereAsync(display, entry.Code) : await update!.SwitchAsync(controller.Peer, display.PeerKey, display.SerialHash, entry.Code); }
                catch (Exception) { result = new SwitchResult(false, Texts.Say("Peer.NoReply", controller.Name)); }
                if (!result.Sent) { Tell(result.Problem); continue; } // the next one may be able to
                if (result.Problem.IsEmpty) display.Current = entry.Code;
                Tell(!result.Problem.IsEmpty ? result.Problem : Texts.Say("Switch.Done", controller.Name, input));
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
        catch (Exception ex) { return new SwitchResult(false, Said.Of(ex)); }
        int? read = null;
        for (int i = 0; i < 3 && read != input; i++)
        {
            await Task.Delay(2000);
            read = await DisplayService.ReadInputAsync(display);
        }
        // Without an answer the command was accepted all the same. The next looks tell whether this computer still reaches the display.
        TakeOver(display, read ?? input);
        ReadingsChanged();
        return new SwitchResult(true, read is int now && now != input ? Texts.Say("Switch.NotStayed", InputName(input), InputName(now)) : "");
    }

    // Another computer asks. Only paired ones get here, see PeerUpdate.
    private async Task<SwitchResult> SwitchForPeerAsync(string from, string key, string serial, int input)
    {
        for (int i = 0; i < 40 && busy; i++) await Task.Delay(250);
        if (!busy && displays.FirstOrDefault(display => display.IsReleased && display.OwnInput == input && IsSame(display, key, serial)) is { } released)
        {
            busy = true;
            try { await ReturnAsync(released); }
            finally { busy = false; }
        }
        var display = displays.FirstOrDefault(display => display.CanControl && !display.IsReleased && IsSame(display, key, serial));
        if (busy || installing || display == null) return new SwitchResult(false, Texts.Say("Switch.CannotNow", MachineName));
        busy = true;
        try
        {
            string asks = peers?.Peers.FirstOrDefault(peer => peer.Id == from)?.Name ?? Texts.Get("Peer.Another");
            var result = await SwitchHereAsync(display, input);
            Tell(!result.Problem.IsEmpty ? result.Problem : Texts.Say("Switch.DoneForPeer", asks, InputName(input)));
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
            || !display.IsReleased && listed.All(other => other.Selector != display.Selector) && found.Any(other => IsSame(other, display.PeerKey, display.SerialHash)));
        displays.InsertRange(0, found);
        LearnOwnInputs(found);
        foreach (var display in found) TakeOver(display, display.Read);
        SyncDisplays();
        LearnFromPeers();
        Save();
        Render();
        peers?.Update(now: true);
        Tell(DisplayStatus());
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
                foreach (var display in displays.Where(display => !display.IsRemote && !display.IsReleased).ToList())
                {
                    int? read = await DisplayService.ReadInputAsync(display);
                    if (busy || display.IsReleased || !displays.Contains(display)) return; // a switch has begun meanwhile and looks for itself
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
