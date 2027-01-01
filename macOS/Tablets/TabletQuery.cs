using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MonitorSwitch.Mac;

/// <summary>
/// Finds the tablets where the system has no Bonjour service for programs, as on Windows: asks the network itself, by multicast DNS.
/// The questions come from a port of its own, so each tablet answers straight to it and port 5353 stays with the system.
/// </summary>
internal sealed class TabletQuery : ITabletFinder
{
    private const string Service = "_opensidecar._tcp.local";
    private const ushort TypeA = 1, TypePtr = 12, TypeTxt = 16, TypeSrv = 33;
    private static readonly IPEndPoint Everyone = new(IPAddress.Parse("224.0.0.251"), 5353);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5), Forget = TimeSpan.FromSeconds(45);

    private sealed class Entry
    {
        public string? Host, Id;
        public int Port;
        public IPAddress Sender = IPAddress.None;
        public long Heard;
    }

    private readonly Action changed;
    private readonly CancellationTokenSource stop = new();
    // Only the loop below uses these two.
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IPAddress> addresses = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyList<Tablet> tablets = TestTablet.Listed;

    /// <param name="changed">A tablet came, went or changed. Called on any thread.</param>
    public TabletQuery(Action changed)
    {
        this.changed = changed;
        if (TestTablet.Listed.Count == 0) _ = Task.Run(RunAsync); // a test wants no other
    }

    public IReadOnlyList<Tablet> Tablets => tablets;
    public bool IsRefused => false;

    private async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try { await AskAsync(); }
            catch (OperationCanceledException) { return; }
            // A network that is just gone or changing: the next round makes new sockets.
            catch (Exception exception) when (exception is SocketException or NetworkInformationException) { System.Diagnostics.Trace.WriteLine("MonitorSwitch tablets: " + exception.Message); }
            Tell();
            try { await Task.Delay(Pause, stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    // One round: asks on every network, then listens for two seconds.
    private async Task AskAsync()
    {
        byte[] question = Question(entries.Where(entry => entry.Value.Host == null || entry.Value.Id == null).Select(entry => entry.Key));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        await Task.WhenAll(OwnAddresses().Select(own => AskFromAsync(own, question, limit.Token)).ToList());
        stop.Token.ThrowIfCancellationRequested();
    }

    private async Task AskFromAsync(IPAddress own, byte[] question, CancellationToken limit)
    {
        try
        {
            using var socket = new UdpClient(new IPEndPoint(own, 0));
            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, own.GetAddressBytes());
            await socket.SendAsync(question, Everyone, limit);
            while (true)
            {
                var answer = await socket.ReceiveAsync(limit);
                lock (entries) Read(answer.Buffer, answer.RemoteEndPoint.Address);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException exception) { System.Diagnostics.Trace.WriteLine($"MonitorSwitch tablets {own}: {exception.Message}"); }
    }

    private static IEnumerable<IPAddress> OwnAddresses() =>
        from network in NetworkInterface.GetAllNetworkInterfaces()
        where network.OperationalStatus == OperationalStatus.Up && network.SupportsMulticast && network.NetworkInterfaceType != NetworkInterfaceType.Loopback
        from address in network.GetIPProperties().UnicastAddresses
        where address.Address.AddressFamily == AddressFamily.InterNetwork
        select address.Address;

    private void Tell()
    {
        foreach (string old in entries.Where(entry => Environment.TickCount64 - entry.Value.Heard > Forget.TotalMilliseconds).Select(entry => entry.Key).ToList()) entries.Remove(old);
        var now = entries.Where(entry => entry.Value.Host != null)
            .Select(entry => new Tablet(entry.Value.Id ?? entry.Value.Host!, entry.Key, (addresses.GetValueOrDefault(entry.Value.Host!) ?? entry.Value.Sender).ToString(), entry.Value.Port))
            .DistinctBy(tablet => tablet.Id).OrderBy(tablet => tablet.Name, StringComparer.CurrentCulture).ToList();
        if (stop.IsCancellationRequested || now.SequenceEqual(tablets)) return;
        tablets = now;
        changed();
    }

    // Asks who offers the service, and for the details of those that did not tell them.
    private static byte[] Question(IEnumerable<string> incomplete)
    {
        var questions = new List<(string[] Labels, ushort Type)> { (Service.Split('.'), TypePtr) };
        foreach (string name in incomplete) foreach (ushort type in new[] { TypeSrv, TypeTxt }) questions.Add(([name, .. Service.Split('.')], type));
        var data = new MemoryStream();
        void Number(int value) { data.WriteByte((byte)(value >> 8)); data.WriteByte((byte)value); }
        Number(Random.Shared.Next(1, 65536)); Number(0); Number(questions.Count); Number(0); Number(0); Number(0);
        foreach (var (labels, type) in questions)
        {
            foreach (string label in labels) { byte[] text = Encoding.UTF8.GetBytes(label); data.WriteByte((byte)text.Length); data.Write(text); }
            data.WriteByte(0);
            Number(type);
            Number(0x8001); // the internet class, to be answered to this port only
        }
        return data.ToArray();
    }

    // Anybody in the network can send this, so a damaged one is dropped.
    private void Read(byte[] data, IPAddress sender)
    {
        try
        {
            if (data.Length < 12 || (data[2] & 0x80) == 0) return;
            int Number(int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            int place = 12;
            for (int i = Number(4); i > 0; i--) { Name(data, ref place); place += 4; }
            for (int i = Number(6) + Number(8) + Number(10); i > 0; i--)
            {
                var name = Name(data, ref place);
                int type = Number(place), length = Number(place + 8), start = place + 10;
                place = start + length;
                if (place > data.Length) return;
                if (type == TypePtr && IsService(name))
                {
                    int at = start;
                    if (Name(data, ref at) is { Count: > 1 } offered && IsService(offered[1..])) EntryOf(offered[0], sender);
                }
                else if (type == TypeSrv && length > 6 && name.Count > 1 && IsService(name[1..]))
                {
                    int at = start + 6;
                    var entry = EntryOf(name[0], sender);
                    (entry.Port, entry.Host) = (Number(start + 4), string.Join('.', Name(data, ref at)));
                }
                else if (type == TypeTxt && name.Count > 1 && IsService(name[1..])) EntryOf(name[0], sender).Id = TabletFinder.TextValue(data.AsSpan(start, length), "id") ?? EntryOf(name[0], sender).Id;
                else if (type == TypeA && length == 4)
                {
                    // One of the kind 169.254 works on a cable between the two only, so it does not replace another.
                    string host = string.Join('.', name);
                    if (data[start] != 169 || data[start + 1] != 254 || !addresses.ContainsKey(host)) addresses[host] = new IPAddress(data.AsSpan(start, 4));
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or InvalidDataException) { }
    }

    private Entry EntryOf(string name, IPAddress sender)
    {
        if (!entries.TryGetValue(name, out var entry)) entries[name] = entry = new Entry();
        (entry.Sender, entry.Heard) = (sender, Environment.TickCount64);
        return entry;
    }

    private static bool IsService(List<string> labels) => string.Join('.', labels).Equals(Service, StringComparison.OrdinalIgnoreCase);

    // The end of a name can be a pointer to an earlier one.
    private static List<string> Name(byte[] data, ref int place)
    {
        var labels = new List<string>();
        int at = place, jumps = 0;
        while (true)
        {
            int length = data[at++];
            if (length >= 0xC0)
            {
                if (++jumps > 20) throw new InvalidDataException();
                int target = (length & 0x3F) << 8 | data[at++];
                if (jumps == 1) place = at;
                at = target;
                continue;
            }
            if (length == 0) break;
            labels.Add(Encoding.UTF8.GetString(data, at, length));
            at += length;
        }
        if (jumps == 0) place = at;
        return labels;
    }

    public void Dispose() => stop.Cancel();
}
