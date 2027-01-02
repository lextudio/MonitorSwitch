using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

// The other computers in the network: which display they share with this one, and the program they can hand over.
public partial class MainWindow
{
    private LanPeers? peers;
    private PeerUpdate? update;
    private Identity? identity;
    private bool installing;
    private readonly Dictionary<string, DateTime> tried = new(), shared = new();
    private Window? pairDialog;
    private DispatcherTimer? updateTimer;

    private void StartPeers()
    {
        if (settings.FindPeers && peers == null)
        {
            try
            {
                identity ??= new Identity(settings.PrivateKey);
                settings.PrivateKey = identity.Export();
                update = new PeerUpdate(settings.PeerId, identity, () => Dispatcher.Invoke(() => new Dictionary<string, string>(settings.Trusted)),
                    (id, key) => Dispatcher.Invoke(() => Paired(id, key)), (id, friends) => Dispatcher.BeginInvoke(() => Vouched(id, friends)),
                    (folder, version) => Dispatcher.BeginInvoke(() => Install(folder, version)),
                    (id, key, serial, input) => Dispatcher.InvokeAsync(() => SwitchForPeerAsync(id, key, serial, input)).Task.Unwrap(),
                    (id, action, tablet, to) => Dispatcher.InvokeAsync(() => TabletForPeerAsync(id, action, tablet, to)).Task.Unwrap());
                peers = new LanPeers(settings.PeerId, DescribeThisComputer, () => Dispatcher.BeginInvoke(PeersChanged));
            }
            catch (Exception ex) when (ex is SocketException or CryptographicException or FormatException)
            {
                StopPeers();
                Tell(Texts.Say("Peer.NoDiscovery", Said.Of(ex)));
            }
            // The id and the key have to stay the same from now on.
            Save();
        }
        if (updateTimer == null)
        {
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            updateTimer.Tick += (_, _) => LookForUpdates();
            updateTimer.Start();
        }
        RenderPeers();
    }

    private void StopPeers()
    {
        peers?.Dispose();
        update?.Dispose();
        (peers, update) = (null, null);
    }

    private void Peers_Click(object sender, RoutedEventArgs e)
    {
        settings.FindPeers = peers == null;
        StopPeers();
        Save();
        StartPeers();
        SyncDisplays();
        Render();
    }

    internal static string MachineName => (DisplayService.TestName ?? Environment.MachineName).Split('.')[0];

    private PeerMessage DescribeThisComputer() => new("MonitorSwitch", 1, settings.PeerId, MachineName, DisplayService.ThisSystem, DisplayService.ThisForm,
        PeerUpdate.ThisVersion.ToString(), identity!.PublicKey, update!.ListenPort, false,
        displays.Where(display => display.PeerKey.Length > 0 && display.OwnInput.HasValue)
            .Select(display => new PeerDisplay(display.PeerKey, display.SerialHash, display.OwnInput!.Value, display.OwnInputSure, display.InputEvidence, display.IsReleased)).ToList(),
        displays.Where(display => display.PeerKey.Length > 0).Select(OwnControl).OfType<PeerControl>().ToList(),
        tablets.Select(tablet => new PeerTablet(tablet.Id, tablet.Name, SessionOf(tablet)?.State == TabletState.Showing, SessionOf(tablet)?.Panel?.Width ?? 0, SessionOf(tablet)?.Panel?.Height ?? 0)).ToList(), missing);

    private void PeersChanged()
    {
        if (peers == null) return;
        int before = displays.Count;
        SyncDisplays();
        if (displays.Count != before && !busy) Tell(DisplayStatus());
        if (LearnFromPeers()) { Save(); peers.Update(); }
        Render();
        LookForUpdates();
    }

    // A display that shows another computer names that one's input, so the last good answer is kept.
    private void LearnOwnInputs(IEnumerable<DisplayInfo> found)
    {
        foreach (var display in found)
        {
            // A display that answers this computer also while it shows another one tells nothing about the input of this computer.
            if (display.OwnInputRead && settings.ControlsAway.Contains(display.Selector) && settings.OwnInputs.TryGetValue(display.Selector, out int kept)) { display.OwnInput = kept; display.InputEvidence = "saved"; }
            bool taken = !display.OwnInputSure && settings.ForDisplay(display).Any(entry => entry.Code == display.OwnInput && entry.PeerSure);
            if (display.OwnInput is int own && !taken) settings.OwnInputs[display.Selector] = own;
            else { display.OwnInput = settings.OwnInputs.TryGetValue(display.Selector, out int known) && known != display.OwnInput ? known : null; display.InputEvidence = display.OwnInput.HasValue ? "saved" : "unknown"; }
        }
    }

    /// <summary>Puts the computers on the inputs they say they use. True when something has changed.</summary>
    private bool LearnFromPeers()
    {
        bool changed = false;
        foreach (var peer in peers?.Peers ?? new List<Peer>())
        foreach (var display in displays)
        {
            if (peer.Displays.FirstOrDefault(other => IsSame(display, other.Key, other.Serial)) is not { } place) continue;
            if (place.Input == display.OwnInput)
            {
                // Two computers cannot use one input: the one that is sure has it.
                if (!place.Sure || display.OwnInputSure) continue;
                display.OwnInput = null;
                settings.OwnInputs.Remove(display.Selector);
            }
            var entries = settings.ForDisplay(display);
            var entry = entries.FirstOrDefault(entry => entry.Code == place.Input);
            if (entry == null)
            {
                if (display.Inputs?.Contains(place.Input) == false) continue;
                entries.Add(entry = new InputEntry { Code = place.Input });
            }
            if (entry.PeerId != null && entry.PeerId != peer.Id && entry.PeerSure && !place.Sure && IsOnline(entry.PeerId)) continue;
            foreach (var old in entries.Where(old => old != entry && old.PeerId == peer.Id)) { old.ForgetPeer(); changed = true; }
            if ((entry.PeerId, entry.PeerName, entry.PeerType, entry.PeerForm, entry.PeerSure) == (peer.Id, peer.Name, peer.System, peer.Form, place.Sure)) continue;
            (entry.PeerId, entry.PeerName, entry.PeerType, entry.PeerForm, entry.PeerSure) = (peer.Id, peer.Name, peer.System, peer.Form, place.Sure);
            changed = true;
        }
        return changed;
    }

    private static bool IsSame(DisplayInfo display, string key, string serial)
        => display.PeerKey.Length > 0 && display.PeerKey == key && (display.SerialHash.Length == 0 || serial.Length == 0 || display.SerialHash == serial);

    private bool IsOnline(string? id) => id != null && peers?.Peers.Any(peer => peer.Id == id && peer.Online) == true;
    private bool IsPaired(Peer peer) => settings.Trusted.ContainsKey(peer.Id);

    private async void LookForUpdates()
    {
        if (peers == null || update == null || installing) return;
        foreach (var peer in peers.Peers.Where(peer => peer.Online && IsPaired(peer)))
        {
            if (shared.TryGetValue(peer.Id, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) continue;
            shared[peer.Id] = DateTime.UtcNow;
            try { await update.ExchangeFriendsAsync(peer); }
            catch (Exception) { /* An older version, or a firewall: then the other computer asks. */ }
            if (peers == null || update == null || installing) return;
        }
        foreach (var peer in peers.Peers.Where(peer => peer.Online && peer.AppVersion != PeerUpdate.ThisVersion))
        {
            bool newer = peer.AppVersion > PeerUpdate.ThisVersion;
            if (newer && (!IsPaired(peer) || update.IsReceiving) || tried.TryGetValue(peer.Id, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) continue;
            tried[peer.Id] = DateTime.UtcNow;
            try
            {
                if (newer) Tell(Texts.Say("Update.Fetching", peer.Name, peer.AppVersion));
                await (newer ? update.FetchAsync(peer) : update.OfferAsync(peer));
            }
            catch (Failure ex) { Tell(Said.Of(ex)); }
            catch (Exception ex) when (newer) { Tell(Texts.Say("Update.Later", peer.Name, Said.Of(ex))); }
            catch (Exception) { /* A computer that is not paired, or cannot be reached. */ }
            if (peers == null || update == null || installing) return;
        }
    }

    private async void Install(string folder, Version version)
    {
        if (installing) return;
        installing = true;
        Tell(Texts.Say("Update.Received", version));
        // Never in the middle of something the user is doing.
        while (busy || OwnedWindows.Count > 0)
        {
            // The guide and a report are only read, and would hold the update up for as long as they are open.
            if (!busy && !tabletBusy && !movingTablet && !returning && !askingForSize) (guide ?? shownReport)?.Close();
            await Task.Delay(500);
        }
        bool minimized = WindowState == WindowState.Minimized;
        StopPeers();
        // The new program takes the tablet over, and must not meet this one there.
        var tablet = tabletSession?.Tablet;
        await StopTabletAsync();
        try
        {
            if (await PeerUpdate.InstallAsync(folder, minimized))
            {
                Close();
                return;
            }
        }
        catch (Exception ex) { Tell(Texts.Say("Update.Failed", version, Said.Of(ex))); }
        // The same update would fail again, so this program goes on without asking for it until the next start.
        string message = Status.Text;
        StartPeers();
        if (tablet != null && settings.TabletInUse == tablet.Id) UseTablet(tablet);
        Tell(message);
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is Peer peer) Pair(peer);
    }

    // Both computers get here, whichever of them the code was typed on.
    private void Paired(string id, string key)
    {
        settings.Trusted[id] = key;
        settings.Unpaired.Remove(id);
        TrustChanged();
        if (pairDialog?.Tag as string == id) pairDialog.Close();
        Tell(Texts.Say("Pair.Done", peers?.Peers.FirstOrDefault(peer => peer.Id == id)?.Name ?? Texts.Get("Peer.Another")));
    }

    // Whom a paired computer trusts, this one trusts too. A key that is known already is never replaced.
    private void Vouched(string from, Dictionary<string, string> friends)
    {
        if (!settings.Trusted.ContainsKey(from)) return;
        bool added = false;
        foreach (var (id, key) in friends)
        {
            if (id == settings.PeerId || settings.Trusted.ContainsKey(id) || settings.Unpaired.Contains(id) || settings.Trusted.Count >= 64) continue;
            if (!Guid.TryParse(id, out _) || key is not { Length: > 0 and < 300 }) continue;
            settings.Trusted[id] = key;
            added = true;
        }
        if (added) TrustChanged();
    }

    private void TrustChanged()
    {
        Save();
        tried.Clear();
        shared.Clear();
        SyncDisplays();
        Render();
    }

    private void Pair(Peer peer)
    {
        if (update == null) return;
        bool isPaired = IsPaired(peer);
        var (dialog, panel) = NewDialog(isPaired ? peer.Name : Texts.Get("Pair.Title", peer.Name));
        if (isPaired)
        {
            panel.Children.Add(Note(Texts.Get("Pair.PairedNote", peer.Name)));
            AddDialogButtons(dialog, panel, Texts.Get("Pair.Remove"), () => { settings.Trusted.Remove(peer.Id); settings.Unpaired.Add(peer.Id); TrustChanged(); return true; });
            dialog.ShowDialog();
            return;
        }
        panel.Children.Add(Note(Texts.Get("Pair.Note")));
        panel.Children.Add(Caption(Texts.Get("Pair.TypeTheirs", peer.Name, MachineName)));
        var code = Box("");
        panel.Children.Add(code);
        panel.Children.Add(Caption(Texts.Get("Pair.TypeOurs", peer.Name)));
        string own = update.PairingCode;
        panel.Children.Add(new TextBlock { Text = $"{own[..4]} {own[4..8]} {own[8..]}", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brush("#0066CC"), Margin = new Thickness(0, 0, 0, 4) });
        var error = Note("");
        error.Foreground = Brush("#B4483C");
        panel.Children.Add(error);
        AddDialogButtons(dialog, panel, Texts.Get("Pair.Pair"), async () =>
        {
            string typed = new(code.Text.Where(char.IsAsciiDigit).ToArray());
            if (typed.Length != 12) { error.Text = Texts.Get("Pair.TwelveDigits"); return false; }
            error.Text = Texts.Get("Pair.Pairing");
            try
            {
                if (update != null && await update.PairAsync(peer, typed)) return true;
                error.Text = Texts.Get("Pair.Wrong", peer.Name);
            }
            catch (Exception) { error.Text = Texts.Get("Pair.Blocked", peer.Name); }
            return false;
        });
        (dialog.Tag, pairDialog) = (peer.Id, dialog);
        dialog.ShowDialog();
        pairDialog = null;
        LookForUpdates();
    }
    private void RenderPeers()
    {
        RenderPermissions();
        PeersButton.Content = peers != null ? Texts.Get("Peer.FindOn") : Texts.Get("Peer.FindOff");
        PeerList.Children.Clear();
        var online = peers?.Peers.Where(peer => peer.Online).ToList() ?? new List<Peer>();
        foreach (var peer in online)
        {
            bool shares = displays.Any(display => peer.Displays.Any(other => IsSame(display, other.Key, other.Serial)));
            var text = new StackPanel();
            var name = new DockPanel();
            name.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Brush("#4FAE74"), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            name.Children.Add(new TextBlock { Text = peer.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1D1D1F"), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = $"{DeviceType.NameOf(peer.System)} · {peer.AppVersion} · {(IsPaired(peer) ? Texts.Get("Peer.Paired") : Texts.Get("Peer.Unpaired"))}", Foreground = Brush("#86868B"), FontSize = 11, Margin = new Thickness(15, 2, 0, 0) });
            var button = new Button { Content = text, Padding = new Thickness(11, 7, 8, 8), Margin = new Thickness(0, 0, 0, 2), Background = System.Windows.Media.Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = (shares ? Texts.Get("Peer.Shares") : Texts.Get("Peer.SharesNone")) + Texts.Get("Peer.ClickToManage") };
            button.Click += (_, _) => Pair(peer);
            PeerList.Children.Add(button);
            if (IsPaired(peer))
                foreach (string permission in peer.Missing)
                    PeerList.Children.Add(PermissionButton(permission, Texts.Get("Peer.AsksThere", peer.Name), async () =>
                    {
                        if (permission == Permission.Remote) ShowGuide(peer.Id, peer.Name);
                        else await AskPermissionOfAsync(peer, permission);
                    }));
        }
        var newest = online.Where(peer => peer.AppVersion > PeerUpdate.ThisVersion && !IsPaired(peer)).MaxBy(peer => peer.AppVersion);
        UpdateButton.Visibility = newest == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Tag = newest;
        if (newest != null)
        {
            UpdateButton.Content = Texts.Get("Update.PairFirst", newest.AppVersion);
            UpdateButton.ToolTip = Texts.Get("Update.PairFirstTip", newest.Name, newest.AppVersion, PeerUpdate.ThisVersion);
        }
        if (online.Count == 0)
            PeerList.Children.Add(new TextBlock { Text = peers != null ? Texts.Get("Peer.NoneYet") : Texts.Get("Peer.Off"), TextWrapping = TextWrapping.Wrap, Foreground = Brush("#86868B"), FontSize = 12, Margin = new Thickness(11, 0, 8, 0) });
    }
}
