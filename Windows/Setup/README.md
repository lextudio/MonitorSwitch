# MonitorSwitch-setup.exe

Installs MonitorSwitch for one user of Windows 11, in `%LOCALAPPDATA%\Programs\MonitorSwitch`, without an administrator. It downloads
`MonitorSwitch-win.zip` of the latest release on GitHub, checks it against the SHA-256 GitHub reports, and adds a shortcut and an entry
in the list of installed apps. Run it again to update. The program can change its own files there, so the updates from other computers
work as well. Removing it keeps the settings.

It contains nothing of a version, so it is built and signed once and attached to each release unchanged:

```powershell
dotnet publish Windows/Setup -c Release -r win-x64 -o out
```

This needs Windows and the Visual Studio C++ build tools. For tests, `MONITORSWITCH_SETUP_SUFFIX=-Test` gives the installation a name,
folder, shortcut and registry key of its own, `/S` shows no window, and `/P <zip>` installs a file instead of the latest release.
