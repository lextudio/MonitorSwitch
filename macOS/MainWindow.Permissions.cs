using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

/// <summary>What the person at a computer has to allow or install before this program can do its work.</summary>
internal static class Permission
{
    /// <summary>To record the screen that is made for a tablet.</summary>
    public const string Screen = "screen";
    /// <summary>To find the tablets and the other computers.</summary>
    public const string Network = "network";
    /// <summary>On Windows: the driver that makes the screen for a tablet.</summary>
    public const string Driver = "driver";
    /// <summary>On Windows 10: the same, but only an older version of it works there. Another one may be installed.</summary>
    public const string DriverForWindows10 = "driver10";
    /// <summary>On Windows: the driver does not offer the size of the tablet yet, so the picture does not fill it.</summary>
    public const string Size = "size";

    /// <summary>On Windows: the user works there through a remote desktop, where the screen of the driver is out of reach.</summary>
    public const string Remote = "remote";

    public static bool IsKnown(string permission) => permission is Network or Size || IsForScreen(permission);
    /// <summary>Without it the computer cannot show anything on a tablet.</summary>
    public static bool IsForScreen(string permission) => permission is Screen or Remote || IsDriver(permission);
    public static bool IsDriver(string? permission) => permission is Driver or DriverForWindows10;
    /// <summary>What is wrong, in a few words.</summary>
    public static Said ProblemOf(string permission) => permission == Remote ? Texts.Say("Permission.InRemoteDesktop") : Texts.Say("Permission.Lacks", NameOf(permission));
    public static Said NameOf(string permission) => permission switch { Screen => Texts.Say("Permission.Screen"), Driver => Texts.Say("Permission.Driver"), DriverForWindows10 => Texts.Say("Permission.Driver10"), Size => Texts.Say("Permission.Size"), Remote => Texts.Say("Permission.Remote"), _ => Texts.Say("Permission.Network") };
    public static Said HintOf(string permission) => permission switch
    {
        Screen => Texts.Get("Permission.ScreenHint"),
        Driver => Texts.Get("Permission.DriverHint"),
        DriverForWindows10 => Texts.Get("Permission.Driver10Hint"),
        Remote => Texts.Get("Permission.RemoteHint"),
        Size => Texts.Get("Permission.SizeHint"),
        _ => Texts.Get("Permission.NetworkHint"),
    };
    private static string PaneOf(string permission) => permission == Screen ? "Privacy_ScreenCapture" : "Privacy_LocalNetwork";

    /// <summary>Opens the page of the settings. For the screen also shows the application in the Finder, to drag it into the list there.</summary>
    /// <returns>Whether the Finder shows it.</returns>
    public static bool OpenSettings(string permission)
    {
        bool shows = permission == Screen && PeerUpdate.Application != null;
        if (shows) Open("-R", PeerUpdate.Application!);
        Open("x-apple.systempreferences:com.apple.preference.security?" + PaneOf(permission));
        return shows;
    }
    private static void Open(params string[] arguments) => Process.Start(new ProcessStartInfo("/usr/bin/open", arguments))?.Dispose();

#if DEBUG
    /// <summary>For tests: MONITORSWITCH_TEST_MISSING, such as "screen,network". Nothing is asked of macOS then.</summary>
    public static readonly string[]? Test = Environment.GetEnvironmentVariable("MONITORSWITCH_TEST_MISSING")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
#else
    public static readonly string[]? Test = null;
#endif
}

// Shows the permissions that are missing, here and on the paired computers, and asks for one when it is clicked. The person at the
// computer in question has to allow it; macOS lets no program do that.
public partial class MainWindow
{
    private List<string> missing = [];

    private List<string> FindMissing()
    {
        if (Permission.Test != null) return [.. Permission.Test];
        var found = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            if ((tablets.Count > 0 || settings.TabletInUse != null) && MissingForScreen() is { } lacking) found.Add(lacking);
            else if (WantedPanel is { } panel && !WindowsScreen.HasSize(panel)) found.Add(Permission.Size);
            return found;
        }
        if (!OperatingSystem.IsMacOS()) return found;
        if (tabletFinder?.IsRefused == true) found.Add(Permission.Network);
        // Only who has a tablet needs to record.
        if ((tablets.Count > 0 || settings.TabletInUse != null) && MissingForScreen() is { } needed) found.Add(needed);
        return found;
    }

    /// <summary>What keeps this computer from using a tablet as its screen; null when it can.</summary>
    private static string? MissingForScreen()
    {
        if (Permission.Test?.FirstOrDefault(Permission.IsForScreen) is { } test) return test;
        if (ScreenAllowed()) return null;
        return !OperatingSystem.IsWindows() ? Permission.Screen : WindowsSession.HidesScreen() ? Permission.Remote
            : WindowsDriver.IsWindows10 ? Permission.DriverForWindows10 : Permission.Driver;
    }

    private void WatchPermissions()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => LookAtPermissions();
        timer.Start();
        LookAtPermissions();
    }

    private void LookAtPermissions()
    {
        Diagnostics.LookAtScreens();
        var now = FindMissing();
        if (now.SequenceEqual(missing)) return;
        // Windows makes a new screen a part of the desktop at once, where nobody sees it before a tablet shows it.
        if (missing.Any(Permission.IsForScreen) && !now.Any(Permission.IsForScreen)) LeaveWindowsScreen();
        missing = now;
        Diagnostics.Note($"missing: {(now.Count == 0 ? "nothing" : string.Join(", ", now))}");
        peers?.Update(now: true);
        Render();
    }

    private bool askingForSize;

    private Said AskWindows(string permission)
    {
        if (permission == Permission.DriverForWindows10)
        {
            Process.Start(new ProcessStartInfo(WindowsDriver.PageForWindows10) { UseShellExecute = true })?.Dispose();
            return Texts.Say("Ask.Driver10", MachineName);
        }
        if (permission == Permission.Driver)
        {
            Process.Start(new ProcessStartInfo(WindowsDriver.Page) { UseShellExecute = true })?.Dispose();
            return Texts.Say("Ask.Driver", MachineName);
        }
        if (permission == Permission.Remote)
        {
            ReturnToConsole();
            return Texts.Say("Ask.Remote", MachineName);
        }
        if (WantedPanel is { } panel && !askingForSize) SetWindowsSize(panel);
        return Texts.Say("Ask.Size", MachineName);
    }

    private bool returning;

    private async void ReturnToConsole()
    {
        if (returning) return;
        returning = true;
        try
        {
            bool done = await WindowsDriver.RunAsAdministratorAsync(WindowsSession.ReturnArgument);
            Tell(done ? Texts.Say("Remote.Returned") : Texts.Say("Remote.NotReturned"));
            // Nobody sees the guide here any more; the iPad is given to this computer from another one.
            if (done) guide?.Close();
        }
        finally { returning = false; }
        LookAtPermissions();
    }

    private async void SetWindowsSize(TabletPanel panel)
    {
        askingForSize = true;
        try
        {
            if (!await WindowsDriver.AskForSizeAsync(panel)) { Tell(Texts.Say("Size.NotSet")); return; }
            // The driver needs a moment to start again.
            for (int i = 0; i < 30 && (WindowsScreen.Find() == null || !WindowsScreen.HasSize(panel)); i++) await Task.Delay(500);
            Tell(Texts.Say("Size.Set"));
            if (tabletSession is { State: TabletState.Showing or TabletState.Starting } session && !tabletBusy)
            {
                tabletBusy = true;
                try { await StopTabletAsync(); UseTablet(session.Tablet); }
                finally { tabletBusy = false; }
            }
        }
        finally { askingForSize = false; }
        LookAtPermissions();
    }

    /// <summary>Asks macOS for a permission, which shows its question only once; after that the page of the settings opens.</summary>
    private Said AskPermission(string permission)
    {
        if (OperatingSystem.IsWindows() && Permission.Test == null) return AskWindows(permission);
        Said after = permission == Permission.Screen ? Texts.Say("Ask.AllowAndRestart") : Texts.Say("Ask.Allow");
        bool shows = false;
        if (Permission.Test == null)
        {
            // Asked from elsewhere, macOS would name the program that started this one.
            bool isOwn = PeerUpdate.IsInApplication || PeerUpdate.Application == null;
            if (permission == Permission.Screen && isOwn && ScreenRecorder.Ask()) return Texts.Say("Ask.HasScreen");
            // macOS shows its question about the network by itself, at the first try.
            bool isAsking = permission == Permission.Screen && isOwn && !settings.ScreenAsked;
            if (!isAsking) shows = Permission.OpenSettings(permission);
            else { settings.ScreenAsked = true; Save(); }
            if (shows && !isOwn) after = Texts.Say("Ask.AllowFromFinder");
        }
        return Texts.Say("Ask.InSettings", MachineName, permission == Permission.Screen ? Texts.Say("Pane.Screen") : Texts.Say("Pane.Network"), after, shows ? Texts.Say("Ask.DragIn") : Said.Nothing);
    }

    private async Task AskPermissionOfAsync(Peer peer, string permission)
    {
        Tell(Texts.Say("Ask.Asking", peer.Name, Permission.NameOf(permission)));
        Tell((await AskTabletAsync(peer, TabletAction.Ask, permission)).Problem);
    }

    private static Said ClickTo(string permission) => Texts.Say(permission == Permission.Remote ? "Permission.Return" : Permission.IsDriver(permission) ? "Permission.Install" : permission == Permission.Size ? "Permission.Set" : "Permission.Request");

    private static Button PermissionButton(string permission, Said hint, Action ask)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = Texts.Get("Permission.Button", Permission.ProblemOf(permission), ClickTo(permission)), FontSize = 11, TextWrapping = TextWrapping.Wrap },
            Background = Brush("#FBEBD3"), Foreground = Brush("#9A5B13"), HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 8, 7), Margin = new Thickness(0, 0, 0, 8), ToolTip = hint,
        };
        button.Click += (_, _) => ask();
        return button;
    }

    private void RenderPermissions()
    {
        PermissionList.Children.Clear();
        foreach (string permission in missing)
            PermissionList.Children.Add(PermissionButton(permission, Permission.HintOf(permission), () =>
            {
                // The guide says first what it means for the computer.
                if (permission == Permission.Remote) ShowGuide(settings.PeerId, MachineName);
                else Tell(AskPermission(permission));
            }));
    }
}
