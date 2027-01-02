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
    public static string ProblemOf(string permission) => permission == Remote ? "正在被远程桌面使用" : "缺" + NameOf(permission);
    public static string NameOf(string permission) => permission switch { Screen => "录屏权限", Driver => "虚拟显示器驱动", DriverForWindows10 => "能在 Windows 10 上用的虚拟显示器驱动", Size => "这块平板的屏幕尺寸", Remote => "把画面还给本机", _ => "本地网络权限" };
    public static string HintOf(string permission) => permission switch
    {
        Screen => "没有它，画面送不到平板。",
        Driver => "没有它，Windows 没有可以送到平板的屏幕。",
        DriverForWindows10 => "新版驱动在 Windows 10 上能装上，但不会给出屏幕，要用 24.12.24 版。",
        Remote => "在远程桌面里，Windows 不让程序用虚拟屏幕。",
        Size => "没有它，画面不能铺满平板，也不够清楚。",
        _ => "没有它，找不到平板和其他电脑。",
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

    private string AskWindows(string permission)
    {
        if (permission == Permission.DriverForWindows10)
        {
            Process.Start(new ProcessStartInfo(WindowsDriver.PageForWindows10) { UseShellExecute = true })?.Dispose();
            return $"{MachineName} 的浏览器已打开 24.12.24 版的下载页。点 {MachineName} 连到 iPad 的虚线，向导里有安装步骤。";
        }
        if (permission == Permission.Driver)
        {
            Process.Start(new ProcessStartInfo(WindowsDriver.Page) { UseShellExecute = true })?.Dispose();
            return $"{MachineName} 的浏览器已打开下载页：下载 VirtualDriverControl 并运行，点 Download & install，Windows 会请你确认一次。装好后这里会自己发现。";
        }
        if (permission == Permission.Remote)
        {
            ReturnToConsole();
            return $"请在 {MachineName} 的远程桌面里允许 MonitorSwitch 用管理员身份做这一步。远程桌面随后会断开，这是正常的。";
        }
        if (WantedPanel is { } panel && !askingForSize) SetWindowsSize(panel);
        return $"请在 {MachineName} 上允许 MonitorSwitch 用管理员身份改一次驱动的设置。虚拟屏幕会重新启动，平板的画面会断几秒。";
    }

    private bool returning;

    private async void ReturnToConsole()
    {
        if (returning) return;
        returning = true;
        try
        {
            bool done = await WindowsDriver.RunAsAdministratorAsync(WindowsSession.ReturnArgument);
            Status.Text = done ? "画面已还给这台电脑。" : "没有把画面还给这台电脑，远程桌面还在用它。";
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
            if (!await WindowsDriver.AskForSizeAsync(panel)) { Status.Text = "没有改成虚拟屏幕的尺寸。"; return; }
            // The driver needs a moment to start again.
            for (int i = 0; i < 30 && (WindowsScreen.Find() == null || !WindowsScreen.HasSize(panel)); i++) await Task.Delay(500);
            Status.Text = "虚拟屏幕的尺寸已设好。";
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
    private string AskPermission(string permission)
    {
        if (OperatingSystem.IsWindows() && Permission.Test == null) return AskWindows(permission);
        string after = permission == Permission.Screen ? "允许 MonitorSwitch，然后重新打开它。" : "允许 MonitorSwitch。";
        bool shows = false;
        if (Permission.Test == null)
        {
            // Asked from elsewhere, macOS would name the program that started this one.
            bool isOwn = PeerUpdate.IsInApplication || PeerUpdate.Application == null;
            if (permission == Permission.Screen && isOwn && ScreenRecorder.Ask()) return "已经有录屏权限了。";
            // macOS shows its question about the network by itself, at the first try.
            bool isAsking = permission == Permission.Screen && isOwn && !settings.ScreenAsked;
            if (!isAsking) shows = Permission.OpenSettings(permission);
            else { settings.ScreenAsked = true; Save(); }
            if (shows && !isOwn) after = "允许 MonitorSwitch，再退出它，从访达里选中的 MonitorSwitch 打开：现在不是从那里打开的，权限不算它的。";
        }
        return $"请在 {MachineName} 的“系统设置 › 隐私与安全性 › {(permission == Permission.Screen ? "录屏与系统录音" : "本地网络")}”里{after}"
            + (shows ? "列表里没有它，就把访达里选中的 MonitorSwitch 拖进去；有它却不起作用，先用“−”删掉再拖。" : "");
    }

    private async Task AskPermissionOfAsync(Peer peer, string permission)
    {
        Status.Text = $"正在请 {peer.Name} 申请{Permission.NameOf(permission)}…";
        Status.Text = (await AskTabletAsync(peer, TabletAction.Ask, permission)).Problem;
    }

    private static Button PermissionButton(string permission, string hint, Action ask)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = $"⚠  {Permission.ProblemOf(permission)}，点这里{(permission == Permission.Remote ? "还给本机" : Permission.IsDriver(permission) ? "安装" : permission == Permission.Size ? "设置" : "申请")}", FontSize = 11, TextWrapping = TextWrapping.Wrap },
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
                else Status.Text = AskPermission(permission);
            }));
    }
}
