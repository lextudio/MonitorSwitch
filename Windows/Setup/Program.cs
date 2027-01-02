// Installs MonitorSwitch for the user who runs it, and removes it again. A smaller relative of lextudio/opendevelop-setup.
using MonitorSwitch.Setup;
using static MonitorSwitch.Setup.Language;

bool silent = args.Contains("/S");
string? After(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
try
{
    if (Environment.OSVersion.Version.Build < 22000) throw new InvalidOperationException(Say("This needs Windows 11.", "需要 Windows 11。", "需要 Windows 11。"));
    if (args.Contains("/uninstall"))
    {
        if (!Installation.Exists) throw new InvalidOperationException(Say("MonitorSwitch is not installed on this computer.", "这台电脑上没有安装 MonitorSwitch。", "這台電腦上沒有安裝 MonitorSwitch。"));
        if (!silent && !Window.Ask(Say("Remove MonitorSwitch?", "删除 MonitorSwitch？", "要移除 MonitorSwitch 嗎？"), Say($"This deletes the program in {Installation.Folder}.\nYour settings and pairings stay.", "会删除 " + Installation.Folder + " 里的程序。\n你的设置和配对会保留。", $"會刪除 {Installation.Folder} 裡的程式。\n你的設定和配對會保留。"))) return 0;
        // An .exe cannot delete itself, so a copy outside the folder does it.
        if (!args.Contains("/copied")) Installation.RunCopy("/uninstall /copied /S" + (silent ? "" : " /tell"));
        else
        {
            Installation.Remove();
            if (args.Contains("/tell")) Window.Tell(Say("MonitorSwitch is removed", "MonitorSwitch 已删除", "MonitorSwitch 已移除"), Say("Your settings and pairings are still there for the next installation.", "你的设置和配对还在，重新安装后可以继续用。", "你的設定和配對還在，重新安裝後可以繼續用。"));
        }
        return 0;
    }
    if (!silent) return Window.Install();
    // For tests and scripts: /S installs without a window; /P <zip> takes a file instead of the latest release.
    Installation.Install(After("/P"), (text, _) => Console.WriteLine(text));
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    if (!silent || args.Contains("/tell")) Window.Tell(Say("Not finished", "没有完成", "沒有完成"), ex.Message, isError: true);
    return 1;
}
