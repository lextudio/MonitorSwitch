using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace MonitorSwitch.Mac;

/// <summary>Where a computer is connected to a display. <see cref="Released"/>: it sends no picture there, and has to be asked to do it again. <see cref="Key"/> and <see cref="Serial"/> name the display the same way on every system.</summary>
internal sealed record PeerDisplay(string Key, string Serial, int Input, bool Sure, string Evidence = "unknown", bool Released = false);

/// <summary>A display a computer can switch, and what it shows. <see cref="Away"/>: also while it shows another computer.</summary>
internal sealed record PeerControl(string Key, string Serial, string Name, string Maker, int Current, List<int>? Inputs, bool Away);

/// <summary>A tablet a computer can use as a screen, and whether it does. The size is 0 when it has never been told.</summary>
internal sealed record PeerTablet(string Id, string Name, bool Shows, int Width, int Height);

/// <summary>What a computer tells the others in its network.</summary>
internal sealed record PeerMessage(string App, int Version, string Id, string Name, string System, string Form, string AppVersion, string PublicKey, int UpdatePort, bool Reply, List<PeerDisplay> Displays, List<PeerControl>? Controls = null, List<PeerTablet>? Tablets = null, List<string>? Missing = null);

internal sealed record Peer(string Id, string Name, string System, string Form, Version AppVersion, string PublicKey, IPAddress Address, int UpdatePort, List<PeerDisplay> Displays, List<PeerControl> Controls, List<PeerTablet> Tablets, List<string> Missing, bool Online);

/// <summary>
/// Finds the other computers that run MonitorSwitch in the local network, by UDP multicast. Nothing proves who sent a message, so
/// messages only tell: none of them can switch a display or change the program. Both need a pairing, see <see cref="PeerUpdate"/>.
/// </summary>
internal sealed class LanPeers : IDisposable
{
#if DEBUG
    // Never the one of the computers in use: they would take a debug build for an update. macOS can start it again without the variables.
    private const int UsualPort = 47999;
#else
    private const int UsualPort = 47823;
#endif
    /// <summary>MONITORSWITCH_PORT keeps tests apart from the computers in use.</summary>
    public static readonly int Port = int.TryParse(Environment.GetEnvironmentVariable("MONITORSWITCH_PORT"), out int port) ? port : UsualPort;
    private const int MaxPeers = 32, MaxDisplays = 16;
    private static readonly IPAddress Group = IPAddress.Parse("239.255.77.83");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10), Lifetime = TimeSpan.FromSeconds(35);

    private readonly Func<PeerMessage> describe;
    private readonly Action changed;
    private readonly string ownId;
    private readonly Socket socket;
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, (PeerMessage Message, IPAddress Address, DateTime Seen)> peers = new();
    private readonly SemaphoreSlim wake = new(0);
    private volatile byte[] announcement = Array.Empty<byte>(), reply = Array.Empty<byte>();
    private string lastOnline = "";

    /// <param name="describe">What to say about this computer; called by <see cref="Update"/>.</param>
    /// <param name="changed">A computer came, went or changed. Called on any thread.</param>
    public LanPeers(string ownId, Func<PeerMessage> describe, Action changed)
    {
        (this.ownId, this.describe, this.changed) = (ownId, describe, changed);
        socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1); // this network only
            socket.Bind(new IPEndPoint(IPAddress.Any, Port));
        }
        catch { socket.Dispose(); throw; }
        Update();
        _ = Task.Run(ReceiveAsync);
        _ = Task.Run(AnnounceAsync);
    }

    public List<Peer> Peers
    {
        get
        {
            lock (peers)
                return peers.Values.Select(peer => From(peer.Message, peer.Address, DateTime.UtcNow - peer.Seen < Lifetime))
                    .OrderBy(peer => peer.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private static Peer From(PeerMessage message, IPAddress address, bool online) => new(message.Id, message.Name, message.System, message.Form, Version.Parse(message.AppVersion), message.PublicKey, address, message.UpdatePort, message.Displays, message.Controls!, message.Tablets!, message.Missing!, online);

    /// <summary>Waits for the announcement of one of these computers, without saying anything in the network.</summary>
    public static async Task<Peer> ListenForAsync(string name, IReadOnlyCollection<string> ids, CancellationToken stop)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Bind(new IPEndPoint(IPAddress.Any, Port));
        foreach (var address in LocalAddresses())
            try { socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, address)); }
            catch (SocketException) { /* a member already */ }
        var buffer = new byte[8192];
        while (true)
        {
            var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), stop);
            if (Read(buffer.AsSpan(0, received.ReceivedBytes)) is { } message && ids.Contains(message.Id) && message.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return From(message, ((IPEndPoint)received.RemoteEndPoint).Address, true);
        }
    }

    /// <summary>Takes over what this computer has found out about its displays; the next announcement says it.</summary>
    /// <param name="now">Announce it at once.</param>
    public void Update(bool now = false)
    {
        var message = describe();
        (announcement, reply) = (JsonSerializer.SerializeToUtf8Bytes(message), JsonSerializer.SerializeToUtf8Bytes(message with { Reply = true }));
        if (now) wake.Release();
    }

    private async Task AnnounceAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            // Every network card: the default one can be that of a virtual machine or a VPN.
            foreach (var address in LocalAddresses())
            {
                try { socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, address)); }
                catch (SocketException) { /* a member already */ }
                catch (ObjectDisposedException) { return; }
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                    socket.SendTo(announcement, new IPEndPoint(Group, Port));
                }
                catch (SocketException) { /* this card has no network now */ }
                catch (ObjectDisposedException) { return; }
            }
            NotifyWhenOnlineChanged();
            try { await wake.WaitAsync(Interval, stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReceiveAsync()
    {
        var buffer = new byte[8192];
        while (!stop.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try { received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), stop.Token); }
            catch (SocketException) { continue; } // e.g. an answer to a computer that is gone
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException) { return; }
            if (Read(buffer.AsSpan(0, received.ReceivedBytes)) is not { } message || message.Id == ownId) continue;
            bool isNew;
            lock (peers)
            {
                bool known = peers.TryGetValue(message.Id, out var old);
                if (!known && peers.Count >= MaxPeers) continue;
                isNew = !known || !Same(old.Message, message);
                peers[message.Id] = (message, ((IPEndPoint)received.RemoteEndPoint).Address, DateTime.UtcNow);
            }
            if (isNew) changed(); else NotifyWhenOnlineChanged();
            // An answer straight to the sender also passes a firewall that lets no announcement in.
            if (!message.Reply)
                try { socket.SendTo(reply, received.RemoteEndPoint); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { return; }
        }
    }

    private void NotifyWhenOnlineChanged()
    {
        string online = string.Join(",", Peers.Where(peer => peer.Online).Select(peer => peer.Id));
        if (Interlocked.Exchange(ref lastOnline, online) != online) changed();
    }

    private static bool Same(PeerMessage a, PeerMessage b) => a.Name == b.Name && a.System == b.System && a.Form == b.Form && a.AppVersion == b.AppVersion && a.PublicKey == b.PublicKey && a.UpdatePort == b.UpdatePort && a.Displays.SequenceEqual(b.Displays)
        && JsonSerializer.Serialize(a.Controls) == JsonSerializer.Serialize(b.Controls) && a.Tablets!.SequenceEqual(b.Tablets!) && a.Missing!.SequenceEqual(b.Missing!);

    // Anybody in the network can send here, so nothing is taken as it comes.
    private static PeerMessage? Read(ReadOnlySpan<byte> data)
    {
        PeerMessage? message;
        try { message = JsonSerializer.Deserialize<PeerMessage>(data); }
        catch (JsonException) { return null; }
        if (message is not { App: "MonitorSwitch", Version: 1, Displays: not null } || !Guid.TryParse(message.Id, out _)
            || message.PublicKey is not { Length: > 0 and < 300 } || message.UpdatePort is < 1 or > 65535) return null;
        string name = Text(message.Name, 40);
        if (name.Length == 0) return null;
        return message with
        {
            Name = name,
            System = message.System is "Windows" or "macOS" or "Linux" ? message.System : DeviceType.Unknown,
            AppVersion = Version.TryParse(message.AppVersion, out var version) ? version.ToString() : "0.0",
            Form = message.Form is DeviceArt.Laptop or DeviceArt.Mini or DeviceArt.Tower or DeviceArt.AllInOne ? message.Form : "",
            Displays = message.Displays.Where(display => display is { Key.Length: > 0, Input: > 0 and < 256 }).Take(MaxDisplays)
                .Select(display => display with { Key = Text(display.Key, 40), Serial = Text(display.Serial, 40), Evidence = display.Evidence is "edid" or "cable" or "current" or "saved" ? display.Evidence : "unknown" }).ToList(),
            // Versions before 1.3 do not say it.
            Controls = (message.Controls ?? []).Where(control => control is { Key.Length: > 0, Current: > 0 and < 256 }).Take(MaxDisplays)
                .Select(control => control with { Key = Text(control.Key, 40), Serial = Text(control.Serial, 40), Name = Text(control.Name, 40), Maker = Text(control.Maker, 40), Inputs = control.Inputs?.Where(input => input is > 0 and < 256).Distinct().Take(MaxDisplays).ToList() }).ToList(),
            // Versions before 1.4 do not say it.
            Tablets = (message.Tablets ?? []).Where(tablet => tablet is { Id.Length: > 0, Width: >= 0 and <= 8192, Height: >= 0 and <= 8192 }).Take(MaxDisplays)
                .Select(tablet => tablet with { Id = Text(tablet.Id, 80), Name = Text(tablet.Name, 40) }).ToList(),
            // Versions before 1.4.4 do not say it.
            Missing = (message.Missing ?? []).Where(Permission.IsKnown).Distinct().ToList(),
        };
    }

    private static string Text(string? text, int length)
    {
        string clean = new((text ?? "").Where(c => !char.IsControl(c)).Take(length).ToArray());
        return clean.Trim();
    }

    private static List<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(card => card.OperationalStatus == OperationalStatus.Up && card.SupportsMulticast && card.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(card => card.GetIPProperties().UnicastAddresses)
                .Select(address => address.Address).Where(address => address.AddressFamily == AddressFamily.InterNetwork).ToList();
        }
        catch (NetworkInformationException) { return new List<IPAddress>(); }
    }

    public void Dispose()
    {
        stop.Cancel();
        socket.Dispose();
    }
}
