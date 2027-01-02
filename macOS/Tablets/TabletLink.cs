using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MonitorSwitch.Mac;

/// <summary>The connection to a tablet. Every message, and every picture, goes with its length before it.</summary>
internal sealed class TabletLink : IDisposable
{
    private const int MaxMessage = 1 << 20;

    private readonly TcpClient client;
    private readonly NetworkStream stream;
    private readonly Channel<(byte[] Data, Action? Sent)> queue = Channel.CreateUnbounded<(byte[], Action?)>(new() { SingleReader = true });
    private readonly Task writing;

    private TabletLink(TcpClient client)
    {
        this.client = client;
        stream = client.GetStream();
        writing = Task.Run(WriteAsync);
    }

    public static async Task<TabletLink> ConnectAsync(Tablet tablet, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var client = new TcpClient { NoDelay = true };
        try { await client.ConnectAsync(tablet.Host, tablet.Port, limit.Token); }
        catch { client.Dispose(); throw; }
        return new TabletLink(client);
    }

    /// <summary>The next message; null for one that cannot be read, which means nothing. Throws when the connection is over.</summary>
    public async Task<JsonObject?> ReadAsync(CancellationToken stop)
    {
        byte[] head = new byte[4];
        await stream.ReadExactlyAsync(head, stop);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (length is 0 or >= MaxMessage) throw new Failure(Texts.Say("Tablet.BadData"));
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, stop);
        Trace("<", data);
        try { return JsonNode.Parse(data) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public void Send(JsonObject message)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message);
        Trace(">", data);
        SendPicture(data, null);
    }

    // MONITORSWITCH_TRACE=1 writes the messages of a debug build, without the beats.
    [System.Diagnostics.Conditional("DEBUG")]
    private static void Trace(string way, byte[] data)
    {
        if (Environment.GetEnvironmentVariable("MONITORSWITCH_TRACE") != "1") return;
        string text = System.Text.Encoding.UTF8.GetString(data);
        if (!text.Contains("\"ping\"") && !text.Contains("\"pong\"")) Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {way} {text}");
    }

    /// <param name="sent">Called when it is written, or never will be.</param>
    public void SendPicture(byte[] data, Action? sent)
    {
        if (!queue.Writer.TryWrite((data, sent))) sent?.Invoke();
    }

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var (data, sent) in queue.Reader.ReadAllAsync())
            {
                try
                {
                    byte[] head = new byte[4];
                    BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
                    await stream.WriteAsync(head);
                    await stream.WriteAsync(data);
                }
                finally { sent?.Invoke(); }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var rest)) rest.Sent?.Invoke();
            client.Dispose(); // the reader notices
        }
    }

    /// <summary>Writes what is waiting, for a moment at most, then ends the connection.</summary>
    public async Task CloseAsync()
    {
        queue.Writer.TryComplete();
        await Task.WhenAny(writing, Task.Delay(500));
        Dispose();
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        client.Dispose();
    }
}
