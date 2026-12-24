<#
Installs DID Line Art for the current user. Administrator rights are not needed.

  -Dir <folder>   where to install (default: %LOCALAPPDATA%\Programs\DID Line Art)
  -OutlineOnly    skip the 3.7 GB AI download; only the Outline style will work
  -Quiet          ask nothing

Running it again repairs or updates an existing install and keeps downloads that are still valid.
#>
param([string]$Dir, [switch]$OutlineOnly, [switch]$Quiet)

$ErrorActionPreference = 'Stop'

$Name = 'DID Line Art'
$Curl = "$env:SystemRoot\System32\curl.exe"
$Tar = "$env:SystemRoot\System32\tar.exe"
$Sd = 'https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1282-96eeca1'
$Uv = @{
    Url = 'https://github.com/astral-sh/uv/releases/download/0.13.0/uv-x86_64-pc-windows-msvc.zip'
    File = 'uv.zip'; Size = 15722003; Sha = '088962f9e7b7bd9ea740c04c650b2a21c8928c345bd99ac24350dc924dba656c'
}
$Runner = @(
    @{
        Url = "$Sd/sd-master-96eeca1-bin-win-cuda12-x64.zip"
        File = 'sd.zip'; Size = 450309156; Sha = 'dd602403ad2b1fd9a10971ddf87d6e21a7c5e3aaa756379d66620bac013eb639'
    }
    @{
        Url = "$Sd/cudart-sd-bin-win-cu12-x64.zip"
        File = 'cudart.zip'; Size = 563452046; Sha = 'fe20366827d357c00797eebb58244dddab7fd9a348d70090c3871004c320f38d'
    }
)
$Models = @(
    @{
        Url = 'https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF/resolve/3b1f5a9dc3abb32238b053aeb3d823c30afdacbd/flux-2-klein-4b-Q4_0.gguf'
        File = 'flux-2-klein-4b-Q4_0.gguf'; Size = 2460378560; Sha = 'd1023499ef3f2f82ff7c50e6778495195c1b6cc34835741778868428111f9ff4'
    }
    @{
        Url = 'https://huggingface.co/black-forest-labs/FLUX.2-small-decoder/resolve/a3efc24f613ef42d9428af62fdbd6f5fd8856c4a/full_encoder_small_decoder.safetensors'
        File = 'full_encoder_small_decoder.safetensors'; Size = 249519092; Sha = 'ea4273f02d1fafbf8e1d1c2cf6018ed8748652eb0bf34f2dd91171f16f15ab62'
    }
)

function Test-Download($Path, $Item) {
    (Test-Path -LiteralPath $Path) -and (Get-Item -LiteralPath $Path).Length -eq $Item.Size -and
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Item.Sha
}

function Get-Download($Item, $Folder) {
    $target = Join-Path $Folder $Item.File
    if (Test-Download $target $Item) { Write-Host "  $($Item.File) is already there"; return }
    $part = "$target.part"
    Write-Host ('  {0} ({1:N0} MB)' -f $Item.File, ($Item.Size / 1MB))
    $stuck = $before = 0
    while ($stuck -lt 6) {
        # -C - continues a broken download from where it stopped.
        & $Curl -L --fail --progress-bar --connect-timeout 30 --speed-limit 1000 --speed-time 60 -C - -o $part $Item.Url
        if (Test-Download $part $Item) { Move-Item -LiteralPath $part $target -Force; return }
        $now = if (Test-Path -LiteralPath $part) { (Get-Item -LiteralPath $part).Length } else { 0 }
        if ($now -ge $Item.Size) {
            Remove-Item -LiteralPath $part
            Write-Host '  The download is damaged, starting it over.'
            $now = 0
        } else {
            Write-Host '  The connection dropped, trying again.'
            Start-Sleep 10
        }
        # Only tries without any progress count.
        $stuck = if ($now -gt $before) { 0 } else { $stuck + 1 }
        $before = $now
    }
    throw "$($Item.File) could not be downloaded. Run the installer again to continue where it stopped."
}

function Invoke-Tool($Exe) {
    & $Exe @args
    if ($LASTEXITCODE) { throw "$(Split-Path $Exe -Leaf) failed with exit code $LASTEXITCODE." }
}

try {
    if (-not $Dir) {
        $Dir = "$env:LOCALAPPDATA\Programs\$Name"
        if (-not $Quiet) {
            $answer = (Read-Host "Install folder (press Enter for $Dir)").Trim().Trim('"')
            if ($answer) { $Dir = $answer }
        }
    }
    $Dir = [IO.Path]::GetFullPath($Dir)
    # Always a folder of its own, so the uninstaller never touches anything else.
    if ((Split-Path $Dir -Leaf) -ne $Name) { $Dir = Join-Path $Dir $Name }
    $exe = Join-Path $Dir "$Name.exe"
    $engine = Join-Path $Dir 'engine'
    $modelDir = Join-Path $engine 'models'
    $down = Join-Path $Dir '.download'

    if (-not $OutlineOnly -and -not (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue)) {
        Write-Host 'No NVIDIA GPU found, so only the Outline style will be installed. Simple and Detail need one.'
        $OutlineOnly = $true
    }
    if (Get-Process $Name -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
        throw "$Name is running. Close it and run the installer again."
    }
    $need = if ($OutlineOnly) { 1GB } elseif (Test-Path (Join-Path $modelDir $Models[0].File)) { 4GB } else { 6GB }
    $drive = [IO.Path]::GetPathRoot($Dir)
    $free = (New-Object IO.DriveInfo $drive).AvailableFreeSpace
    if ($free -lt $need) {
        throw ('{0} has {1:0.0} GB free, but {2:0} GB is needed while installing. Run the installer again and choose another drive.' -f $drive, ($free / 1GB), ($need / 1GB))
    }

    Write-Host "Installing to $Dir"
    New-Item -ItemType Directory -Force $engine, $modelDir, $down | Out-Null
    Copy-Item "$PSScriptRoot\app\*" $Dir -Recurse -Force
    Copy-Item "$PSScriptRoot\uninstall.cmd", "$PSScriptRoot\uninstall.ps1", "$PSScriptRoot\LICENSE", "$PSScriptRoot\THIRD-PARTY-NOTICES.md" $Dir -Force

    Write-Host 'Python'
    Get-Download $Uv $down
    Invoke-Tool $Tar -xf "$down\uv.zip" -C $down
    $env:UV_PYTHON_INSTALL_DIR = "$engine\python"
    $env:UV_PYTHON_INSTALL_REGISTRY = '0'
    $env:UV_PYTHON_PREFERENCE = 'only-managed'
    $env:UV_CACHE_DIR = "$down\uv-cache"
    $env:UV_LINK_MODE = 'copy'
    $env:UV_NO_CONFIG = '1'
    Invoke-Tool "$down\uv.exe" venv --quiet --clear --python 3.12 "$engine\.venv"
    Invoke-Tool "$down\uv.exe" pip install --no-deps --compile-bytecode --python "$engine\.venv\Scripts\python.exe" -r "$engine\requirements.txt"
    Push-Location $engine
    try { Invoke-Tool "$engine\.venv\Scripts\python.exe" -c 'import photo2vector' } finally { Pop-Location }

    if (-not $OutlineOnly) {
        if (-not (Test-Path "$modelDir\sd\sd-cli.exe")) {
            Write-Host 'AI runner'
            New-Item -ItemType Directory -Force "$down\sd" | Out-Null
            foreach ($item in $Runner) {
                Get-Download $item $down
                Invoke-Tool $Tar -xf "$down\$($item.File)" -C "$down\sd"
                Remove-Item "$down\$($item.File)"
            }
            Remove-Item "$down\sd\sd-server.exe", "$down\sd\start-server.*" -ErrorAction SilentlyContinue
            Move-Item "$down\sd" "$modelDir\sd"
        }
        Write-Host 'AI model'
        foreach ($item in $Models) { Get-Download $item $modelDir }
    }
    & cmd.exe /c rd /s /q "$down"

    $link = (New-Object -ComObject WScript.Shell).CreateShortcut("$([Environment]::GetFolderPath('Programs'))\$Name.lnk")
    $link.TargetPath = $exe
    $link.WorkingDirectory = $Dir
    $link.Save()

    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DIDLineArt'
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key DisplayName $Name
    Set-ItemProperty $key DisplayVersion (Get-Item $exe).VersionInfo.ProductVersion
    Set-ItemProperty $key Publisher 'didink87'
    Set-ItemProperty $key DisplayIcon $exe
    Set-ItemProperty $key InstallLocation $Dir
    Set-ItemProperty $key UninstallString "`"$Dir\uninstall.cmd`""

    Write-Host "`nDone. $Name is in the Start menu."
    if (-not $Quiet -and (Read-Host 'Open it now? (Y/n)') -notmatch '^n') { Start-Process $exe }
} catch {
    Write-Host "`nInstallation stopped. $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
