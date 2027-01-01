using System.Windows;
#if DEBUG
using LeXtudio.DevFlow.Agent.Wpf;
#endif

namespace MonitorSwitch.Mac;

public partial class App : Application
{
#if DEBUG
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (System.Environment.GetEnvironmentVariable("MONITORSWITCH_DEVFLOW") == "1")
            this.AddWpfDevFlowAgent();
    }
#endif
}
