# MonitorSwitch

A small Windows tray tool that switches a monitor to another input (HDMI, DisplayPort, …) without touching the monitor's buttons.
It was made for a monitor shared by a Windows PC and a Mac. The menu is in Chinese.

- Double click the tray icon, or press **Ctrl+Alt+M**: show the Mac.
- Right click: choose any input the monitor reports, set which input the Mac is connected to, start with Windows, refresh, exit.

The Mac is expected on HDMI 2 until you choose another input in the menu (`Mac 接在哪个口`).

## Requirements

- Windows with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- A monitor that supports DDC/CI, with DDC/CI turned on in its own menu

## Build

```powershell
dotnet build -c Release
```

The program is then `bin\Release\net10.0-windows\MonitorSwitch.exe`.

## Good to know

- The tool only switches away from this PC. To come back, use the monitor's buttons or a similar tool on the other computer.
- With several monitors, the double click and the hotkey switch the first one that Windows lists.
- Some monitors return by themselves when the chosen input has no signal.

## 中文说明

Windows 托盘小工具，用来切换显示器的信号源，不用去按显示器上的按钮。适合 Windows 电脑和 Mac 共用一台显示器。

- 双击托盘图标，或按 **Ctrl+Alt+M**：切换到 Mac。
- 右键菜单：切换到任意输入口、设置 Mac 接在哪个口（默认 HDMI 2）、开机启动、刷新、退出。

需要 .NET 10 桌面运行时，显示器要支持并打开 DDC/CI。切走之后，要用显示器按钮或另一台电脑上的类似工具切回来。

## License

[MIT](LICENSE)
