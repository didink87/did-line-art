<# Removes DID Line Art, its engine, settings and shortcut. Photos and results stay. #>
param([switch]$Quiet)

$Name = 'DID Line Art'
$dir = $PSScriptRoot
$exe = Join-Path $dir "$Name.exe"

function Exit-With($Message, $Code) {
    Write-Host $Message
    if (-not $Quiet) { [void](Read-Host 'Press Enter to close') }
    exit $Code
}

if (-not (Test-Path $exe) -or -not (Test-Path "$dir\engine\service.py")) { Exit-With "$Name is not installed in $dir" 1 }
if (Get-Process $Name -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) { Exit-With "$Name is running. Close it and try again." 1 }
if (-not $Quiet -and (Read-Host "Remove $Name from $dir ? (y/N)") -notmatch '^y') { exit 0 }

Set-Location $env:TEMP
# rd deletes the junction inside engine\python itself, not the folder it points to.
foreach ($folder in 'engine', '.download') {
    if (Test-Path "$dir\$folder") { & cmd.exe /c rd /s /q "$dir\$folder" }
}
Remove-Item $exe, "$dir\LICENSE", "$dir\THIRD-PARTY-NOTICES.md", "$dir\uninstall.ps1", "$dir\uninstall.cmd" -Force -ErrorAction SilentlyContinue
if (-not (Get-ChildItem $dir -Force)) { Remove-Item $dir }

$shortcut = "$([Environment]::GetFolderPath('Programs'))\$Name.lnk"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DIDLineArt'
foreach ($path in $shortcut, $key, "$env:APPDATA\$Name", "$env:TEMP\.net\$Name") {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue }
}
if (Test-Path "$dir\engine") { Exit-With "Some files in $dir are still in use. Delete that folder by hand." 1 }
Exit-With "$Name has been removed." 0
