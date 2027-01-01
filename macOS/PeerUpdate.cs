using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MonitorSwitch.Mac;

/// <summary>The key of this computer. Others take its program only after the user has typed the code of this key there once.</summary>
internal sealed class Identity
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string PublicKey { get; }

    /// <param name="saved">What <see cref="Export"/> gave before; null makes a new key.</param>
    public Identity(string? saved)
    {
        if (saved != null) key.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
        PublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public string Export() => Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    public byte[] Sign(byte[] data) => key.SignData(data, HashAlgorithmName.SHA256);

    public static bool Verify(string publicKey, byte[] data, byte[] signature)
    {
        try
        {
            using var other = ECDsa.Create();
            other.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return other.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException) { return false; }
    }

    /// <summary>Twelve digits to compare. They are slow to compute, so nobody can search for another key with the same ones.</summary>
    public static string Code(string publicKey)
    {
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(publicKey), "MonitorSwitch pairing"u8, 200_000, HashAlgorithmName.SHA256, 8);
        string digits = (BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000_000_000).ToString("D12");
        return $"{digits[..4]} {digits[4..8]} {digits[8..]}";
    }
}

/// <summary>
/// Hands the program from one computer to another. The sender signs a list of its files with their hashes; the receiver checks it
/// with the key of the pairing and asks only for the files it does not have. The program is the same for every system, except for
/// the small starter, which each computer keeps.
/// </summary>
internal sealed class PeerUpdate : IDisposable
{
    private sealed record Hello(string App, string Role, string Id);
    private sealed record Manifest(string App, string Version, Dictionary<string, string> Files);

    private const int Port = 47823, MaxFrame = 4 << 20;
    private const long MaxFile = 300L << 20;
    private const string Program = "MonitorSwitch.Mac.dll";
    public static readonly Version ThisVersion = Normal(typeof(PeerUpdate).Assembly.GetName().Version!);
    private static readonly string Folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    private static readonly string Previous = Path.Combine(Folder, ".previous");

    private readonly string id;
    private readonly Identity identity;
    private readonly Func<string, string?> trustedKey;
    private readonly Action<string, Version> received;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim receiving = new(1, 1), sending = new(2, 2);

    public int ListenPort => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <param name="trustedKey">The key of a paired computer by its id; null for any other.</param>
    /// <param name="received">A complete, checked update lies in the given folder. Called on any thread.</param>
    public PeerUpdate(string id, Identity identity, Func<string, string?> trustedKey, Action<string, Version> received)
    {
        (this.id, this.identity, this.trustedKey, this.received) = (id, identity, trustedKey, received);
        listener = new TcpListener(IPAddress.Any, Port);
        try { listener.Start(4); }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Any, 0);
            listener.Start(4);
        }
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>Asks a paired computer for its newer program.</summary>
    public Task FetchAsync(Peer peer) => ConnectAsync(peer, "want", stream => ReceiveAsync(stream, peer.Id));

    /// <summary>Offers this program to a computer with an older one, whose own question may not get through a firewall.</summary>
    public Task OfferAsync(Peer peer) => ConnectAsync(peer, "offer", SendAsync);

    private async Task ConnectAsync(Peer peer, string role, Func<Stream, Task> talk)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = new TcpClient();
        await client.ConnectAsync(peer.Address, peer.UpdatePort, limit.Token);
        var stream = client.GetStream();
        await WriteFrameAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new Hello("MonitorSwitch", role, id)));
        await talk(stream);
    }

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop.Token); }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (stop.IsCancellationRequested) return; continue; }
            _ = Task.Run(async () =>
            {
                using (client)
                    try
                    {
                        var stream = client.GetStream();
                        var hello = JsonSerializer.Deserialize<Hello>(await ReadFrameAsync(stream));
                        if (hello is { App: "MonitorSwitch", Role: "want" }) await SendAsync(stream);
                        else if (hello is { App: "MonitorSwitch", Role: "offer", Id: not null }) await ReceiveAsync(stream, hello.Id);
                    }
                    catch (Exception exception) { Trace.WriteLine("MonitorSwitch update: " + exception.Message); }
            });
        }
    }

    private async Task SendAsync(Stream stream)
    {
        if (!await sending.WaitAsync(0)) return;
        try
        {
            var files = await Task.Run(() => Hashes(Folder));
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new Manifest("MonitorSwitch", ThisVersion.ToString(), files));
            await WriteFrameAsync(stream, manifest);
            await WriteFrameAsync(stream, identity.Sign(manifest));
            foreach (string name in JsonSerializer.Deserialize<List<string>>(await ReadFrameAsync(stream)) ?? new())
            {
                if (!files.ContainsKey(name)) return;
                using var file = File.OpenRead(Path.Combine(Folder, name));
                var length = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(length, file.Length);
                await stream.WriteAsync(length, stop.Token);
                await file.CopyToAsync(stream, stop.Token);
            }
            // The other side closes when it has everything.
            await stream.ReadAtLeastAsync(new byte[1], 1, false, stop.Token);
        }
        finally { sending.Release(); }
    }

    private async Task ReceiveAsync(Stream stream, string from)
    {
        if (trustedKey(from) is not { } key || !await receiving.WaitAsync(0)) return;
        try
        {
            byte[] data = await ReadFrameAsync(stream), signature = await ReadFrameAsync(stream);
            if (!Identity.Verify(key, data, signature)) throw new InvalidDataException("签名不对，没有更新。");
            var manifest = JsonSerializer.Deserialize<Manifest>(data);
            if (manifest is not { App: "MonitorSwitch", Files: not null } || !Version.TryParse(manifest.Version, out var version) || version <= ThisVersion) return;
            if (manifest.Files.Keys.Any(name => !IsSafe(name))) throw new InvalidDataException("更新包里的文件名不对，没有更新。");

            var own = await Task.Run(() => Hashes(Folder));
            var needed = manifest.Files.Where(file => !own.TryGetValue(file.Key, out string? hash) || hash != file.Value).Select(file => file.Key).ToList();
            string target = Path.Combine(Settings.Folder, "update");
            if (Directory.Exists(target)) Directory.Delete(target, true);
            await WriteFrameAsync(stream, JsonSerializer.SerializeToUtf8Bytes(needed));
            foreach (string name in needed)
            {
                string path = Path.Combine(target, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                long left = BinaryPrimitives.ReadInt64BigEndian(await ReadAsync(stream, 8));
                if (left is < 0 or > MaxFile) throw new InvalidDataException("更新包里的文件太大，没有更新。");
                using (var file = File.Create(path))
                    while (left > 0)
                    {
                        byte[] part = await ReadAsync(stream, (int)Math.Min(left, 1 << 20));
                        await file.WriteAsync(part, stop.Token);
                        left -= part.Length;
                    }
                if (Hash(path) != manifest.Files[name]) throw new InvalidDataException($"{name} 传输出错，没有更新。");
            }
            // Otherwise this program would ask for the same update for ever.
            string program = Path.Combine(target, Program);
            if (!File.Exists(program) || Normal(AssemblyName.GetAssemblyName(program).Version!) != version) throw new InvalidDataException("更新包的版本号不对，没有更新。");
            received(target, version);
        }
        finally { receiving.Release(); }
    }

    /// <summary>
    /// Puts the files of an update in place and starts the new program. A file in use can be moved away on every system, so this
    /// needs no helper. True when the new program runs and this one should end; otherwise all is as before.
    /// </summary>
    public static async Task<bool> InstallAsync(string update, bool minimized)
    {
        var placed = new List<string>();
        void TakeBack()
        {
            foreach (string name in placed)
            {
                string file = Path.Combine(Folder, name), old = Path.Combine(Previous, name);
                if (File.Exists(file)) File.Delete(file);
                if (File.Exists(old)) File.Move(old, file);
            }
        }

        string ready = Path.Combine(Settings.Folder, "update-ready");
        Process? started = null;
        try
        {
            File.Delete(ready);
            RemovePrevious();
            foreach (string source in Directory.GetFiles(update, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(update, source), file = Path.Combine(Folder, name), old = Path.Combine(Previous, name);
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                placed.Add(name);
                if (File.Exists(file)) File.Move(file, old);
                File.Copy(source, file);
            }
            string host = Environment.ProcessPath!;
            var start = new ProcessStartInfo(host) { UseShellExecute = false, WorkingDirectory = Folder };
            if (Path.GetFileNameWithoutExtension(host) == "dotnet") start.ArgumentList.Add(Path.Combine(Folder, Program));
            start.ArgumentList.Add("--updated");
            if (minimized) start.ArgumentList.Add("--minimized");
            started = Process.Start(start)!;
            for (int i = 0; i < 120 && !started.HasExited; i++)
            {
                if (File.Exists(ready)) { File.Delete(ready); return true; }
                await Task.Delay(500);
            }
            if (!started.HasExited) { started.Kill(true); await started.WaitForExitAsync(); }
            throw new InvalidOperationException("新版没能启动");
        }
        catch (Exception)
        {
            TakeBack();
            throw;
        }
        finally { started?.Dispose(); }
    }

    /// <summary>Called once the window works: tells the old program, which waits for it, that it can go.</summary>
    public static void ReportStarted()
    {
        if (Environment.GetCommandLineArgs().Contains("--updated")) File.WriteAllText(Path.Combine(Settings.Folder, "update-ready"), "");
    }

    /// <summary>Deletes the files of the version before, when nothing uses them any more.</summary>
    public static void RemovePrevious()
    {
        if (Directory.Exists(Previous)) Directory.Delete(Previous, true);
    }

    private static Version Normal(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    private static Dictionary<string, string> Hashes(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/')).Where(IsProgramFile).ToDictionary(name => name, name => Hash(Path.Combine(folder, name)));

    // Files without an ending and .exe files in the folder itself are starters for one system.
    private static bool IsProgramFile(string name) => IsSafe(name) && !name.EndsWith(".pdb") && !name.EndsWith(".dev.json")
        && (name.Contains('/') || (Path.HasExtension(name) && !name.EndsWith(".exe") && !IsStarter(name)));
    private static bool IsStarter(string name) => name is "MonitorSwitch.Mac";
    private static bool IsSafe(string name) => name.Length is > 0 and < 250 && name.IndexOfAny(['\\', ':', '\0']) < 0 && !name.StartsWith('/')
        && name.Split('/').All(part => part.Length > 0 && part is not ("." or "..") && part != ".previous");

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private async Task WriteFrameAsync(Stream stream, byte[] data)
    {
        var frame = new byte[4 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, data.Length);
        data.CopyTo(frame, 4);
        await stream.WriteAsync(frame, stop.Token);
    }

    private async Task<byte[]> ReadFrameAsync(Stream stream)
    {
        int length = BinaryPrimitives.ReadInt32BigEndian(await ReadAsync(stream, 4));
        return length is >= 0 and <= MaxFrame ? await ReadAsync(stream, length) : throw new InvalidDataException("数据格式不对。");
    }

    private async Task<byte[]> ReadAsync(Stream stream, int length)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, limit.Token);
        return data;
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }
}
