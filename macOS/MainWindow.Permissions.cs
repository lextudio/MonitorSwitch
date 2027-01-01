using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorSwitch.Mac;

/// <summary>What macOS has to allow before this program can do its work.</summary>
internal static class Permission
{
    /// <summary>To record the screen that is made for a tablet.</summary>
    public const string Screen = "screen";
    /// <summary>To find the tablets and the other computers.</summary>
    public const string Network = "network";

    public static string NameOf(string permission) => permission == Screen ? "录屏权限" : "本地网络权限";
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
        if (!OperatingSystem.IsMacOS()) return found;
        if (tabletFinder?.IsRefused == true) found.Add(Permission.Network);
        // Only who has a tablet needs to record.
        if ((tablets.Count > 0 || settings.TabletInUse != null) && !ScreenAllowed()) found.Add(Permission.Screen);
        return found;
    }

    private void WatchPermissions()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => LookAtPermissions();
        timer.Start();
        LookAtPermissions();
    }

    private void LookAtPermissions()
    {
        var now = FindMissing();
        if (now.SequenceEqual(missing)) return;
        missing = now;
        peers?.Update(now: true);
        Render();
    }

    /// <summary>Asks macOS for a permission, which shows its question only once; after that the page of the settings opens.</summary>
    private string AskPermission(string permission)
    {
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
            Content = new TextBlock { Text = $"⚠  缺{Permission.NameOf(permission)}，点这里申请", FontSize = 11, TextWrapping = TextWrapping.Wrap },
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
            PermissionList.Children.Add(PermissionButton(permission, permission == Permission.Screen ? "没有它，画面送不到平板。" : "没有它，找不到平板和其他电脑。", () => Status.Text = AskPermission(permission)));
    }
}
