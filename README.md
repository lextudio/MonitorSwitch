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

## The window for Windows and macOS

The OpenAvalon WPF app in `macOS/` is one window for both systems. It shows each display with its inputs and the devices on them: click a device to switch to it, right click to edit or remove it.

```sh
dotnet build macOS/MonitorSwitch.Mac.csproj
dotnet run --project macOS/MonitorSwitch.Mac.csproj
```

- **Windows** talks DDC/CI itself, with the same code as the tray tool, and lists the inputs the monitor reports. A minimized window goes to the tray; click the icon to bring it back.
- **macOS (Apple Silicon)** uses [m1ddc](https://github.com/waydabber/m1ddc), so install it with `brew install m1ddc`. A compatible display connection is required; support depends on the monitor, Mac, adapter and port. Intel Macs are not supported by m1ddc. The initial HDMI 1, HDMI 2 and DisplayPort 1 entries are common codes, not a list of ports detected on your monitor. For supported inactive displays, m1ddc's `display list all detailed` can show serial selectors such as `serial=...`.

DDC/CI has to be turned on in the monitor. Device names and types are stored locally for each display. A successful command means it was sent, not that the monitor stayed on that input. Once switched away, a display can disappear from the list; use the monitor controls or another computer to switch back.

The global shortcut and start-at-login are only in the Windows tray tool. OpenAvalon is a preview dependency and requires NuGet access to restore.

Local-network peer discovery and synchronized switching are not implemented yet; device names and types are local labels only.

`macOS/SignalRecovery` is an experimental recovery-helper prototype. It is not exposed in the app and has not been tested with a real display interruption. It uses a private macOS API, and display restoration is not guaranteed.
