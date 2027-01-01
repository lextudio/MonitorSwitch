using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MonitorSwitch.Mac;

/// <summary>On Windows a minimized window leaves the taskbar for an icon in the tray; a click on the icon brings it back.</summary>
internal sealed class WindowsTray
{
    private const int TrayMessage = 0x8001; // WM_APP + 1
    private readonly Window window;
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private IconData icon;
    private WindowState shownState;
    private bool inTray;

    /// <summary>Call it once the window has its handle.</summary>
    public static void Attach(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        IntPtr handle = new WindowInteropHelper(window).Handle;
        // Without the messages of the icon a hidden window could not come back: it minimizes as usual then.
        if (HwndSource.FromHwnd(handle) is { } source) _ = new WindowsTray(window, handle, source);
    }

    private WindowsTray(Window window, IntPtr handle, HwndSource source)
    {
        this.window = window;
        shownState = window.WindowState;
        ExtractIconEx(Environment.ProcessPath!, 0, IntPtr.Zero, out IntPtr small, 1);
        icon = new IconData { Size = Marshal.SizeOf<IconData>(), Window = handle, Id = 1, Flags = 1 | 2 | 4, Message = TrayMessage, Icon = small, Tip = "MonitorSwitch", Info = "", InfoTitle = "" };
        source.AddHook(OnMessage);
        window.StateChanged += (_, _) => OnStateChanged();
        window.Closed += (_, _) =>
        {
            if (inTray) Shell_NotifyIcon(2, ref icon);
            DestroyIcon(small);
        };
    }

    private void OnStateChanged()
    {
        if (window.WindowState != WindowState.Minimized) shownState = window.WindowState;
        else if (!inTray && Shell_NotifyIcon(0, ref icon))
        {
            inTray = true;
            window.Hide();
        }
    }

    private IntPtr OnMessage(IntPtr handle, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == TrayMessage && (int)l is 0x0202 or 0x0205) // either button released
        {
            handled = true;
            Restore();
        }
        else if (inTray && (uint)message == taskbarCreated)
            Shell_NotifyIcon(0, ref icon); // Explorer has started again and lost the icon.
        return IntPtr.Zero;
    }

    private void Restore()
    {
        if (!inTray) return;
        inTray = false;
        WindowState state = shownState;
        window.Show();
        window.WindowState = state;
        window.Activate();
        Shell_NotifyIcon(2, ref icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public IntPtr Window;
        public uint Id, Flags, Message;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint action, ref IconData data);
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
}
