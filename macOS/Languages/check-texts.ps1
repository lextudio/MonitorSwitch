# Compares the texts of all languages with each other and with the names the program uses. Run it after every change of them:
#   pwsh -NoProfile -File macOS/Languages/check-texts.ps1
$ErrorActionPreference = 'Stop'
$problems = [Collections.Generic.List[string]]::new()
function Read-Texts([string]$path) {
    $texts = @{}
    foreach ($data in ([xml][IO.File]::ReadAllText($path)).root.data) {
        if ($texts.ContainsKey($data.name)) { $problems.Add("$(Split-Path $path -Leaf) has $($data.name) twice") }
        $texts[$data.name] = [string]$data.value
    }
    $texts
}
function Get-Places([string]$text) { ([regex]::Matches($text, '\{\d+(:\w+)?\}').Value | Sort-Object -Unique) -join ' ' }

$english = Read-Texts "$PSScriptRoot/Texts.resx"
foreach ($file in Get-ChildItem $PSScriptRoot -Filter 'Texts.*.resx') {
    $other = Read-Texts $file.FullName
    foreach ($name in $english.Keys) {
        if (-not $other.ContainsKey($name)) { $problems.Add("$($file.Name) lacks $name") }
        elseif ((Get-Places $other[$name]) -ne (Get-Places $english[$name])) { $problems.Add("$($file.Name) has other places in $name") }
    }
    foreach ($name in $other.Keys) { if (-not $english.ContainsKey($name)) { $problems.Add("$($file.Name) has $name, which Texts.resx lacks") } }
}

$used = @{}
$code = Get-ChildItem "$PSScriptRoot/.." -Recurse -File -Include *.cs, *.xaml | Where-Object FullName -NotMatch '[\\/](bin|obj)[\\/]'
foreach ($file in $code) {
    $text = [IO.File]::ReadAllText($file.FullName)
    # Every string that looks like the name of a text, so that names chosen by a condition count too.
    foreach ($match in [regex]::Matches($text, '(?:"|Localize )([A-Z]\w*\.[A-Z]\w*)(?=["}\\])')) { $used[$match.Groups[1].Value] = $file.Name }
    foreach ($match in [regex]::Matches($text, 'Texts\.(?:Get|Say)\("([^"]+)"')) {
        if (-not $english.ContainsKey($match.Groups[1].Value)) { $problems.Add("$($file.Name) uses $($match.Groups[1].Value), which Texts.resx lacks") }
    }
}
foreach ($name in $english.Keys) { if (-not $used.ContainsKey($name)) { $problems.Add("nothing uses $name") } }
foreach ($match in [regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/../SignalRecovery/Program.cs"), 'Release\.[A-Z]\w+')) {
    if (-not $english.ContainsKey($match.Value)) { $problems.Add("SignalRecovery uses $($match.Value), which Texts.resx lacks") }
}

$problems | Sort-Object -Unique
"$($english.Count) texts, $($problems.Count) problems"
exit [int]($problems.Count -gt 0)
