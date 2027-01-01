# MonitorSwitch

Switches a monitor that several computers share to another input (HDMI, DisplayPort, …), without touching the monitor's buttons. It runs on Windows and macOS. The window is in Chinese.

It draws each display with its inputs and the computers on them. Click a computer to show it, right click to edit or remove it. Computers in the same local network that run MonitorSwitch find each other and fill in their names and systems by themselves.

## Install

1. Install the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Download the zip from [Releases](https://github.com/lextudio/MonitorSwitch/releases) and unpack it to a folder of your own, where the program may change its files. It is the same zip for every system.
3. Start it:
   - **Windows:** `MonitorSwitch.Mac.exe`
   - **macOS (Apple Silicon):** `brew install m1ddc`, then `dotnet MonitorSwitch.Mac.dll`

DDC/CI has to be supported by the monitor and turned on in its own menu.

Version 1.2.1 was tested on Windows. On macOS, 1.2.0 was run on a MacBook Pro without a monitor: finding the other computers and pairing work, switching a monitor from a Mac has not been tested yet.

## Good to know

- **Windows** lists the inputs the monitor reports. A minimized window goes to the tray; click the icon to bring it back.
- **macOS** uses [m1ddc](https://github.com/waydabber/m1ddc). Whether it works depends on the monitor, Mac, adapter and port; Intel Macs are not supported. The first HDMI 1, HDMI 2 and DisplayPort 1 entries are common codes, not ports detected on your monitor.
- A successful command means it was sent, not that the monitor stayed on that input. Some monitors return by themselves when the chosen input has no signal.
- Once switched away, a display can disappear from the list. Use the monitor's buttons or MonitorSwitch on the other computer to switch back.

## The local network

While `局域网发现` is on, the computer announces itself every 10 seconds by UDP multicast (239.255.77.83, port 47823, this network only). Everybody in the network can read what it says:

- the name, system and kind of the computer, and its MonitorSwitch version
- for each display: maker, week and year of manufacture, a hash of the serial number, and the input this computer uses
- a random id, the public key and the port for updates

Nothing proves who sent such a message, so it can only put names into the picture. No message can switch a display. Turn `局域网发现` off to send and receive nothing.

### Updates from computer to computer

A paired computer with a newer version hands it to the others, without a download from the internet. To pair two computers:

1. Click one of them in the list on the other, and the other way round, so that both show their codes.
2. Type the 12 digits of one of them into the other. Once is enough: both are then paired with each other.

Pairings spread: when A is paired with B, and B with C, then A and C are paired too, as soon as they have seen B. Unpairing a computer counts for the computer where you do it, and others cannot bring it back there. The code is used up by a pairing and is never sent over the network.

From then on every computer takes newer versions by itself and restarts. It asks only for the files that differ, checks the signature of the paired computer and the hash of every file, and goes back to the old version when the new one does not start. Windows and macOS use the same files, except for the small Windows starter, which is never replaced. Updates are signed but not encrypted.

Pair only computers you trust: every paired computer, and every computer paired with it, can install a program on this one.

## Build

```sh
dotnet build macOS/MonitorSwitch.Mac.csproj -c Release
```

OpenAvalon, which brings WPF to macOS, is a preview dependency and comes from NuGet. Raise `Version` in the project file with every release, or the other computers see no update.

`macOS/SignalRecovery` is an experimental recovery-helper prototype. It is not used by the app and has not been tested with a real display interruption. It uses a private macOS API, and display restoration is not guaranteed.

## The small tray tool for Windows

The project in the root folder is an older tool with a tray menu only, for a monitor shared by a Windows PC and a Mac. It needs the .NET 10 Desktop Runtime. Build it with `dotnet build -c Release`.

- Double click the tray icon, or press **Ctrl+Alt+M**: show the Mac (HDMI 2 until you choose another input).
- Right click: choose any input, set which one the Mac is connected to, start with Windows, refresh, exit.

## 中文说明

多台电脑共用一台显示器时，用它切换显示器的信号源，不用去按显示器上的按钮。Windows 和 Mac 用同一个安装包。

1. 安装 [.NET 10 运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 从 [Releases](https://github.com/lextudio/MonitorSwitch/releases) 下载 zip，解压到自己的文件夹。
3. Windows 运行 `MonitorSwitch.Mac.exe`；Mac（Apple 芯片）先 `brew install m1ddc`，再运行 `dotnet MonitorSwitch.Mac.dll`。

- 点击图里的电脑切换画面，右键编辑或删除。显示器要支持并打开 DDC/CI。
- 同一局域网里运行 MonitorSwitch 的电脑会互相发现，自动填好机器名和系统。可以用“局域网发现”关掉。
- 在一台上输入另一台的配对码，两台就互相配对；A 和 B、B 和 C 配对后，A 和 C 也自动配对。一台更新了，其他的直接从它那里取新版，自动更新并重启。只和你信任的电脑配对。
- 1.2.1 在 Windows 上测试过。Mac 上运行过 1.2.0，能发现其他电脑并配对；从 Mac 切换显示器还没有测试过。

## License

[MIT](LICENSE)
