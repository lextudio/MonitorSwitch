# MonitorSwitch

Switches a monitor that several computers share to another input (HDMI, DisplayPort, …), without touching the monitor's buttons. It runs on Windows and macOS. A computer can also use an iPad as one more screen, and the computers hand it to each other like a monitor. The window is in English, Simplified or Traditional Chinese: it follows the system, and the button at its lower left chooses another language.

One picture has all screens and all computers. The wires of each screen have its color, and the one in use is thick. The computers are in the middle, the displays above and the iPads below; drag a screen to put it elsewhere. With three screens or more only the wires in use are drawn, and pointing at a screen or a computer shows the others. Click a wire, or the label at its end, to switch that screen only; click a computer to give it every screen it is connected to. Right click a label to edit or remove it, and a display to add an input. Computers in the same local network that run MonitorSwitch find each other and fill in their names and systems by themselves.

## Install

1. Install the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Get the file for your system from [Releases](https://github.com/lextudio/MonitorSwitch/releases):
   - **Windows 11:** run `MonitorSwitch-setup.exe`. It installs the latest version for you alone, without an administrator, and adds it to the Start menu.
   - **macOS (Apple Silicon):** open `MonitorSwitch-macos.dmg` and drag MonitorSwitch to Applications. Only a Mac that has to switch a display by itself needs `brew install m1ddc`, see below.

Both keep the program in a folder of your own (`%LOCALAPPDATA%\Programs\MonitorSwitch`, `~/Library/Application Support/MonitorSwitch/program`), where the updates from your other computers can change it. `MonitorSwitch-win.zip` is what the Windows setup downloads; you can also unpack it yourself and run `MonitorSwitch.Mac.exe`.
DDC/CI has to be supported by the monitor and turned on in its own menu.

Version 1.3.0 was tested on Windows, with several copies of the program that played the other computers. On Macs, finding the other computers, pairing and updates have worked since 1.2.0. Switching a monitor by a Mac itself has not been tested yet. In 1.4.0 an iPad was used as the screen of one Mac; handing it from Mac to Mac was tested with a program that plays the iPad, see `tests/FakeTablet`.

## Good to know

- **Windows** lists the inputs the monitor reports. A minimized window goes to the tray; click the icon to bring it back.
- **macOS** uses [m1ddc](https://github.com/waydabber/m1ddc). Whether it works depends on the monitor, Mac, adapter and port; Intel Macs are not supported. The first HDMI 1, HDMI 2 and DisplayPort 1 entries are common codes, not ports detected on your monitor.
- A display connected while MonitorSwitch runs appears by itself within about 15 seconds. One that is unplugged stays in the list until you click **Refresh displays** or start the program again.
- After a switch it looks whether the monitor stayed on that input, and says so if not. Some monitors return by themselves when the chosen input has no signal.

### One computer switches each display

Of the paired computers that can reach a display, one is in charge of it; the line under the name of the display says which. The others ask it to switch and show the state it reports, so they need neither a cable to the display nor `m1ddc`. The computers choose it by themselves: first those that have reached the display while it showed another computer, as many monitors answer only the computer they show. When the one in charge is off or gets no answer any more, the next one takes over.

If no computer that is on can reach the display, only the monitor's own buttons help.

### Off the desktop while another computer uses it

A monitor that shows another computer is still part of the desktop of a Mac, where windows and the pointer get lost on it. Right click the display and choose `Take it off this desktop while it shows another computer`. It is off until you choose that, for each display and on each Mac.

- Once every paired computer that can see the display says that it shows another one, usually within half a minute, it leaves the desktop, and macOS moves its windows to the other screens. When it is switched back, the Mac first sends its picture again, then the input changes.
- The Mac cannot see or switch the display meanwhile. So this happens only while another paired computer that can switch the display is on, and ends when there is none.
- It never takes away the last screen of a Mac; one for an iPad does not count.
- Some monitors look for another input when the signal goes, so after the monitor's own buttons chose this Mac it may take a moment or jump away. Switch with the window instead.
- The display comes back when MonitorSwitch ends or crashes. If it ever stays away, start MonitorSwitch again, reconnect the cable, or restart the Mac.

## An iPad as a screen

A Mac finds the iPads in the local network that run the [OpenDisplay](https://github.com/peetzweg/opendisplay) app, and draws them next to the displays. MonitorSwitch talks to that app itself, with its public protocol; OpenDisplay on the Mac is not needed, and should be closed as both want the iPad.

- macOS asks for the permission to record the screen. When it or the one for the local network is missing, here or on a paired Mac, the window says so at the left; a click asks for it, on the Mac that needs it. When macOS does not ask any more, the click opens the page of the settings and shows `MonitorSwitch.app` in the Finder: drag it into the list. MonitorSwitch records only the screen it makes for the iPad, and sends it straight to the iPad, **not encrypted**. macOS may want to restart the program after you allow it.
- Place the new screen in `System Settings › Displays`. It is gone when you choose `断开` (right click the iPad) or end the program, and comes back by itself after a restart when it was still in use.
- A computer without a shared screen is in the picture too. Click it for a guide that leads to an iPad as its screen and looks by itself whether each step is done; `连接 iPad…` in the menu of any other computer opens the same guide. The wire from an iPad to a computer that is not set up yet is dashed; a click on it opens the guide as well. Within a remote desktop Windows hides the virtual screen from all programs; the guide then offers to give the picture back to the computer, which ends the remote desktop and leaves the computer unlocked.
- On Windows (from 1.5.7) the screen comes from the [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver), which is a program of others. The window says at the left when it is missing; a click opens its download page. Install it with its `Virtual Driver Control`, which needs an administrator once. On Windows 10 only its version [24.12.24](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/24.12.24) works: later ones install there, but [give no screen](https://github.com/VirtualDrivers/Virtual-Display-Driver/issues/486). The guide of the window shows how to install it. Within a remote desktop the screen is out of reach; the window offers to end that and to go on at the computer itself. The first time an iPad is used, the window offers to tell the driver its size, which needs an administrator once more. The screen is a part of the desktop only while the iPad shows it; place it in `Settings › System › Display`. The graphics card has to have an H.264 encoder.
- Touch and sound are not supported.
- To move the iPad, the new Mac connects first and the old one then hands it over. When that fails, the iPad stays where it is.
- An iPad keeps its place for a computer that has gone without giving it back, such as one with OpenDisplay. Then choose `Grant` in `Settings & Help › Playback` on the iPad, or close its app and open it again.

The virtual screen uses a part of macOS that Apple does not document, so a later macOS can break it.

## The local network

While `局域网发现` is on, the computer announces itself every 10 seconds by UDP multicast (239.255.77.83, port 47823, this network only). Everybody in the network can read what it says:

- the name, system and kind of the computer, and its MonitorSwitch version
- for each display: name, maker, week and year of manufacture, a hash of the serial number, its inputs, the one it shows, the one this computer uses, and whether the computer has taken it off its desktop
- when this computer reports its own input, whether it is sure and whether the input came from EDID, cable information, the current reading or a saved value
- the permissions of macOS it still needs
- for each iPad it finds: its id, name and size, and whether it shows this computer
- a random id, the public key and the port for updates

Nothing proves who sent such a message, so it can only fill the picture. To switch a display or an iPad, a paired computer has to sign its request for this computer and this one time. Turn `局域网发现` off to send and receive nothing.

To find out why something does not work, a paired computer can read a report of another one: `诊断信息…` in the menu of the computer, or `MonitorSwitch --report NAME` on the command line (on a Mac `dotnet MonitorSwitch.Mac.dll --report NAME`). It has the version of the system, the screens and iPads the computer sees, what is missing, the names of its paired computers and the last messages with their times. It is a fixed text, without keys, serial numbers or user names; nobody can ask for files or run anything this way. It goes through the network signed but **not encrypted**.

On Apple Silicon, the app can read a display's EDID through an undocumented macOS AV service. HDMI physical addresses are hints: some displays report the same address for multiple ports, so HDMI 1 remains a guess. A macOS update can change the service.

### Pairing, and updates from computer to computer

A paired computer with a newer version hands it to the others, without a download from the internet. To pair two computers:

1. Click one of them in the list on the other, and the other way round, so that both show their codes.
2. Type the 12 digits of one of them into the other. Once is enough: both are then paired with each other.

Pairings spread: when A is paired with B, and B with C, then A and C are paired too, as soon as they have seen B. Unpairing a computer counts for the computer where you do it, and others cannot bring it back there. The code is used up by a pairing and is never sent over the network.

From then on every computer takes newer versions by itself and restarts. It asks only for the files that differ, checks the signature of the paired computer and the hash of every file, and goes back to the old version when the new one does not start. Windows and macOS use the same files, except for the small Windows starter, which is never replaced. Updates are signed but not encrypted.

Pair only computers you trust: every paired computer, and every computer paired with it, can switch the displays of this one, make it show a screen on an iPad, and install a program on it.

## Build

```sh
dotnet build macOS/MonitorSwitch.Mac.csproj -c Release
```

OpenAvalon, which brings WPF to macOS, is a preview dependency and comes from NuGet. Raise `Version` in the project file with every release, or the other computers see no update.

On a Mac this also makes `MonitorSwitch.app`. Add `-p:MacSigner="<certificate>"` to sign it with a certificate of your keychain: without one, macOS asks for the permissions again after every change of it. An update from another computer keeps an app signed with a certificate when its own is not.

On a Mac, `pwsh package.ps1 -MacSigner "<certificate>" -NotaryProfile <profile>` makes the disk image and the zip of a release. The setup for Windows is built once, see [Windows/Setup](Windows/Setup/README.md).

A debug build has its own settings and port, so that the computers in use never take it for an update. `tests/FakeTablet` plays an iPad for it, see the variables in `macOS/Tablets/TestTablet.cs`.

`macOS/SignalRecovery` takes a display off the desktop of a Mac and puts it back. It is a process of its own, so that the display also comes back when the app crashes. It uses `CGSConfigureDisplayEnabled`, which Apple does not document: a later macOS can lack it, and the app then only switches the display.

The texts are in `macOS/Languages`: English in `Texts.resx`, and one more file for each other language. After a change run `pwsh macOS/Languages/check-texts.ps1`, which finds missing and unused ones. The Mac starter has its few in `macOS/Starter/Languages`, the Windows setup in its code.

The icons are from [Phosphor](https://phosphoricons.com), see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## The small tray tool for Windows

The project in the root folder is an older tool with a tray menu only, for a monitor shared by a Windows PC and a Mac. It needs the .NET 10 Desktop Runtime. Build it with `dotnet build -c Release`. Its menu is in Chinese.

- Double click the tray icon, or press **Ctrl+Alt+M**: show the Mac (HDMI 2 until you choose another input).
- Right click: choose any input, set which one the Mac is connected to, start with Windows, refresh, exit.

## 中文说明

多台电脑共用一台显示器时，用它切换显示器的信号源，不用去按显示器上的按钮。

1. 安装 [.NET 10 运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 从 [Releases](https://github.com/lextudio/MonitorSwitch/releases) 下载：
   - Windows 11 运行 `MonitorSwitch-setup.exe`，它会下载最新版，只安装给你自己，不需要管理员。
   - Mac（Apple 芯片）打开 `MonitorSwitch-macos.dmg`，把 MonitorSwitch 拖到“应用程序”。只有要由 Mac 自己切换显示器时，才需要 `brew install m1ddc`。

- 所有屏幕和电脑画在一张图里，每块屏幕的连线一种颜色，正在用的加粗。点连线或它下端的接口，只切那一块屏幕；点电脑，把它连着的屏幕都切给它。右键编辑或删除。
- iPad 装上 OpenDisplay 的 App 并打开，就能当 Mac 的扩展屏，也能在几台 Mac 之间切换。Mac 上不需要 OpenDisplay。第一次要允许录屏；缺权限时窗口左边会显示，点一下就申请（系统不再询问时，会打开设置页并在访达里选中 `MonitorSwitch.app`，把它拖进列表即可），别的已配对的 Mac 缺权限也看得到；画面在局域网里直接传给 iPad，没有加密。还不支持触控和声音。Windows 从 1.5.7 起也能用 iPad 当扩展屏，要先装别人做的 Virtual Display Driver：缺它时窗口左边会显示，点一下打开下载页。Windows 10 只能用它的 24.12.24 版，更新的版本装得上但不会给出屏幕，窗口里的向导有安装步骤。
- 界面有英文、简体中文和繁体中文，默认跟随系统，也可以用窗口左下角的按钮切换。
- 显示器要支持并打开 DDC/CI。
- 每台显示器由一台电脑负责切换，显示器名称下面会写明是哪台。其他配对过的电脑请它切换并同步状态，不接这台显示器也行。负责的电脑关机或控制不了时，自动换下一台。
- 同一局域网里运行 MonitorSwitch 的电脑会互相发现，自动填好机器名和系统。可以用“局域网发现”关掉。
- 在一台上输入另一台的配对码，两台就互相配对；A 和 B、B 和 C 配对后，A 和 C 也自动配对。一台更新了，其他的直接从它那里取新版，自动更新并重启。只和你信任的电脑配对。
- 1.3.0 在 Windows 上测试过，其他电脑由同一台上的几份程序扮演。Mac 上的发现、配对和自动更新从 1.2.0 起实际用过；由 Mac 自己切换显示器还没有测试过。1.4.0 用真 iPad 在一台 Mac 上测试过；几台 Mac 之间移交只用模拟的 iPad 测试过。

## License

[MIT](LICENSE)
