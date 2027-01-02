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

/// <summary>The key of this computer. Others take its program only after a pairing.</summary>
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
}

/// <param name="Sent">The display has got the command.</param>
/// <param name="Problem">What went wrong, for the user; empty when the display shows the input.</param>
internal sealed record SwitchResult(bool Sent, Said Problem);

/// <summary>
/// Hands the program from one computer to another. The sender signs a list of its files with their hashes; the receiver checks it
/// with the key of the pairing and asks only for the files it does not have. The program is the same for every system, except for
/// the small starter, which each computer keeps. Paired computers also ask each other here to switch a display.
/// </summary>
internal sealed class PeerUpdate : IDisposable
{
    private sealed record Hello(string App, string Role, string Id);
    private sealed record PairOffer(string Id, string PublicKey, string Nonce);
    private const string MacStarter = "MonitorSwitch.app";
    private sealed record PairProof(string PublicKey, string Proof);
    private sealed record Friends(string App, string For, Dictionary<string, string> Trusted);
    // The language is the one of who asks, for the answer. It is missing before 1.6.0.
    private sealed record SwitchRequest(string App, string For, string Nonce, string Key, string Serial, int Input, string? Language = null);
    private sealed record TabletRequest(string App, string For, string Nonce, string Action, string Tablet, string To, string? Language = null);
    private sealed record SwitchAnswer(string App, string For, string Nonce, bool Sent, string Problem);
    private sealed record Manifest(string App, string Version, Dictionary<string, string> Files);

    private const int MaxFrame = 4 << 20;
    private const long MaxFile = 300L << 20;
    private const string Program = "MonitorSwitch.Mac.dll";
    public static readonly Version ThisVersion = Normal(typeof(PeerUpdate).Assembly.GetName().Version!);
    private static readonly string Folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    // Where the application of the disk image keeps the program, see Starter/main.c. It is the starter there itself.
    private static readonly bool IsInstalled = OperatingSystem.IsMacOS() && Folder == Path.Combine(Path.GetFullPath(Settings.Folder), "program");
    /// <summary>The Mac application that the permissions belong to, or null. It says itself where it is since 1.4.5.</summary>
    public static readonly string? Application = new[] { Environment.GetEnvironmentVariable("MONITORSWITCH_APP"), Path.Combine(Folder, MacStarter) }.FirstOrDefault(Directory.Exists);
    /// <summary>Whether that application started this program. Otherwise macOS gives the permissions to another one, such as the terminal.</summary>
    public static readonly bool IsInApplication = Environment.GetEnvironmentVariable("MONITORSWITCH_APP") != null;
    private static readonly string Previous = Path.Combine(Folder, ".previous");

    private readonly string id;
    private readonly Identity identity;
    private readonly Func<Dictionary<string, string>> trusted;
    private readonly Action<string, string> paired;
    private readonly Action<string, Dictionary<string, string>> vouched;
    private readonly Action<string, Version> received;
    private readonly Func<string, string, string, int, Task<SwitchResult>> switchInput;
    private readonly Func<string, string, string, string, Task<SwitchResult>> tablet;
    private readonly TcpListener? listener;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim receiving = new(1, 1), sending = new(2, 2), pairing = new(1, 1);

    /// <summary>What the user types on another computer to pair it with this one. A new one after every pairing.</summary>
    public string PairingCode { get; private set; } = NewCode();

    public int ListenPort => ((IPEndPoint)listener!.LocalEndpoint).Port;

    /// <param name="trusted">The keys of the paired computers by their ids.</param>
    /// <param name="paired">A computer, by id and key, has proved that its user knows the code. Called on any thread.</param>
    /// <param name="vouched">A paired computer names those it is paired with. Called on any thread.</param>
    /// <param name="received">A complete, checked update lies in the given folder. Called on any thread.</param>
    /// <param name="switchInput">A paired computer, by id, asks for an input of the display with this key and serial number. Called on any thread.</param>
    /// <param name="tablet">A paired computer, by id, asks this one to take or give a tablet, by id, and to whom. Called on any thread.</param>
    /// <param name="listens">False only asks others and answers nobody.</param>
    public PeerUpdate(string id, Identity identity, Func<Dictionary<string, string>> trusted, Action<string, string> paired, Action<string, Dictionary<string, string>> vouched, Action<string, Version> received, Func<string, string, string, int, Task<SwitchResult>> switchInput, Func<string, string, string, string, Task<SwitchResult>> tablet, bool listens = true)
    {
        (this.id, this.identity, this.trusted, this.paired, this.vouched, this.received, this.switchInput, this.tablet) = (id, identity, trusted, paired, vouched, received, switchInput, tablet);
        if (!listens) return;
        listener = new TcpListener(IPAddress.Any, LanPeers.Port);
        try { listener.Start(4); }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Any, 0);
            listener.Start(4);
        }
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>Whether an update is on its way to this computer. Another one is not taken meanwhile.</summary>
    public bool IsReceiving => receiving.CurrentCount == 0;

    /// <summary>Asks a paired computer for its newer program.</summary>
    public Task FetchAsync(Peer peer) => ConnectAsync(peer, "want", stream => ReceiveAsync(stream, peer.Id));

    /// <summary>Offers this program to a computer with an older one, whose own question may not get through a firewall.</summary>
    public Task OfferAsync(Peer peer) => ConnectAsync(peer, "offer", SendAsync);

    /// <summary>Pairs both computers with the code shown on the other one. False when the code is wrong.</summary>
    public async Task<bool> PairAsync(Peer peer, string code)
    {
        bool done = false;
        await ConnectAsync(peer, "pair", async stream =>
        {
            var offer = JsonSerializer.Deserialize<PairOffer>(await ReadFrameAsync(stream));
            if (offer is not { PublicKey: not null, Nonce.Length: 32 } || offer.Id != peer.Id) return;
            string about = About(id, identity.PublicKey, offer);
            byte[] secret = await Task.Run(() => Secret(code, offer.Nonce));
            await WriteFrameAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new PairProof(identity.PublicKey, Proof(secret, "asks", about))));
            // Only who knows the code can answer, so this also proves the key of the other computer.
            if (!Matches(Encoding.ASCII.GetString(await ReadFrameAsync(stream)), Proof(secret, "answers", about))) return;
            paired(offer.Id, offer.PublicKey);
            done = true;
        });
        return done;
    }

    private async Task AcceptPairingAsync(Stream stream, string from)
    {
        if (!Guid.TryParse(from, out _) || from == id || !await pairing.WaitAsync(0)) return;
        try
        {
            string code = PairingCode;
            var offer = new PairOffer(id, identity.PublicKey, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            await WriteFrameAsync(stream, JsonSerializer.SerializeToUtf8Bytes(offer));
            var proof = JsonSerializer.Deserialize<PairProof>(await ReadFrameAsync(stream));
            if (proof is not { PublicKey.Length: > 0 and < 300, Proof: not null }) return;
            string about = About(from, proof.PublicKey, offer);
            byte[] secret = Secret(code, offer.Nonce);
            if (!Matches(proof.Proof, Proof(secret, "asks", about)))
            {
                await Task.Delay(1000, stop.Token); // no quick guessing
                await WriteFrameAsync(stream, []);
                return;
            }
            PairingCode = NewCode();
            paired(from, proof.PublicKey);
            await WriteFrameAsync(stream, Encoding.ASCII.GetBytes(Proof(secret, "answers", about)));
        }
        finally { pairing.Release(); }
    }

    /// <summary>Tells a paired computer which others this one is paired with, and learns the same from it.</summary>
    public Task ExchangeFriendsAsync(Peer peer) => ConnectAsync(peer, "friends", stream => ShareFriendsAsync(stream, peer.Id));

    private async Task ShareFriendsAsync(Stream stream, string other)
    {
        var known = trusted();
        if (known.GetValueOrDefault(other) is not { } key) return;
        byte[] own = JsonSerializer.SerializeToUtf8Bytes(new Friends(FriendsApp, other, known));
        await WriteFrameAsync(stream, own);
        await WriteFrameAsync(stream, identity.Sign(own));
        byte[] data = await ReadFrameAsync(stream), signature = await ReadFrameAsync(stream);
        if (!Identity.Verify(key, data, signature)) return;
        if (JsonSerializer.Deserialize<Friends>(data) is { App: FriendsApp, Trusted: not null } friends && friends.For == id) vouched(other, friends.Trusted);
    }

    private const string FriendsApp = "MonitorSwitch friends"; // never the same as in a manifest: both are signed with one key

    /// <summary>Asks a paired computer to switch a display. Fails when it cannot be reached or does not prove who it is.</summary>
    public Task<SwitchResult> SwitchAsync(Peer peer, string key, string serial, int input)
        => AskAsync(peer, "switch", SwitchApp, nonce => JsonSerializer.SerializeToUtf8Bytes(new SwitchRequest(SwitchApp, peer.Id, nonce, key, serial, input, Texts.Language)));

    /// <summary>Asks a paired computer to do something with a tablet, see <see cref="TabletAction"/>. Fails like <see cref="SwitchAsync"/>.</summary>
    /// <param name="to">The id of the computer that gets it, for <see cref="TabletAction.Give"/>.</param>
    public Task<SwitchResult> TabletAsync(Peer peer, string action, string tablet, string to = "")
        => AskAsync(peer, "tablet", TabletApp, nonce => JsonSerializer.SerializeToUtf8Bytes(new TabletRequest(TabletApp, peer.Id, nonce, action, tablet, to, Texts.Language)));

    private async Task<SwitchResult> AskAsync(Peer peer, string role, string app, Func<string, byte[]> say)
    {
        SwitchResult? result = null;
        await ConnectAsync(peer, role, async stream =>
        {
            string nonce = Encoding.ASCII.GetString(await ReadFrameAsync(stream));
            if (nonce.Length != 32) return;
            byte[] request = say(nonce);
            await WriteFrameAsync(stream, request);
            await WriteFrameAsync(stream, identity.Sign(request));
            byte[] data = await ReadFrameAsync(stream), signature = await ReadFrameAsync(stream);
            if (trusted().GetValueOrDefault(peer.Id) is not { } other || !Identity.Verify(other, data, signature)) return;
            if (JsonSerializer.Deserialize<SwitchAnswer>(data) is { Problem: not null } answer && answer.App == app && answer.For == id && answer.Nonce == nonce) result = new SwitchResult(answer.Sent, answer.Problem);
        });
        return result ?? throw new Failure(Texts.Say("Peer.NotTrusted"));
    }

    private Task AcceptSwitchAsync(Stream stream, string from) => AnswerAsync(stream, from, SwitchApp, (data, nonce) =>
        JsonSerializer.Deserialize<SwitchRequest>(data) is { App: SwitchApp, Key.Length: > 0, Serial: not null, Input: > 0 and < 256 } request && request.For == id && request.Nonce == nonce
            ? (switchInput(from, request.Key, request.Serial, request.Input), request.Language) : null);

    private Task AcceptTabletAsync(Stream stream, string from) => AnswerAsync(stream, from, TabletApp, (data, nonce) =>
        JsonSerializer.Deserialize<TabletRequest>(data) is { App: TabletApp, Action: not null, Tablet.Length: > 0, To: not null } request && request.For == id && request.Nonce == nonce
            ? (tablet(from, request.Action, request.Tablet, request.To), request.Language) : null);

    private async Task AnswerAsync(Stream stream, string from, string app, Func<byte[], string, (Task<SwitchResult> Result, string? Language)?> act)
    {
        if (trusted().GetValueOrDefault(from) is not { } key) return;
        // Signed for this computer and with its own number, so a recorded request is worth nothing.
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await WriteFrameAsync(stream, Encoding.ASCII.GetBytes(nonce));
        byte[] data = await ReadFrameAsync(stream), signature = await ReadFrameAsync(stream);
        if (!Identity.Verify(key, data, signature) || act(data, nonce) is not { } acting) return;
        var result = await acting.Result;
        byte[] answer = JsonSerializer.SerializeToUtf8Bytes(new SwitchAnswer(app, from, nonce, result.Sent, result.Problem.In(Texts.CultureOf(acting.Language) ?? Texts.Culture)));
        await WriteFrameAsync(stream, answer);
        await WriteFrameAsync(stream, identity.Sign(answer));
    }

    private const string TabletApp = "MonitorSwitch tablet";
    private const string SwitchApp = "MonitorSwitch switch"; // its own too, see above

    private static string NewCode() => RandomNumberGenerator.GetInt32(1_000_000).ToString("D6") + RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
    // Slow on purpose: who listens in the network cannot try all codes.
    private static byte[] Secret(string code, string nonce) => Rfc2898DeriveBytes.Pbkdf2(code, Encoding.ASCII.GetBytes(nonce), 300_000, HashAlgorithmName.SHA256, 32);
    private static string About(string id, string key, PairOffer offer) => string.Join("\n", id, key, offer.Id, offer.PublicKey, offer.Nonce);
    private static string Proof(byte[] secret, string role, string about) => Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(role + "\n" + about)));
    private static bool Matches(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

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
            try { client = await listener!.AcceptTcpClientAsync(stop.Token); }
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
                        else if (hello is { App: "MonitorSwitch", Role: "pair", Id: not null }) await AcceptPairingAsync(stream, hello.Id);
                        else if (hello is { App: "MonitorSwitch", Role: "friends", Id: not null }) await ShareFriendsAsync(stream, hello.Id);
                        else if (hello is { App: "MonitorSwitch", Role: "switch", Id: not null }) await AcceptSwitchAsync(stream, hello.Id);
                        else if (hello is { App: "MonitorSwitch", Role: "tablet", Id: not null }) await AcceptTabletAsync(stream, hello.Id);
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

    // Deletes what is not one of the needed files, whole and of this version, and returns the names of the others.
    private static HashSet<string> KeepReceived(string folder, List<string> needed, Dictionary<string, string> hashes)
    {
        var kept = new HashSet<string>();
        if (!Directory.Exists(folder)) return kept;
        foreach (string path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (needed.Contains(name) && Hash(path) == hashes[name]) kept.Add(name);
            else File.Delete(path);
        }
        return kept;
    }

    private async Task ReceiveAsync(Stream stream, string from)
    {
        if (trusted().GetValueOrDefault(from) is not { } key || !await receiving.WaitAsync(0)) return;
        try
        {
            byte[] data = await ReadFrameAsync(stream), signature = await ReadFrameAsync(stream);
            if (!Identity.Verify(key, data, signature)) throw new Failure(Texts.Say("Update.BadSignature"));
            var manifest = JsonSerializer.Deserialize<Manifest>(data);
            if (manifest is not { App: "MonitorSwitch", Files: not null } || !Version.TryParse(manifest.Version, out var version) || version <= ThisVersion) return;
            if (manifest.Files.Keys.Any(name => !IsSafe(name))) throw new Failure(Texts.Say("Update.BadName"));

            var own = await Task.Run(() => Hashes(Folder));
            var needed = manifest.Files.Where(file => IsProgramFile(file.Key) && (!own.TryGetValue(file.Key, out string? hash) || hash != file.Value)).Select(file => file.Key).ToList();
            string target = Path.Combine(Settings.Folder, "update");
            // What an attempt before has brought whole stays, so that a slow network gets there in the end.
            var kept = await Task.Run(() => KeepReceived(target, needed, manifest.Files));
            needed.RemoveAll(kept.Contains);
            await WriteFrameAsync(stream, JsonSerializer.SerializeToUtf8Bytes(needed));
            foreach (string name in needed)
            {
                string path = Path.Combine(target, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                long left = BinaryPrimitives.ReadInt64BigEndian(await ReadAsync(stream, 8));
                if (left is < 0 or > MaxFile) throw new Failure(Texts.Say("Update.TooLarge"));
                using (var file = File.Create(path))
                    while (left > 0)
                    {
                        byte[] part = await ReadAsync(stream, (int)Math.Min(left, 1 << 16)); // each has 30 seconds
                        await file.WriteAsync(part, stop.Token);
                        left -= part.Length;
                    }
                if (Hash(path) != manifest.Files[name]) throw new Failure(Texts.Say("Update.Damaged", name));
            }
            // Otherwise this program would ask for the same update for ever.
            string program = Path.Combine(target, Program);
            if (!File.Exists(program) || Normal(AssemblyName.GetAssemblyName(program).Version!) != version) throw new Failure(Texts.Say("Update.BadVersion"));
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
            bool keepStarter = IsInstalled || await IsSignedAsync(Path.Combine(Folder, MacStarter)) && !await IsSignedAsync(Path.Combine(update, MacStarter));
            foreach (string source in Directory.GetFiles(update, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(update, source), file = Path.Combine(Folder, name), old = Path.Combine(Previous, name);
                if (keepStarter && name.StartsWith(MacStarter + "/")) continue;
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
            throw new Failure(Texts.Say("Update.NotStarted"));
        }
        catch (Exception)
        {
            TakeBack();
            throw;
        }
        finally { started?.Dispose(); }
    }

    /// <summary>
    /// Whether a Mac application is signed with a certificate from Apple. macOS gives its permissions to that signature, so an
    /// application without one, from a computer that has no certificate, must not take its place: the permissions would be lost.
    /// </summary>
    private static async Task<bool> IsSignedAsync(string application)
    {
        if (!OperatingSystem.IsMacOS() || !Directory.Exists(application)) return false;
        try
        {
            using var check = Process.Start(new ProcessStartInfo("/usr/bin/codesign", ["--verify", "-R", "=anchor apple generic", application]) { RedirectStandardError = true })!;
            await check.StandardError.ReadToEndAsync();
            await check.WaitForExitAsync();
            return check.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Called once the window works: tells the old program, which waits for it, that it can go.</summary>
    public static void ReportStarted()
    {
        // The computer an update comes from sends only what is in the files, not that this one is a program.
        string starter = Path.Combine(Folder, MacStarter, "Contents/MacOS/MonitorSwitch");
        try { if (OperatingSystem.IsMacOS() && File.Exists(starter)) File.SetUnixFileMode(starter, File.GetUnixFileMode(starter) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute); }
        catch (Exception) { /* a folder of somebody else */ }
        if (Environment.GetCommandLineArgs().Contains("--updated")) File.WriteAllText(Path.Combine(Settings.Folder, "update-ready"), "");
    }

    /// <summary>Deletes the files of the version before, when nothing uses them any more.</summary>
    public static void RemovePrevious()
    {
        if (Directory.Exists(Previous)) Directory.Delete(Previous, true);
    }

    private static Version Normal(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    // The files of this version. Others in the folder were left by versions before and would only make an update large.
    private static Dictionary<string, string> Hashes(string folder)
    {
        string list = Path.Combine(folder, FileList);
        var listed = File.Exists(list) ? File.ReadAllLines(list).Select(name => name.Replace('\\', '/')).Append(FileList).ToHashSet() : null;
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .Where(name => IsProgramFile(name) && listed?.Contains(name) != false).ToDictionary(name => name, name => Hash(Path.Combine(folder, name)));
    }

    // Files without an ending and .exe files in the folder itself are starters for one system.
    // Those for Linux come from old versions: an update deletes nothing, so they would go from computer to computer for ever.
    private static bool IsProgramFile(string name) => IsSafe(name) && !name.StartsWith("runtimes/linux") && !name.EndsWith(".pdb") && !name.EndsWith(".dev.json")
        && (name.Contains('/') || (Path.HasExtension(name) && !name.EndsWith(".exe") && !IsStarter(name)));
    private const string FileList = "files.txt"; // written by the build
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
        return length is >= 0 and <= MaxFrame ? await ReadAsync(stream, length) : throw new Failure(Texts.Say("Peer.BadData"));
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
        listener?.Stop();
    }
}
