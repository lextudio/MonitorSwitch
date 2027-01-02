using System.IO;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace MonitorSwitch.Mac;

internal enum TabletState { Connecting, Waiting, Starting, Showing, Ended }

/// <summary>The size of a tablet's screen as it is held now.</summary>
internal sealed record TabletPanel(int Width, int Height, int Scale);

/// <summary>A screen of this computer that is shown on a tablet. Each system has its own way to make one.</summary>
internal interface ITabletPicture : IAsyncDisposable
{
    /// <summary>The tablet cannot go on without a whole picture.</summary>
    void SendWhole();
    /// <summary>Called every two seconds.</summary>
    void Look();
}

/// <summary>
/// Uses a tablet as one more screen of this computer. The tablet can be connected to several computers and says which one it
/// shows; only that one makes a screen for it. Changes are told through <c>changed</c>, on any thread.
/// </summary>
internal sealed class TabletSession
{
    private const int Protocol = 3;
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(2), Silence = TimeSpan.FromSeconds(6), GiveUp = TimeSpan.FromSeconds(15);

    /// <summary>Makes a screen with the given panel and sends it through the link; the last argument is called when that ends by itself.</summary>
    public delegate Task<ITabletPicture> PictureMaker(Tablet tablet, TabletPanel panel, TabletLink link, Action<Said> failed);

    private readonly string ownId, ownName;
    private readonly PictureMaker make;
    private readonly Action changed;
    private readonly CancellationTokenSource stop = new();
    // Replaced and never changed, as others read it.
    private volatile IReadOnlyDictionary<string, string> names = new Dictionary<string, string>();
    private volatile TabletLink? talking;
    private ITabletPicture? picture;
    private volatile TabletPanel? panel, shownPanel;
    private volatile string? holder;
    private long heard;

    public Tablet Tablet { get; }
    public TabletState State { get; private set; } = TabletState.Connecting;
    /// <summary>Why it ended or is not shown; empty when all is well.</summary>
    public Said Problem { get; private set; } = Said.Nothing;
    /// <summary>It ended because the tablet was gone or slept, so another one can go on later.</summary>
    public bool IsLost { get; private set; }
    /// <summary>The id of the computer the tablet shows, as far as known.</summary>
    public string? HolderId => holder;
    /// <summary>The name of the other computer the tablet shows; empty for none or unknown.</summary>
    public string HolderName => holder != null && holder != ownId && names.TryGetValue(holder, out string? name) ? name : "";
    public TabletPanel? Panel => panel;
    /// <summary>Ends when the session does. Never throws.</summary>
    public Task Running { get; }

    public TabletSession(Tablet tablet, string ownId, string ownName, PictureMaker make, Action changed)
    {
        (Tablet, this.ownId, this.ownName, this.make, this.changed) = (tablet, ownId, ownName, make, changed);
        Running = Task.Run(RunAsync);
    }

    /// <summary>Gives the tablet back and ends the session.</summary>
    public async Task StopAsync()
    {
        stop.Cancel();
        await Running;
    }

    /// <summary>
    /// Hands the tablet to another computer, which has to be connected to it: only the computer it shows can do that. False when
    /// the other one does not come; the tablet goes on with this one then.
    /// </summary>
    public async Task<bool> GiveAsync(string to)
    {
        bool asked = false;
        for (int i = 0; i < 80 && !Running.IsCompleted; i++)
        {
            if (holder == to) return true;
            if (!asked && holder == ownId && names.ContainsKey(to) && talking is { } link)
            {
                link.Send(new JsonObject { ["type"] = "token", ["action"] = "grant", ["to"] = to });
                asked = true;
            }
            await Task.Delay(100);
        }
        return holder == to;
    }

    private void Become(TabletState state) => Become(state, Said.Nothing);

    private void Become(TabletState state, Said problem)
    {
        if (State == state && Problem.Equals(problem)) return;
        (State, Problem) = (state, problem);
        changed();
    }

    private async Task RunAsync()
    {
        Said problem = Said.Nothing;
        long lost = Environment.TickCount64;
        while (!stop.IsCancellationRequested)
        {
            bool final = false, failed = false;
            try
            {
                using var link = await TabletLink.ConnectAsync(Tablet, stop.Token);
                try { talking = link; final = await TalkAsync(link); }
                catch (Exception exception) when (!IsLoss(exception)) { failed = true; throw; }
                finally
                {
                    talking = null;
                    await EndPictureAsync();
                    // Without this the tablet would keep the place for this computer.
                    if ((stop.IsCancellationRequested || failed) && holder == ownId) link.Send(new JsonObject { ["type"] = "token", ["action"] = "release" });
                    if (panel != null) lost = Environment.TickCount64;
                    await link.CloseAsync();
                }
                problem = Texts.Say("Tablet.Ended");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception exception) when (IsLoss(exception))
            {
                problem = panel == null ? Texts.Say("Tablet.OpenIt", Tablet.Name) : Texts.Say("Tablet.Lost", Tablet.Name);
            }
            catch (Exception exception) { (problem, final) = (Said.Of(exception), true); }
            if (final || Environment.TickCount64 - lost > GiveUp.TotalMilliseconds) { IsLost = !failed; break; }
            panel = null;
            Become(TabletState.Connecting, problem);
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { break; }
        }
        Become(TabletState.Ended, stop.IsCancellationRequested ? Said.Nothing : problem);
    }

    private static bool IsLoss(Exception exception) => exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException;

    /// <summary>True when the tablet does not want another connection.</summary>
    private async Task<bool> TalkAsync(TabletLink link)
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        (holder, heard) = (null, Environment.TickCount64);
        bool takesTurns = false;
        var beat = BeatAsync(link, ends);
        try
        {
            while (true)
            {
                var message = await link.ReadAsync(ends.Token);
                Interlocked.Exchange(ref heard, Environment.TickCount64);
                switch (Text(message, "type"))
                {
                    case "hello":
                        panel = ReadPanel(message!) ?? panel;
                        takesTurns = Flag(message!, "token");
                        // A tablet that does not take turns shows whoever talks to it.
                        if (!takesTurns) holder = ownId;
                        link.Send(new JsonObject { ["type"] = "welcome", ["pv"] = Protocol, ["min"] = 1, ["macId"] = ownId, ["macName"] = ownName });
                        await FollowAsync(link);
                        break;
                    case "roster":
                        var all = new Dictionary<string, string>();
                        foreach (var peer in (message!["peers"] as JsonArray)?.OfType<JsonObject>() ?? [])
                            if (Text(peer, "id") is { } id) all[id] = Text(peer, "name") ?? "";
                        names = all;
                        if (takesTurns) holder = Text(message, "activeId");
                        await FollowAsync(link);
                        changed();
                        break;
                    case "token":
                        holder = Text(message, "activeId");
                        await FollowAsync(link);
                        changed();
                        break;
                    case "ping":
                        link.Send(new JsonObject { ["type"] = "pong", ["t"] = message!["t"]?.DeepClone(), ["mt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                        break;
                    case "kf": picture?.SendWhole(); break;
                    case "sleeping" or "closing": return true;
                }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("silence"); }
        finally
        {
            ends.Cancel();
            await beat;
        }
    }

    private async Task BeatAsync(TabletLink link, CancellationTokenSource ends)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Beat, ends.Token);
                if (Environment.TickCount64 - Interlocked.Read(ref heard) > Silence.TotalMilliseconds && State != TabletState.Starting) { ends.Cancel(); return; }
                link.Send(new JsonObject { ["type"] = "ping" });
                picture?.Look();
            }
        }
        catch (OperationCanceledException) { }
    }

    // Shows the screen when it is this computer's turn, with the size the tablet has now, and takes it away when not.
    private async Task FollowAsync(TabletLink link)
    {
        if (panel == null) return;
        if (holder != ownId)
        {
            await EndPictureAsync();
            Become(TabletState.Waiting);
            return;
        }
        if (picture != null && shownPanel == panel) return;
        await EndPictureAsync();
        Become(TabletState.Starting);
        link.Send(new JsonObject { ["type"] = "streamConfig", ["codec"] = "h264", ["width"] = panel.Width, ["height"] = panel.Height, ["framesPerSecond"] = 60 });
        picture = await make(Tablet, panel, link, problem => Become(TabletState.Starting, problem));
        shownPanel = panel;
        Interlocked.Exchange(ref heard, Environment.TickCount64); // nobody has listened meanwhile
        Become(TabletState.Showing);
    }

    private async Task EndPictureAsync()
    {
        var old = picture;
        (picture, shownPanel) = (null, null);
        if (old != null) await old.DisposeAsync();
    }

    private static string? Text(JsonObject? message, string name) => message?[name] is JsonValue value && value.TryGetValue(out string? text) && text.Length > 0 ? text : null;
    private static bool Flag(JsonObject message, string name) => message[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;
    private static double Number(JsonObject message, string name) => message[name] is JsonValue value && value.TryGetValue(out double number) ? number : 0;

    internal static TabletPanel? ReadPanel(JsonObject hello)
    {
        var from = hello["panel"] as JsonObject ?? hello;
        double width = Number(from, "pixelsWide"), height = Number(from, "pixelsHigh");
        if (!(width is >= 64 and <= 8192 && height is >= 64 and <= 8192)) return null;
        // What H.264 can pack: even sizes, and no more than about nine million pixels.
        double shrink = Math.Min(1, Math.Sqrt(4096.0 * 2304 / (width * height)) is var fit && fit < 1 ? fit : 1);
        int Even(double value) => (int)(value * shrink) / 4 * 4;
        return new TabletPanel(Even(width), Even(height), Number(from, "scale") >= 1.5 ? 2 : 1);
    }
}
