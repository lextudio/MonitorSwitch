#requires -Version 7
<#
.SYNOPSIS
    Makes the files of a release, on a Mac with Apple silicon: MonitorSwitch-macos.dmg and MonitorSwitch-win.zip.

.DESCRIPTION
    The program is the same in both. The zip is what Windows/Setup downloads, see there. Without -NotaryProfile the disk image is
    not checked by Apple, and macOS refuses to open the application on other computers. The profile is made once by
    "xcrun notarytool store-credentials"; no password is ever an argument here.
#>
param(
    [string]$Output = 'artifacts',
    [string]$MacSigner = '-',
    [string]$NotaryProfile
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
$Output = [IO.Path]::GetFullPath($Output, $PSScriptRoot)
$work = Join-Path $Output 'work'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
$null = New-Item -ItemType Directory -Force $work

# Built in a copy, so that nothing of an earlier build gets in
git ls-files | ForEach-Object {
    $null = New-Item -ItemType Directory -Force (Split-Path "$work/source/$_")
    Copy-Item -LiteralPath $_ "$work/source/$_"
}
$project = "$work/source/macOS/MonitorSwitch.Mac.csproj"
dotnet build $project -c Release "-p:MacSigner=$MacSigner" -v quiet
Copy-Item -Recurse "$work/source/macOS/bin/Release/net10.0" "$work/build"
$version = (Get-Content "$work/build/version.txt").Trim()
# The program to start on Windows; everything else is the same on every system.
dotnet build $project -c Release -r win-x64 --self-contained false -v quiet

# Left out: programs to start on this Mac only, and what only a debugger needs
$unused = 'MonitorSwitch.Mac', 'SignalRecovery', 'SignalRecovery.deps.json', 'SignalRecovery.runtimeconfig.json'
Get-ChildItem "$work/build" -Recurse -File -Filter *.pdb | Remove-Item
$unused | ForEach-Object { Join-Path "$work/build" $_ } | Where-Object { Test-Path $_ } | Remove-Item

# macOS
$app = "$work/dmg/MonitorSwitch.app"
$null = New-Item -ItemType Directory "$work/dmg", "$work/icon.iconset"
/usr/bin/ditto "$work/build/MonitorSwitch.app" $app
$null = New-Item -ItemType Directory -Force "$app/Contents/Resources" # the texts of the starter are there already
/usr/bin/ditto "$work/build" "$app/Contents/Resources/program"
Remove-Item -Recurse "$app/Contents/Resources/program/MonitorSwitch.app"
foreach ($size in 16, 32, 128, 256) {
    /usr/bin/sips -s format png -z $size $size MonitorSwitch.ico --out "$work/icon.iconset/icon_${size}x$size.png" | Out-Null
}
/usr/bin/iconutil -c icns "$work/icon.iconset" -o "$app/Contents/Resources/MonitorSwitch.icns"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" -c "Set :CFBundleVersion $version" "$app/Contents/Info.plist"
$sign = @('--force', '--sign', $MacSigner) + ($MacSigner -eq '-' ? @() : @('--timestamp', '--options', 'runtime'))
Get-ChildItem "$app/Contents/Resources/program" -Recurse -File -Filter *.dylib | ForEach-Object { /usr/bin/codesign @sign $_.FullName }
/usr/bin/codesign @sign $app
/usr/bin/codesign --verify --deep --strict $app
$null = New-Item -ItemType SymbolicLink "$work/dmg/Applications" -Target /Applications
$image = Join-Path $Output 'MonitorSwitch-macos.dmg'
/usr/bin/hdiutil create -quiet -volname MonitorSwitch -srcfolder "$work/dmg" -fs HFS+ -format UDZO -ov $image
if ($MacSigner -ne '-') { /usr/bin/codesign --force --timestamp --sign $MacSigner $image }
if ($NotaryProfile) {
    $answer = /usr/bin/xcrun notarytool submit $image --keychain-profile $NotaryProfile --wait --output-format json | ConvertFrom-Json
    if ($answer.status -ne 'Accepted') { /usr/bin/xcrun notarytool log $answer.id --keychain-profile $NotaryProfile; throw "Apple's answer: $($answer.status)" }
    /usr/bin/xcrun stapler staple $image
    /usr/sbin/spctl --assess --type open --context context:primary-signature $image
}
else { Write-Warning 'The disk image was not checked by Apple: only for tests.' }

# Windows: one folder at the top, as Windows/Setup expects it
Copy-Item "$work/source/macOS/bin/Release/net10.0/win-x64/MonitorSwitch.Mac.exe" "$work/build"
Move-Item "$work/build" "$work/MonitorSwitch"
$zip = Join-Path $Output 'MonitorSwitch-win.zip'
if (Test-Path $zip) { Remove-Item $zip }
[IO.Compression.ZipFile]::CreateFromDirectory("$work/MonitorSwitch", $zip, 'SmallestSize', $true)

Remove-Item -Recurse -Force $work
Get-Item $image, $zip | ForEach-Object { '{0}  {1:n1} MB  {2}' -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_).Hash }
"Version $version"
