using System.Diagnostics;
using System.Runtime.InteropServices;
using static MonitorSwitch.Setup.Language;

namespace MonitorSwitch.Setup;

/// <summary>The window: Windows' own TaskDialog, which goes from the question to the progress and to the result.</summary>
internal static unsafe class Window
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct Button { public int Id; public char* Text; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Page // TASKDIALOGCONFIG
    {
        public uint Size; public nint Parent, Instance; public uint Flags, CommonButtons;
        public char* Title; public nint Icon; public char* Heading, Content;
        public uint ButtonCount; public Button* Buttons; public int DefaultButton;
        public uint RadioCount; public Button* Radios; public int DefaultRadio;
        public char* Verification, Expanded, ExpandedLabel, CollapsedLabel;
        public nint FooterIcon; public char* Footer;
        public delegate* unmanaged<nint, uint, nuint, nint, nint, int> Callback; public nint Data; public uint Width;
    }
    [DllImport("comctl32")] private static extern int TaskDialogIndirect(Page* page, int* button, int* radio, int* verification);
    [DllImport("user32")] private static extern nint SendMessageW(nint window, uint message, nuint w, nint l);

    private const uint Links = 1, Cancelable = 8, Progress = 0x200, Timer = 0x800, Minimizable = 0x8000;
    private const uint Navigate = 0x465, Marquee = 0x467, Position = 0x46A, MarqueeOn = 0x46B, SetText = 0x46C;
    private const uint Ok = 1, Yes = 2, No = 4, Cancel = 8, Close = 0x20;
    private const nint WarningIcon = 0xFFFF, ErrorIcon = 0xFFFE, InfoIcon = 0xFFFD;
    private const int InstallButton = 100, StartButton = 101;
    private const string RuntimePage = "https://dotnet.microsoft.com/download/dotnet/10.0";

    // Written by the installing thread and read by the window's timer.
    private static readonly Lock gate = new();
    private static string text = "";
    private static int percent = -1;
    private static bool finished;
    private static Exception? failure;

    private static bool working;
    private static string shownText = "";
    private static int shownPercent = -2, result = 1;

    public static int Install()
    {
        var first = Make(Cancelable | Links, Say(Installation.Exists ? "Update MonitorSwitch" : "Install MonitorSwitch", Installation.Exists ? "更新 MonitorSwitch" : "安装 MonitorSwitch", Installation.Exists ? "更新 MonitorSwitch" : "安裝 MonitorSwitch"),
            Say("Downloads the latest version from GitHub and installs it for you only, without an administrator.\n\nFolder: " + Installation.Folder + (Installation.Exists ? "\nA running MonitorSwitch is closed first. Settings and pairings stay." : ""), "从 GitHub 下载最新版，只安装给你自己，不需要管理员。\n\n文件夹：" + Installation.Folder + (Installation.Exists ? "\n正在运行的 MonitorSwitch 会先关闭。设置和配对会保留。" : ""), "從 GitHub 下載最新版，只安裝給你自己，不需要系統管理員。\n\n資料夾：" + Installation.Folder + (Installation.Exists ? "\n執行中的 MonitorSwitch 會先關閉。設定和配對會保留。" : "")),
            Cancel, (InstallButton, Say("Install", "安装", "安裝")));
        AddRuntimeHint(first);
        int button;
        Marshal.ThrowExceptionForHR(TaskDialogIndirect(first, &button, null, null));
        return result;
    }

    public static bool Ask(string heading, string content) => Show(Make(Cancelable, heading, content, Yes | No, icon: InfoIcon)) == 6;
    public static void Tell(string heading, string content, bool isError = false) => Show(Make(Cancelable, heading, content, Close, icon: isError ? ErrorIcon : InfoIcon));

    private static int Show(Page* page) { int button; return TaskDialogIndirect(page, &button, null, null) == 0 ? button : 0; }

    private static void AddRuntimeHint(Page* page)
    {
        if (Installation.HasRuntime) return;
        page->Footer = Text(Say($"The .NET 10 Runtime (x64) is needed too. <a href=\"{RuntimePage}\">Download it</a>", $"还需要 .NET 10 运行时（x64）。<a href=\"{RuntimePage}\">去下载</a>", $"還需要 .NET 10 執行階段（x64）。<a href=\"{RuntimePage}\">前往下載</a>"));
        page->FooterIcon = WarningIcon;
    }

    // The pages live as long as the program, which ends with its window.
    private static char* Text(string value) => (char*)Marshal.StringToHGlobalUni(value);
    private static Page* Make(uint flags, string heading, string content, uint common, (int Id, string Text)? button = null, nint icon = 0)
    {
        var page = (Page*)NativeMemory.AllocZeroed((nuint)sizeof(Page));
        (page->Size, page->Flags, page->CommonButtons, page->Icon, page->Width) = ((uint)sizeof(Page), flags | Minimizable, common, icon, 240);
        page->Title = Text("MonitorSwitch");
        page->Heading = Text(heading);
        page->Content = Text(content);
        page->Callback = &Happened;
        if (button is { } own)
        {
            page->Buttons = (Button*)NativeMemory.AllocZeroed((nuint)sizeof(Button));
            page->Buttons->Text = Text(own.Text);
            (page->Buttons->Id, page->ButtonCount, page->DefaultButton) = (own.Id, 1, own.Id);
        }
        return page;
    }

    private static void Go(nint window, Page* page) => SendMessageW(window, Navigate, 0, (nint)page);

    [UnmanagedCallersOnly]
    private static int Happened(nint window, uint what, nuint w, nint l, nint data)
    {
        const uint navigated = 1, clicked = 2, link = 3, timer = 4;
        const int keepOpen = 1;
        try
        {
            switch (what)
            {
                case clicked when (int)w == InstallButton:
                    Work();
                    Go(window, Make(Progress | Timer, Say("Installing MonitorSwitch", "正在安装 MonitorSwitch", "正在安裝 MonitorSwitch"), "…", 0));
                    return keepOpen;
                case clicked when (int)w == StartButton: Installation.Start(); return 0;
                case clicked when working: return keepOpen;
                case navigated when working:
                    SendMessageW(window, Marquee, 1, 0);
                    SendMessageW(window, MarqueeOn, 1, 30);
                    break;
                case link: Process.Start(new ProcessStartInfo(new string((char*)l)) { UseShellExecute = true })?.Dispose(); break;
                case timer when working: Follow(window); break;
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); } // must not reach Windows
        return 0;
    }

    private static void Work()
    {
        (working, finished, failure, shownText, shownPercent, percent) = (true, false, null, "", -2, -1);
        new Thread(() =>
        {
            Exception? problem = null;
            try { Installation.Install(null, (what, part) => { lock (gate) (text, percent) = (what, part); }); }
            catch (Exception ex) { problem = ex; }
            lock (gate) (failure, finished) = (problem, true);
        }) { IsBackground = true }.Start();
    }

    private static void Follow(nint window)
    {
        string now;
        int part;
        bool isOver;
        lock (gate) (now, part, isOver) = (text, percent, finished);
        if (isOver)
        {
            working = false;
            result = failure == null ? 0 : 1;
            var last = failure == null ? Make(Cancelable | Links, Say("MonitorSwitch is installed", "MonitorSwitch 已安装", "MonitorSwitch 已安裝"), Say("It is in the Start menu. Paired computers update each other.", "以后可以从“开始”菜单打开。已配对的电脑会互相更新。", "以後可以從「開始」功能表開啟。已配對的電腦會互相更新。"), Close, (StartButton, Say("Open MonitorSwitch", "打开 MonitorSwitch", "開啟 MonitorSwitch")))
                : Make(Cancelable, Say("It was not installed", "没有安装成功", "沒有安裝成功"), failure.Message, Close, (InstallButton, Say("Try again", "再试一次", "再試一次")), ErrorIcon);
            if (failure == null) AddRuntimeHint(last);
            Go(window, last);
            return;
        }
        if (part >= 0 != shownPercent >= 0)
        {
            SendMessageW(window, MarqueeOn, part < 0 ? 1u : 0u, 30);
            SendMessageW(window, Marquee, part < 0 ? 1u : 0u, 0);
        }
        if (part != shownPercent && part >= 0) SendMessageW(window, Position, (nuint)part, 0);
        shownPercent = part;
        if (now == shownText) return;
        shownText = now;
        fixed (char* shown = now) SendMessageW(window, SetText, 0, (nint)shown);
    }
}
