using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSwitch.Mac;

/// <summary>
/// What a computer sees and what has happened there lately, to find out why something does not work. A paired computer can read it.
/// It is a fixed text: nobody can ask for a file or run anything this way. It goes through the network signed, but readable, so no
/// keys, codes, serial numbers or user names belong in it.
/// </summary>
internal static class Diagnostics
{
    private const int MaxNotes = 300, MaxNote = 2000;
    private static readonly Queue<string> notes = new();
    private static string last = "", lastScreens = "";

    private sealed class Listener : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message) => Note(message ?? "");
    }

    /// <summary>From now on the messages of the program are kept too.</summary>
    public static void Start() => Trace.Listeners.Add(new Listener());

    /// <summary>Keeps something that has happened, with its time. Called on any thread.</summary>
    public static void Note(string text)
    {
        text = Clean(text);
        lock (notes)
        {
            if (text.Length == 0 || text == last) return;
            last = text;
            notes.Enqueue($"{DateTime.Now:HH:mm:ss} {text}");
            while (notes.Count > MaxNotes) notes.Dequeue();
        }
    }

    /// <summary>Keeps the screens of Windows when they have changed, as with the begin and the end of a remote desktop.</summary>
    public static void LookAtScreens()
    {
        if (!OperatingSystem.IsWindows()) return;
        string now = WindowsSession.Describe();
        if (now == lastScreens) return;
        lastScreens = now;
        Note(now);
    }

    /// <param name="state">What the window knows, a line for each.</param>
    public static string Report(IEnumerable<string> state)
    {
        var text = new StringBuilder();
        text.AppendLine($"MonitorSwitch {PeerUpdate.ThisVersion} on {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}, running since {Process.GetCurrentProcess().StartTime:HH:mm:ss}");
        foreach (string line in state) text.AppendLine(Clean(line));
        if (OperatingSystem.IsWindows()) text.AppendLine(Clean(WindowsSession.Describe()));
        text.AppendLine("--- lately");
        lock (notes) foreach (string note in notes) text.AppendLine(note);
        return text.ToString();
    }

    private static string Clean(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 1) text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        text = text.Trim();
        return text.Length > MaxNote ? text[..MaxNote] + "…" : text;
    }

    public const string Argument = "--report";

    /// <summary>
    /// Writes the report of a paired computer to the standard output: MonitorSwitch --report NAME. It only listens for the other
    /// computer and then asks it as this one, and may run beside the window.
    /// </summary>
    public static async Task<int> PrintAsync(string name)
    {
        var settings = Settings.Load();
        if (settings.PrivateKey == null) { Console.Error.WriteLine("This computer is not paired with any other."); return 2; }
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var peer = await LanPeers.ListenForAsync(name, settings.Trusted.Keys, limit.Token);
            static Task<SwitchResult> No() => Task.FromResult(new SwitchResult(false, ""));
            using var ask = new PeerUpdate(settings.PeerId, new Identity(settings.PrivateKey), () => settings.Trusted, (_, _) => { }, (_, _) => { }, (_, _) => { }, (_, _, _, _) => No(), (_, _, _, _) => No(), listens: false);
            var answer = await ask.TabletAsync(peer, TabletAction.Report, TabletAction.Report);
            Console.WriteLine(answer.Problem);
            return answer.Sent ? 0 : 1;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine($"No paired computer named {name} was heard."); return 3; }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException or Failure) { Console.Error.WriteLine(exception.Message); return 4; }
    }
}

public partial class MainWindow
{
    private Window? shownReport;

    private string OwnReport()
    {
        var state = new List<string>
        {
            $"missing: {(missing.Count == 0 ? "nothing" : string.Join(", ", missing))}",
            $"busy: {busy}, tablet busy: {tabletBusy}, installing: {installing}, other windows open: {OwnedWindows.Count}",
            $"displays: {(displays.Count == 0 ? "none" : string.Join("; ", displays.Select(display => $"{display.Name}{(display.IsRemote ? " (told by another computer)" : "")}, shows {display.Current?.ToString() ?? "?"}, own input {display.OwnInput?.ToString() ?? "?"}")))}",
            $"tablets found: {(tablets.Count == 0 ? "none" : string.Join("; ", tablets.Select(tablet => $"{tablet.Name} at {tablet.Host}:{tablet.Port}")))}",
            $"tablet in use: {(tabletSession is { } session ? $"{session.Tablet.Name}, {session.State}, {session.Problem}" : "none")}",
            $"paired and online: {string.Join(", ", PairedOnline().Select(peer => $"{peer.Name} {peer.AppVersion}"))}",
            $"line at the bottom: {Status.Text}",
        };
        return Diagnostics.Report(state);
    }

    private async void ShowReport(Peer? peer, string name)
    {
        if (peer != null) Tell(Texts.Say("Report.Fetching", name));
        var answer = peer == null ? new SwitchResult(true, OwnReport()) : await AskTabletAsync(peer, TabletAction.Report, TabletAction.Report);
        if (peer != null) Tell(answer.Sent ? Texts.Say("Report.Fetched", name) : answer.Problem);
        if (!answer.Sent || closing) return;
        var (dialog, panel) = NewDialog(Texts.Get("Report.Title", name));
        dialog.Width = 720;
        panel.Children.Add(Note(Texts.Get("Report.Note")));
        panel.Children.Add(new TextBox
        {
            Text = answer.Problem, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 380, FontSize = 11, FontFamily = new FontFamily("Menlo, Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 0),
        });
        AddDialogButtons(dialog, panel, Texts.Get("Report.Copy"), () =>
        {
            try { Clipboard.SetText(answer.Problem); return true; }
            catch (ExternalException) { return false; } // another program has the clipboard now
        });
        shownReport = dialog;
        try { dialog.ShowDialog(); }
        finally { shownReport = null; }
    }
}
