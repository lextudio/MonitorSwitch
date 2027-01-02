using System.Windows;
#if DEBUG
using LeXtudio.DevFlow.Agent.Wpf;
#endif

namespace MonitorSwitch.Mac;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Started as administrator for this only, without a window.
        if (e.Args is [WindowsDriver.SizeArgument, var size]) System.Environment.Exit(WindowsDriver.SetSize(size));
        if (e.Args is [WindowsSession.ReturnArgument]) System.Environment.Exit(WindowsSession.Return());
        if (e.Args is [Diagnostics.Argument, var name]) System.Environment.Exit(System.Threading.Tasks.Task.Run(() => Diagnostics.PrintAsync(name)).GetAwaiter().GetResult());
        Diagnostics.Start();
        base.OnStartup(e);
#if DEBUG
        if (System.Environment.GetEnvironmentVariable("MONITORSWITCH_DEVFLOW") == "1")
            this.AddWpfDevFlowAgent();
#endif
    }
}
