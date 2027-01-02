// Plays a tablet for tests: dotnet run -- <port> <folder> [turn <seconds>] [wait]
// Like a real one it lets several computers connect, and one of them show: the first, until that one hands it over or leaves.
// The pictures go into the folder, one file for each time a computer shows. "turn" turns the tablet some seconds after the first
// computer came, "wait" shows a computer that is not there for the first 6 seconds.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

int port = int.Parse(args[0]);
string folder = args[1];
int turnAfter = Array.IndexOf(args, "turn") is > 0 and var at ? int.Parse(args[at + 1]) : 0;
var gate = new object();
var computers = new List<Computer>();
string? holder = args.Contains("wait") ? "other" : null;
var (width, height, files) = (2224, 1668, 0);
bool turned = false;
if (holder != null) _ = Task.Delay(6000).ContinueWith(_ => { lock (gate) Show(computers.FirstOrDefault()?.Id); });

var listener = new TcpListener(IPAddress.Loopback, port);
listener.Start();
Say("listening");
while (true)
{
    var client = await listener.AcceptTcpClientAsync();
    _ = Task.Run(async () =>
    {
        var computer = new Computer(client.GetStream());
        try { await ServeAsync(computer); }
        catch (Exception exception) { Say($"{computer.Name} disconnected: {exception.Message}"); }
        lock (gate)
        {
            // The place stays reserved for one that showed and did not release it.
            computers.Remove(computer);
            computer.File?.Dispose();
            TellAll();
        }
        client.Dispose();
    });
}

async Task ServeAsync(Computer computer)
{
    Send(computer, Hello());
    using var timer = new Timer(_ =>
    {
        Send(computer, new JsonObject { ["type"] = "ping", ["t"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        if (computer.Pictures > 0) Say($"{computer.Name}: {computer.Pictures} pictures, {computer.Whole} whole, {computer.Bytes / 1024} KB");
    }, null, 2000, 2000);
    while (true)
    {
        byte[] head = new byte[4];
        await computer.Stream.ReadExactlyAsync(head);
        byte[] data = new byte[BinaryPrimitives.ReadInt32BigEndian(head)];
        await computer.Stream.ReadExactlyAsync(data);
        if (data.Length < 32768 && data[0] == '{' && !data.Contains((byte)0)) Hear(computer, JsonNode.Parse(data)!.AsObject());
        else lock (gate) Take(computer, data);
    }
}

void Hear(Computer computer, JsonObject message)
{
    string type = (string)message["type"]!;
    if (type is not ("ping" or "pong")) Say($"{computer.Name}: {message.ToJsonString()}");
    lock (gate)
    {
        if (type == "welcome" && computer.Id.Length == 0)
        {
            (computer.Id, computer.Name) = ((string)message["macId"]!, (string)message["macName"]!);
            computers.Add(computer);
            holder ??= computer.Id;
            TellAll();
            if (turnAfter > 0 && !turned)
            {
                turned = true;
                _ = Task.Delay(turnAfter * 1000).ContinueWith(_ => { lock (gate) { (width, height) = (height, width); foreach (var each in computers) Send(each, Hello()); } });
            }
        }
        else if (type == "token" && computer.Id == holder)
        {
            if ((string?)message["action"] == "release") Show(null);
            else if ((string?)message["action"] == "grant" && computers.Any(other => other.Id == (string?)message["to"])) Show((string)message["to"]!);
        }
    }
}

void Take(Computer computer, byte[] data)
{
    if (computer.Id != holder) { Say($"WRONG: a picture of {computer.Name}, which does not show"); return; }
    int start = data.AsSpan().IndexOf(new byte[] { 0, 0, 0, 1 });
    bool whole = (data[start + 4] & 31) == 7;
    // The real one looks for 0 0 0 1 only, and loses a unit that has 0 0 1 before it.
    for (int i = start + 4; i + 2 < data.Length; i++)
        if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && data[i - 1] != 0) { Say($"WRONG: a short mark before unit {data[Math.Min(i + 3, data.Length - 1)] & 31} of {computer.Name}"); break; }
    if (computer.File == null)
    {
        if (!whole) Say($"WRONG: {computer.Name} begins without a whole picture");
        computer.File = File.Create(Path.Combine(folder, $"{++files}-{computer.Name}.h264"));
    }
    (computer.Pictures, computer.Bytes) = (computer.Pictures + 1, computer.Bytes + data.Length);
    if (whole) computer.Whole++;
    computer.File.Write(data.AsSpan(start));
    computer.File.Flush();
}

void Show(string? id)
{
    holder = id;
    Say("shows " + (computers.FirstOrDefault(computer => computer.Id == id)?.Name ?? id ?? "nobody"));
    foreach (var computer in computers) { computer.File?.Dispose(); computer.File = null; }
    TellAll();
}

void TellAll()
{
    foreach (var computer in computers)
    {
        Send(computer, new JsonObject { ["type"] = "token", ["activeId"] = holder });
        var peers = new JsonArray(computers.Select(other => (JsonNode)new JsonObject { ["id"] = other.Id, ["name"] = other.Name, ["active"] = other.Id == holder }).ToArray());
        if (holder == "other") peers.Add(new JsonObject { ["id"] = "other", ["name"] = "OtherMac", ["active"] = true });
        Send(computer, new JsonObject { ["type"] = "roster", ["activeId"] = holder, ["peers"] = peers });
    }
}

JsonObject Hello() => new() { ["type"] = "hello", ["pv"] = 3, ["id"] = "test-tablet", ["token"] = true, ["pixelsWide"] = width, ["pixelsHigh"] = height, ["scale"] = 2, ["panel"] = new JsonObject { ["pixelsWide"] = width, ["pixelsHigh"] = height, ["scale"] = 2 } };

void Send(Computer computer, JsonObject message)
{
    byte[] data = JsonSerializer.SerializeToUtf8Bytes(message), frame = new byte[4 + data.Length];
    BinaryPrimitives.WriteInt32BigEndian(frame, data.Length);
    data.CopyTo(frame, 4);
    try { lock (computer.Stream) computer.Stream.Write(frame); }
    catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
}

static void Say(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.f} {text}");

internal sealed class Computer(NetworkStream stream)
{
    public NetworkStream Stream { get; } = stream;
    public string Id = "", Name = "?";
    public int Pictures, Whole;
    public long Bytes;
    public FileStream? File;
}
