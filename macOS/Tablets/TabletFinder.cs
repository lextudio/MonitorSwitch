using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitorSwitch.Mac;

/// <summary>A tablet that offers its screen. <see cref="Id"/> stays the same when its user renames it.</summary>
internal sealed record Tablet(string Id, string Name, string Host, int Port);

/// <summary>Finds the tablets in the network.</summary>
internal interface ITabletFinder : IDisposable
{
    IReadOnlyList<Tablet> Tablets { get; }
    /// <summary>The system does not let this program into the local network.</summary>
    bool IsRefused { get; }
}

/// <summary>Finds the tablets in the network, by the Bonjour service of the macOS system. Their app speaks the OpenDisplay protocol.</summary>
internal sealed unsafe class TabletFinder : ITabletFinder
{
    private const string Service = "_opensidecar._tcp";
    private const uint Added = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollItem { public int File; public short Events, Results; }

    [DllImport("libSystem")] private static extern int DNSServiceBrowse(out IntPtr service, uint flags, uint network, [MarshalAs(UnmanagedType.LPUTF8Str)] string type, IntPtr domain, delegate* unmanaged<IntPtr, uint, uint, int, byte*, byte*, byte*, IntPtr, void> found, IntPtr context);
    [DllImport("libSystem")] private static extern int DNSServiceResolve(out IntPtr service, uint flags, uint network, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string type, [MarshalAs(UnmanagedType.LPUTF8Str)] string domain, delegate* unmanaged<IntPtr, uint, uint, int, byte*, byte*, ushort, ushort, byte*, IntPtr, void> resolved, IntPtr context);
    [DllImport("libSystem")] private static extern int DNSServiceRefSockFD(IntPtr service);
    [DllImport("libSystem")] private static extern int DNSServiceProcessResult(IntPtr service);
    [DllImport("libSystem")] private static extern void DNSServiceRefDeallocate(IntPtr service);
    [DllImport("libSystem")] private static extern int poll(PollItem* items, uint count, int milliseconds);

    private readonly Action changed;
    private readonly GCHandle self;
    private readonly Thread thread;
    private volatile bool stopped, refused;
    // Only the thread below uses these two: the system calls back on it.
    private readonly Dictionary<string, (HashSet<uint> Networks, string Domain)> names = new();
    private readonly Dictionary<string, Tablet> known = new();
    private Tablet? answer;
    private volatile IReadOnlyList<Tablet> tablets;

    /// <param name="changed">A tablet came, went or changed. Called on any thread.</param>
    public TabletFinder(Action changed)
    {
        this.changed = changed;
        tablets = TestTablet.Listed;
        self = GCHandle.Alloc(this);
        thread = new Thread(Run) { IsBackground = true, Name = "Tablets" };
        thread.Start();
    }

    public IReadOnlyList<Tablet> Tablets => tablets;
    /// <summary>macOS does not let this program into the local network.</summary>
    public bool IsRefused => refused;

    private void Run()
    {
        try
        {
            if (TestTablet.Listed.Count > 0) return; // a test wants no other
            if (DNSServiceBrowse(out IntPtr browser, 0, 0, Service, IntPtr.Zero, &Found, GCHandle.ToIntPtr(self)) != 0) return;
            try
            {
                while (!stopped)
                {
                    if (!Wait(browser, 1000)) continue;
                    if (DNSServiceProcessResult(browser) != 0) return;
                    if (!stopped) Resolve();
                }
            }
            finally { DNSServiceRefDeallocate(browser); }
        }
        finally { self.Free(); }
    }

    private void Resolve()
    {
        foreach (string gone in known.Keys.Where(name => !names.ContainsKey(name)).ToList()) known.Remove(gone);
        foreach (var (name, (networks, domain)) in names)
        {
            if (known.ContainsKey(name)) continue;
            answer = null;
            if (DNSServiceResolve(out IntPtr resolver, 0, networks.First(), name, Service, domain, &Resolved, GCHandle.ToIntPtr(self)) != 0) continue;
            try { if (Wait(resolver, 3000)) DNSServiceProcessResult(resolver); }
            finally { DNSServiceRefDeallocate(resolver); }
            if (answer != null) known[name] = answer with { Name = name };
        }
        var now = known.Values.DistinctBy(tablet => tablet.Id).OrderBy(tablet => tablet.Name, StringComparer.CurrentCulture).ToList();
        if (now.SequenceEqual(tablets)) return;
        tablets = now;
        changed();
    }

    private static bool Wait(IntPtr service, int milliseconds)
    {
        const short readable = 1;
        var item = new PollItem { File = DNSServiceRefSockFD(service), Events = readable };
        return poll(&item, 1, milliseconds) > 0;
    }

    [UnmanagedCallersOnly]
    private static void Found(IntPtr service, uint flags, uint network, int error, byte* name, byte* type, byte* domain, IntPtr context)
    {
        const int policyDenied = -65570;
        if (GCHandle.FromIntPtr(context).Target is not TabletFinder finder) return;
        finder.refused = error == policyDenied;
        if (error != 0) return;
        string key = Marshal.PtrToStringUTF8((IntPtr)name) ?? "";
        if ((flags & Added) != 0)
        {
            if (!finder.names.TryGetValue(key, out var entry)) finder.names[key] = entry = (new(), Marshal.PtrToStringUTF8((IntPtr)domain) ?? "local.");
            entry.Networks.Add(network);
        }
        else if (finder.names.TryGetValue(key, out var entry) && entry.Networks.Remove(network) && entry.Networks.Count == 0) finder.names.Remove(key);
    }

    [UnmanagedCallersOnly]
    private static void Resolved(IntPtr service, uint flags, uint network, int error, byte* fullName, byte* host, ushort port, ushort length, byte* text, IntPtr context)
    {
        if (error != 0 || GCHandle.FromIntPtr(context).Target is not TabletFinder finder) return;
        string target = Marshal.PtrToStringUTF8((IntPtr)host) ?? "";
        string id = TextValue(new ReadOnlySpan<byte>(text, length), "id") ?? target;
        finder.answer = new Tablet(id, "", target.TrimEnd('.'), (ushort)IPAddress.NetworkToHostOrder((short)port));
    }

    // Each entry is its length in one byte, then key=value.
    internal static string? TextValue(ReadOnlySpan<byte> record, string key)
    {
        while (record.Length > 0 && record[0] < record.Length)
        {
            string entry = Encoding.UTF8.GetString(record.Slice(1, record[0]));
            if (entry.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) return entry[(key.Length + 1)..];
            record = record[(1 + record[0])..];
        }
        return null;
    }

    public void Dispose() => stopped = true;
}
