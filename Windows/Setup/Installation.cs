using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using static MonitorSwitch.Setup.Language;

namespace MonitorSwitch.Setup;

/// <summary>
/// The installed program. It lies in a folder of the user, needs no administrator, and can change its own files there: the updates
/// that computers hand to each other go on working.
/// </summary>
internal static class Installation
{
    private const string Latest = "https://api.github.com/repos/lextudio/MonitorSwitch/releases/latest", Archive = "MonitorSwitch-win.zip";
    private const string Program = "MonitorSwitch.Mac.exe", Library = "MonitorSwitch.Mac.dll";
    // For tests: a suffix gives the installation a folder, a shortcut and a registry key of its own.
    private static readonly string Name = "MonitorSwitch" + Environment.GetEnvironmentVariable("MONITORSWITCH_SETUP_SUFFIX");
    private static readonly string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Name;
    private static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
    public static bool Exists => File.Exists(Path.Combine(Folder, Library));

    public static bool HasRuntime
    {
        get
        {
            string shared = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"), "shared", "Microsoft.NETCore.App");
            return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.*").Any();
        }
    }

    /// <param name="archive">The zip; null downloads the one of the latest release.</param>
    /// <param name="report">Gets what happens, and the percentage of the download or -1.</param>
    public static void Install(string? archive, Action<string, int> report)
    {
        string work = Path.Combine(Path.GetTempPath(), "MonitorSwitch-setup-" + Environment.ProcessId);
        string fresh = Folder + ".new", old = Folder + ".old";
        // The folder is replaced as a whole, so it must not be one with something else in it.
        if (!Exists && Directory.Exists(Folder) && Directory.EnumerateFileSystemEntries(Folder).Any())
            throw new InvalidOperationException(Say($"There are other files in {Folder}. Nothing was installed. Move them away first.", Folder + " 里有别的文件，没有安装。请先移走它们。", $"{Folder} 裡有其他檔案，沒有安裝。請先移走它們。"));
        try
        {
            Directory.CreateDirectory(work);
            archive ??= Download(work, report);
            report(Say("Unpacking…", "正在解压…", "正在解壓縮…"), -1);
            Delete(fresh);
            ZipFile.ExtractToDirectory(archive, work); // refuses names that lead out of the folder
            string source = Path.Combine(work, "MonitorSwitch");
            if (!File.Exists(Path.Combine(source, Library)) || !File.Exists(Path.Combine(source, Program))) throw new InvalidDataException(Say("MonitorSwitch is not in the package.", "安装包里没有 MonitorSwitch。", "安裝套件裡沒有 MonitorSwitch。"));
            Directory.CreateDirectory(Path.GetDirectoryName(Folder)!);
            Copy(source, fresh);
            File.Copy(Environment.ProcessPath!, Path.Combine(fresh, "Setup.exe"));

            report(Say("Installing…", "正在安装…", "正在安裝…"), -1);
            Close();
            Delete(old);
            bool had = Directory.Exists(Folder);
            if (had) Directory.Move(Folder, old);
            try { Directory.Move(fresh, Folder); }
            catch (Exception) when (had) { Directory.Move(old, Folder); throw; }
            try { Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* goes with the next installation */ }

            ShellLink.Create(Shortcut, Path.Combine(Folder, Program), Folder);
            // No version: the updates from other computers would make it wrong.
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("DisplayName", Name);
            key.SetValue("Publisher", "LeXtudio Inc.");
            key.SetValue("InstallLocation", Folder);
            key.SetValue("DisplayIcon", Path.Combine(Folder, Program));
            key.SetValue("URLInfoAbout", "https://github.com/lextudio/MonitorSwitch");
            key.SetValue("UninstallString", $"\"{Path.Combine(Folder, "Setup.exe")}\" /uninstall");
            key.SetValue("QuietUninstallString", $"\"{Path.Combine(Folder, "Setup.exe")}\" /uninstall /S");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        finally
        {
            try { Delete(work); Delete(fresh); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Remove()
    {
        Close();
        // The Setup.exe that started this copy may need a moment to end.
        for (int i = 0; ; i++)
        {
            try { Delete(Folder); break; }
            catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
        File.Delete(Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
    }

    public static void RunCopy(string arguments)
    {
        string copy = Path.Combine(Path.GetTempPath(), $"MonitorSwitch-uninstall-{Environment.ProcessId}.exe");
        File.Copy(Environment.ProcessPath!, copy, true);
        Process.Start(new ProcessStartInfo(copy, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })!.Dispose();
    }

    public static void Start() => Process.Start(new ProcessStartInfo(Path.Combine(Folder, Program)) { UseShellExecute = true, WorkingDirectory = Folder })?.Dispose();

    /// <summary>Asks the installed program to end, as its close button does. Copies in other folders are left alone.</summary>
    private static void Close()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Program)))
            using (process)
            {
                try
                {
                    if (!string.Equals(Path.GetDirectoryName(process.MainModule?.FileName), Folder, StringComparison.OrdinalIgnoreCase)) continue;
                    process.CloseMainWindow();
                    if (!process.WaitForExit(20_000)) throw new InvalidOperationException(Say("MonitorSwitch is still running. Close it first, then try again.", "MonitorSwitch 还在运行。请先关闭它，再试一次。", "MonitorSwitch 還在執行。請先關閉它，再試一次。"));
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException && process.HasExited) { }
            }
    }

    private static string Download(string folder, Action<string, int> report)
    {
        report(Say("Looking for the latest version…", "正在查找最新版…", "正在尋找最新版…"), -1);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MonitorSwitch-Setup");
        try
        {
            using var release = JsonDocument.Parse(http.GetStringAsync(Latest).GetAwaiter().GetResult());
            string version = release.RootElement.GetProperty("tag_name").GetString()!;
            var asset = release.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(item => item.GetProperty("name").GetString() == Archive);
            if (asset.ValueKind != JsonValueKind.Object || asset.GetProperty("digest").GetString() is not { } digest || !digest.StartsWith("sha256:"))
                throw new InvalidDataException(Say($"{version} has no package for Windows.", $"{version} 没有 Windows 安装包。", $"{version} 沒有 Windows 安裝套件。"));

            string file = Path.Combine(folder, Archive);
            using (var response = http.GetAsync(asset.GetProperty("browser_download_url").GetString(), HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0, got = 0;
                using var from = response.Content.ReadAsStream();
                using var to = File.Create(file);
                var part = new byte[1 << 20];
                for (int read; (read = from.Read(part)) > 0; report(Say($"Downloading {version}…", $"正在下载 {version}…", $"正在下載 {version}…"), total > 0 ? (int)(got * 100 / total) : -1)) { to.Write(part, 0, read); got += read; }
            }
            using var check = File.OpenRead(file);
            if (!Convert.ToHexString(SHA256.HashData(check)).Equals(digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Say("The download is not complete. Try again.", "下载的文件不完整，请再试一次。", "下載的檔案不完整，請再試一次。"));
            return file;
        }
        catch (HttpRequestException ex) { throw new InvalidOperationException(Say("Could not download from GitHub. Check the network.\n" + ex.Message, "不能从 GitHub 下载，请检查网络。\n" + ex.Message, "無法從 GitHub 下載，請檢查網路。\n" + ex.Message), ex); }
    }

    // Not moved: the folder for temporary files can be on another drive.
    private static void Copy(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void Delete(string folder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
}
