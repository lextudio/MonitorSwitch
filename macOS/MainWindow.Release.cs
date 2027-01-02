using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

/// <summary>A display this Mac has taken off its desktop. SignalRecovery, a process of its own, holds it and puts it back.</summary>
internal sealed class ReleasedDisplay
{
    private readonly Process? process;
    private readonly string selector;

    /// <summary>Whether the display is back, once it is or nobody holds it any more. Never fails.</summary>
    public Task<bool> Ended { get; }
    /// <summary>What macOS calls the display while it is off.</summary>
    public uint Number { get; }

    private ReleasedDisplay(Process? process, string selector, uint number)
    {
        (this.process, this.selector, Number) = (process, selector, number);
        Ended = process == null ? test.Task : WatchAsync();
    }

    private readonly TaskCompletionSource<bool> test = new();

    /// <summary>Takes the display off. Fails with a <see cref="Failure"/>.</summary>
    public static async Task<ReleasedDisplay> StartAsync(string selector)
    {
        if (TestDisplay.File != null) { TestDisplay.Release(true); return new ReleasedDisplay(null, selector, 1); }
        var process = Start(selector);
        string[] said = (await process.StandardOutput.ReadLineAsync() ?? "").Split('\t');
        if (said is ["off", var number] && uint.TryParse(number, out uint id)) return new ReleasedDisplay(process, selector, id);
        process.Dispose();
        throw new Failure(said[0].StartsWith("Release.", StringComparison.Ordinal) ? Texts.Say(said[0], [.. said[1..]]) : Texts.Say("Release.NoHelper"));
    }

    /// <summary>Puts the display back, and says whether it is.</summary>
    public async Task<bool> ReturnAsync()
    {
        if (process == null) { TestDisplay.Release(false); test.TrySetResult(true); }
        else try { process.StandardInput.Close(); } catch (Exception exception) when (exception is IOException or InvalidOperationException) { /* it has ended */ }
        return await Ended;
    }

    /// <summary>Puts a display back whose holder is gone.</summary>
    public static async Task<bool> PutBackAsync(string selector, uint number)
    {
        if (TestDisplay.File != null) { TestDisplay.Release(false); return true; }
        try
        {
            using var process = Start(selector, number.ToString());
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (Failure) { return false; }
    }

    private async Task<bool> WatchAsync()
    {
        bool back = false;
        try
        {
            while (await process!.StandardOutput.ReadLineAsync() is { } line) back |= line == "on";
            await process.WaitForExitAsync();
            back &= process.ExitCode == 0;
        }
        catch (Exception exception) { Trace.WriteLine("MonitorSwitch release: " + exception.Message); }
        // It was killed: macOS leaves the display off then.
        return back || await PutBackAsync(selector, Number);
    }

    private static Process Start(params string[] arguments)
    {
        string helper = Path.Combine(AppContext.BaseDirectory, "recovery-helper", "SignalRecovery.dll");
        if (!File.Exists(helper) || Environment.ProcessPath is not { } dotnet) throw new Failure(Texts.Say("Release.NoHelper"));
        var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (string argument in (string[])[helper, .. arguments]) start.ArgumentList.Add(argument);
        try { return Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception exception) { throw new Failure(exception.Message); }
    }
}

// While a shared display shows another computer, macOS still has it on the desktop, where windows and the pointer get lost. This takes it
// off, when the user wants that for the display. This Mac is blind for it then, so it happens only while a paired computer tells what the
// display shows, and ends as soon as none does.
public partial class MainWindow
{
    private readonly Dictionary<DisplayInfo, ReleasedDisplay> released = new();
    // How often in a row a display was seen away; and until when one that was wanted back, or did not go, is left alone.
    private readonly Dictionary<string, int> seenAway = new();
    private readonly Dictionary<string, DateTime> leftAlone = new();
    private bool releasing;

    private static bool CanRelease(DisplayInfo display) => !display.IsRemote && (OperatingSystem.IsMacOS() || TestDisplay.File != null);

    private void SetRelease(DisplayInfo display, bool wanted)
    {
        if (wanted) settings.ReleaseWhenAway.Add(display.Selector);
        else settings.ReleaseWhenAway.Remove(display.Selector);
        leftAlone.Remove(display.Selector);
        Save();
        if (wanted && !Watchers(display).Any()) Tell(Texts.Say("Release.Waits", display.Name));
    }

    private IEnumerable<PeerControl> Watchers(DisplayInfo display) => PairedOnline().Select(peer => peer.Controls.FirstOrDefault(control => IsSame(display, control.Key, control.Serial))).OfType<PeerControl>();

    /// <summary>All computers that can see the display say that it shows another one than this.</summary>
    private bool IsAway(DisplayInfo display) => display.OwnInput is int own && (display.IsReleased || display.Current is int current && current != own)
        && Watchers(display).ToList() is { Count: > 0 } watchers && watchers.All(control => control.Current != own);

    private void WatchReleases()
    {
        if (!OperatingSystem.IsMacOS() && TestDisplay.File == null) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await LookAtReleasesAsync();
        timer.Start();
    }

    private async Task LookAtReleasesAsync()
    {
        if (busy || releasing || installing || closing) return;
        releasing = true;
        try
        {
            foreach (var display in displays.Where(CanRelease).ToList())
            {
                bool wanted = settings.ReleaseWhenAway.Contains(display.Selector) && IsAway(display);
                int seen = seenAway[display.Selector] = wanted ? seenAway.GetValueOrDefault(display.Selector) + 1 : 0;
                if (display.IsReleased && !wanted) { await ReturnAsync(display); return; }
                if (!display.IsReleased && seen >= 3 && DateTime.UtcNow > leftAlone.GetValueOrDefault(display.Selector)) { await ReleaseAsync(display); return; }
            }
        }
        finally { releasing = false; }
    }

    private async Task ReleaseAsync(DisplayInfo display)
    {
        ReleasedDisplay holder;
        try { holder = await ReleasedDisplay.StartAsync(display.Selector); }
        catch (Failure failure)
        {
            leftAlone[display.Selector] = DateTime.UtcNow.AddMinutes(10);
            Tell(Texts.Say("Release.Failed", display.Name, failure.What));
            return;
        }
        settings.Released[display.Selector] = holder.Number;
        Save();
        (released[display], display.IsReleased, display.Read, display.CanControl) = (holder, true, null, false);
        Tell(Texts.Say("Release.Done", display.Name));
        ReadingsChanged();
        FollowAsync(display, holder);
    }

    // It also comes back without being asked, as when the lid is closed or the Mac has slept.
    private async void FollowAsync(DisplayInfo display, ReleasedDisplay holder)
    {
        bool back = await holder.Ended;
        if (released.GetValueOrDefault(display) != holder) return;
        released.Remove(display);
        if (back) { settings.Released.Remove(display.Selector); Save(); }
        (display.IsReleased, display.Missed) = (false, 0);
        // What the others say can be older than the switch that is under way.
        leftAlone[display.Selector] = DateTime.UtcNow.AddSeconds(30);
        Tell(Texts.Say(back ? "Release.Back" : "Release.NotBack", display.Name));
        if (back) TakeOver(display, await DisplayService.ReadInputAsync(display));
        ReadingsChanged();
    }

    /// <summary>Puts a display back on the desktop, and waits until this Mac reaches it again.</summary>
    private async Task ReturnAsync(DisplayInfo display)
    {
        if (released.GetValueOrDefault(display) is not { } holder) return;
        await holder.ReturnAsync();
        for (int i = 0; i < 10 && display.Read == null; i++)
        {
            await Task.Delay(300);
            if (!display.IsReleased && display.Read == null) TakeOver(display, await DisplayService.ReadInputAsync(display));
        }
    }

    /// <summary>At the start: what is still off from the last time, because both programs were killed.</summary>
    private async Task PutBackAsync()
    {
        foreach (var (selector, number) in settings.Released.ToList())
            if (await ReleasedDisplay.PutBackAsync(selector, number)) { settings.Released.Remove(selector); Save(); }
    }

    /// <summary>The paired computer at an input that has taken the display off its desktop.</summary>
    private Controller? ReleasedAt(DisplayInfo display, int input)
    {
        foreach (var peer in PairedOnline())
            if (peer.Displays.Any(place => place.Released && place.Input == input && IsSame(display, place.Key, place.Serial)))
                return new Controller(peer.Id, peer, new PeerControl(display.PeerKey, display.SerialHash, display.Name, display.Manufacturer, input, display.Inputs, true));
        return null;
    }
}
