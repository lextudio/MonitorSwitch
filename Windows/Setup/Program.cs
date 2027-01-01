// Installs MonitorSwitch for the user who runs it, and removes it again. A smaller relative of lextudio/opendevelop-setup.
using MonitorSwitch.Setup;

bool silent = args.Contains("/S");
string? After(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
try
{
    if (Environment.OSVersion.Version.Build < 22000) throw new InvalidOperationException("需要 Windows 11。");
    if (args.Contains("/uninstall"))
    {
        if (!Installation.Exists) throw new InvalidOperationException("这台电脑上没有安装 MonitorSwitch。");
        if (!silent && !Window.Ask("删除 MonitorSwitch？", "会删除 " + Installation.Folder + " 里的程序。\n你的设置和配对会保留。")) return 0;
        // An .exe cannot delete itself, so a copy outside the folder does it.
        if (!args.Contains("/copied")) Installation.RunCopy("/uninstall /copied /S" + (silent ? "" : " /tell"));
        else
        {
            Installation.Remove();
            if (args.Contains("/tell")) Window.Tell("MonitorSwitch 已删除", "你的设置和配对还在，重新安装后可以继续用。");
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
    if (!silent || args.Contains("/tell")) Window.Tell("没有完成", ex.Message, isError: true);
    return 1;
}
