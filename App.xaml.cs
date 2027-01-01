using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace MonitorSwitch;

/// <summary>A tray icon only: double click or Ctrl+Alt+M shows the Mac, the menu lists every input.</summary>
public partial class App : Application
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "MonitorSwitch";
    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName, "mac-input.txt");

    private Mutex? single;
    private Forms.NotifyIcon? tray;
    private HwndSource? hotKeyWindow;
    private uint macInput = 0x12; // HDMI 2
    private System.Collections.Generic.List<MonitorInfo> lastSeen = new();

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        single = new Mutex(true, @"Local\MonitorSwitch", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }

        if (File.Exists(SettingsFile) && uint.TryParse(File.ReadAllText(SettingsFile), out uint saved))
            macInput = saved;

        tray = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        tray.DoubleClick += (_, _) => SwitchToMac();
        RegisterMacHotKey();
        await RebuildMenuAsync();
    }

    // The frame of the size the taskbar draws at the current scale.
    private static System.Drawing.Icon LoadIcon()
    {
        using Stream stream = typeof(App).Assembly.GetManifestResourceStream("MonitorSwitch.ico")!;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        if (hotKeyWindow != null)
        {
            UnregisterHotKey(hotKeyWindow.Handle, 1);
            hotKeyWindow.Dispose();
        }
        tray?.Dispose();
        single?.Dispose();
    }

    // Talking DDC/CI takes up to some seconds, so it never runs on the UI thread.
    private async Task RebuildMenuAsync()
    {
        var monitors = await Task.Run(Ddc.Query);
        // A monitor showing another input may stop answering. Keep the last list then, so the menu stays usable.
        if (monitors.Count > 0)
            lastSeen = monitors;
        else
            monitors = lastSeen;
        var menu = tray!.ContextMenuStrip!;
        menu.Items.Clear();
        tray.Text = $"切换到 Mac：{Ddc.InputName(macInput)}（双击或 Ctrl+Alt+M）";

        menu.Items.Add($"切换到 Mac（{Ddc.InputName(macInput)}）", null, (_, _) => SwitchToMac());
        menu.Items.Add(new Forms.ToolStripSeparator());

        foreach (var monitor in monitors)
        {
            var title = new Forms.ToolStripMenuItem(monitor.Name) { Enabled = false };
            menu.Items.Add(title);
            foreach (uint input in monitor.Inputs)
            {
                var item = new Forms.ToolStripMenuItem(Ddc.InputName(input)) { Checked = input == monitor.Current };
                int index = monitor.Index;
                item.Click += async (_, _) => await SwitchAsync(index, input);
                menu.Items.Add(item);
            }
        }
        if (monitors.Count == 0)
            menu.Items.Add(new Forms.ToolStripMenuItem("没有支持 DDC/CI 的显示器") { Enabled = false });

        menu.Items.Add(new Forms.ToolStripSeparator());
        var mac = new Forms.ToolStripMenuItem("Mac 接在哪个口");
        foreach (uint input in monitors.Count > 0 ? monitors[0].Inputs : new[] { 0x0Fu, 0x11u, 0x12u })
        {
            var item = new Forms.ToolStripMenuItem(Ddc.InputName(input)) { Checked = input == macInput };
            item.Click += async (_, _) =>
            {
                macInput = input;
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
                File.WriteAllText(SettingsFile, input.ToString());
                await RebuildMenuAsync();
            };
            mac.DropDownItems.Add(item);
        }
        menu.Items.Add(mac);

        var startup = new Forms.ToolStripMenuItem("开机启动") { Checked = StartsWithWindows() };
        startup.Click += (_, _) =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startup.Checked)
                key.DeleteValue(AppName, false);
            else
                key.SetValue(AppName, $"\"{Environment.ProcessPath}\"");
            startup.Checked = !startup.Checked;
        };
        menu.Items.Add(startup);
        menu.Items.Add("刷新", null, async (_, _) => await RebuildMenuAsync());
        menu.Items.Add("退出", null, (_, _) => Shutdown());
    }

    private static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(AppName) != null;
    }

    private async void SwitchToMac() => await SwitchAsync(0, macInput);

    private async Task SwitchAsync(int monitorIndex, uint input)
    {
        if (!await Task.Run(() => Ddc.SetInput(monitorIndex, input)))
        {
            tray!.ShowBalloonTip(5000, "切换失败", "显示器没有接受指令。", Forms.ToolTipIcon.Warning);
            return;
        }
        // A monitor goes back by itself from an input without a signal, so read what it really shows.
        await Task.Delay(4000);
        await RebuildMenuAsync();
    }

    private void RegisterMacHotKey()
    {
        const uint alt = 0x1, control = 0x2, noRepeat = 0x4000;
        hotKeyWindow = new HwndSource(new HwndSourceParameters(AppName) { Width = 0, Height = 0, WindowStyle = 0 });
        hotKeyWindow.AddHook((IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (message == 0x0312) // WM_HOTKEY
            {
                SwitchToMac();
                handled = true;
            }
            return IntPtr.Zero;
        });
        // Another program may own the combination; the menu and the double click still work then.
        RegisterHotKey(hotKeyWindow.Handle, 1, control | alt | noRepeat, 'M');
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
