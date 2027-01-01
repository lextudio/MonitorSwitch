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
    private readonly Dictionary<string, DateTime> tried = new();
    private DispatcherTimer? updateTimer;

    private void StartPeers()
    {
        if (settings.FindPeers && peers == null)
        {
            try
            {
                identity ??= new Identity(settings.PrivateKey);
                settings.PrivateKey = identity.Export();
                update = new PeerUpdate(settings.PeerId, identity, id => Dispatcher.Invoke(() => settings.Trusted.GetValueOrDefault(id)),
                    (folder, version) => Dispatcher.BeginInvoke(() => Install(folder, version)));
                peers = new LanPeers(settings.PeerId, DescribeThisComputer, () => Dispatcher.BeginInvoke(PeersChanged));
            }
            catch (Exception ex) when (ex is SocketException or CryptographicException or FormatException)
            {
                StopPeers();
                Status.Text = $"无法使用局域网发现：{ex.Message}";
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
        Render();
    }

    internal static string MachineName => Environment.MachineName.Split('.')[0];

    private PeerMessage DescribeThisComputer() => new("MonitorSwitch", 1, settings.PeerId, MachineName, DisplayService.ThisSystem, DisplayService.ThisForm,
        PeerUpdate.ThisVersion.ToString(), identity!.PublicKey, update!.ListenPort, false,
        displays.Where(display => display.PeerKey.Length > 0 && display.OwnInput.HasValue)
            .Select(display => new PeerDisplay(display.PeerKey, Hash(display.Serial), display.OwnInput!.Value, display.OwnInputSure)).ToList());

    // The others only have to compare serial numbers, not to read them.
    private static string Hash(string serial) => serial.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial)), 0, 8);

    private void PeersChanged()
    {
        if (peers == null) return;
        if (LearnFromPeers()) { Save(); peers.Update(); }
        Render();
        LookForUpdates();
    }

    // A display that shows another computer names that one's input, so the last good answer is kept.
    private void LearnOwnInputs()
    {
        foreach (var display in displays)
        {
            bool taken = !display.OwnInputSure && settings.ForDisplay(display).Any(entry => entry.Code == display.OwnInput && entry.PeerSure);
            if (display.OwnInput is int own && !taken) settings.OwnInputs[display.Selector] = own;
            else display.OwnInput = settings.OwnInputs.TryGetValue(display.Selector, out int known) && known != display.OwnInput ? known : null;
        }
    }

    /// <summary>Puts the computers on the inputs they say they use. True when something has changed.</summary>
    private bool LearnFromPeers()
    {
        bool changed = false;
        foreach (var peer in peers?.Peers ?? new List<Peer>())
        foreach (var display in displays)
        {
            if (peer.Displays.FirstOrDefault(other => IsSame(display, other)) is not { } place) continue;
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

    private static bool IsSame(DisplayInfo display, PeerDisplay other)
        => display.PeerKey.Length > 0 && display.PeerKey == other.Key && (display.Serial.Length == 0 || other.Serial.Length == 0 || Hash(display.Serial) == other.Serial);

    private bool IsOnline(string? id) => id != null && peers?.Peers.Any(peer => peer.Id == id && peer.Online) == true;
    private bool IsPaired(Peer peer) => settings.Trusted.ContainsKey(peer.Id);

    private async void LookForUpdates()
    {
        if (peers == null || update == null || installing) return;
        foreach (var peer in peers.Peers.Where(peer => peer.Online && peer.AppVersion != PeerUpdate.ThisVersion))
        {
            bool newer = peer.AppVersion > PeerUpdate.ThisVersion;
            if (newer && !IsPaired(peer) || tried.TryGetValue(peer.Id, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) continue;
            tried[peer.Id] = DateTime.UtcNow;
            try
            {
                if (newer) Status.Text = $"正在从 {peer.Name} 取新版 {peer.AppVersion}…";
                await (newer ? update.FetchAsync(peer) : update.OfferAsync(peer));
            }
            catch (InvalidDataException ex) { Status.Text = ex.Message; }
            catch (Exception) when (newer) { Status.Text = $"暂时取不到 {peer.Name} 的新版，稍后再试。"; }
            catch (Exception) { /* A computer that is not paired, or cannot be reached. */ }
            if (peers == null || update == null || installing) return;
        }
    }

    private async void Install(string folder, Version version)
    {
        if (installing) return;
        installing = true;
        Status.Text = $"已收到新版 {version}，马上重启。";
        // Never in the middle of something the user is doing.
        while (busy || OwnedWindows.Count > 0) await Task.Delay(500);
        bool minimized = WindowState == WindowState.Minimized;
        StopPeers();
        try
        {
            if (await PeerUpdate.InstallAsync(folder, minimized))
            {
                Close();
                return;
            }
        }
        catch (Exception ex) { Status.Text = $"更新到 {version} 失败，已恢复原版：{ex.Message}"; }
        // The same update would fail again, so this program goes on without asking for it until the next start.
        string message = Status.Text;
        StartPeers();
        Status.Text = message;
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is Peer peer) Pair(peer);
    }

    private void Pair(Peer peer)
    {
        if (identity == null) return;
        var (dialog, panel) = NewDialog($"与 {peer.Name} 配对");
        bool paired = IsPaired(peer);
        panel.Children.Add(Note(paired
            ? $"已配对。{peer.Name} 有新版时，这台会自动更新并重启。"
            : $"配对后，{peer.Name} 有新版时，这台会自动更新并重启。在 {peer.Name} 的同一个窗口里能看到它的配对码，在这里输入一次。"));
        TextBox? code = null;
        if (!paired)
        {
            panel.Children.Add(Caption($"{peer.Name} 的配对码（12 位数字）"));
            panel.Children.Add(code = Box(""));
        }
        panel.Children.Add(Caption($"这台电脑（{MachineName}）的配对码"));
        panel.Children.Add(new TextBlock { Text = Identity.Code(identity.PublicKey), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brush("#315C9F"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(Note($"要让 {peer.Name} 也从这台自动更新，就在那边输入这个码。"));
        var error = Note("");
        error.Foreground = Brush("#B4483C");
        panel.Children.Add(error);
        AddDialogButtons(dialog, panel, paired ? "取消配对" : "配对", () =>
        {
            if (paired) { settings.Trusted.Remove(peer.Id); return true; }
            if (new string(code!.Text.Where(char.IsAsciiDigit).ToArray()) != Identity.Code(peer.PublicKey).Replace(" ", ""))
            {
                error.Text = "配对码不对。请对照另一台窗口里显示的数字。";
                return false;
            }
            settings.Trusted[peer.Id] = peer.PublicKey;
            tried.Remove(peer.Id);
            return true;
        });
        if (dialog.ShowDialog() != true) return;
        Save();
        RenderPeers();
        LookForUpdates();
    }

    private void RenderPeers()
    {
        PeersButton.Content = peers != null ? "局域网发现：开" : "局域网发现：关";
        PeerList.Children.Clear();
        var online = peers?.Peers.Where(peer => peer.Online).ToList() ?? new List<Peer>();
        foreach (var peer in online)
        {
            bool shares = displays.Any(display => peer.Displays.Any(other => IsSame(display, other)));
            var text = new StackPanel();
            var name = new DockPanel();
            name.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Brush("#4FAE74"), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            name.Children.Add(new TextBlock { Text = peer.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#4E5665"), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = $"{peer.System} · {peer.AppVersion} · {(IsPaired(peer) ? "已配对" : "未配对")}", Foreground = Brush("#8C94A3"), FontSize = 11, Margin = new Thickness(15, 2, 0, 0) });
            var button = new Button { Content = text, Padding = new Thickness(11, 7, 8, 8), Margin = new Thickness(0, 0, 0, 2), Background = System.Windows.Media.Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = (shares ? "和这台电脑共用显示器。" : "没有和这台电脑共用的显示器。") + "点击管理配对" };
            button.Click += (_, _) => Pair(peer);
            PeerList.Children.Add(button);
        }
        var newest = online.Where(peer => peer.AppVersion > PeerUpdate.ThisVersion && !IsPaired(peer)).MaxBy(peer => peer.AppVersion);
        UpdateButton.Visibility = newest == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Tag = newest;
        if (newest != null)
        {
            UpdateButton.Content = $"↑  新版 {newest.AppVersion}，配对后更新";
            UpdateButton.ToolTip = $"{newest.Name} 已在用 {newest.AppVersion}，这里是 {PeerUpdate.ThisVersion}";
        }
        if (online.Count == 0)
            PeerList.Children.Add(new TextBlock { Text = peers != null ? "在其他电脑上打开 MonitorSwitch，就会出现在这里。" : "已关闭", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#8C94A3"), FontSize = 12, Margin = new Thickness(11, 0, 8, 0) });
    }
}
