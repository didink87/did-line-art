<# Builds dist\DID-Line-Art-<version>.zip. Needs the .NET 8 SDK and engine\styles\*.npy. #>
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dist = "$root\dist"
$setup = "$dist\stage\setup"
$zip = "$dist\DID-Line-Art-$Version.zip"
if (@(Get-ChildItem "$root\engine\styles\*.npy").Count -ne 3) {
    throw 'engine\styles needs simple.npy, detail.npy and faces.npy. Copy them from a release ZIP or run engine\freeze_styles.py.'
}
# Leftovers from a self-contained build make the next normal build crash at startup, and the other way round.
$build = "$root\src\bin", "$root\src\obj"
foreach ($old in @("$dist\stage", "$dist\publish", $zip) + $build) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
New-Item -ItemType Directory -Force "$setup\app\engine\styles" | Out-Null

# Self-contained, so users do not have to install .NET.
dotnet publish "$root\src\LineArt.csproj" -c Release -nologo -v q --self-contained true -o "$dist\publish" `
    "-p:Version=$Version" -p:IncludeNativeLibrariesForSelfExtract=true
if ($LASTEXITCODE) { throw 'dotnet publish failed.' }

Copy-Item "$dist\publish\DID Line Art.exe" "$setup\app"
Copy-Item "$root\engine\*.py", "$root\engine\*.dgl", "$root\engine\*.onnx", "$root\engine\requirements.txt" "$setup\app\engine"
Copy-Item "$root\engine\styles\*" "$setup\app\engine\styles"
Copy-Item "$root\installer\setup\*", "$root\LICENSE", "$root\THIRD-PARTY-NOTICES.md" $setup
Copy-Item "$root\installer\Install.cmd" "$dist\stage"
Compress-Archive "$dist\stage\*" $zip
Remove-Item (@("$dist\stage", "$dist\publish") + $build) -Recurse -Force
'{0}  {1:0.0} MB  sha256 {2}' -f (Split-Path $zip -Leaf), ((Get-Item $zip).Length / 1MB), (Get-FileHash $zip).Hash.ToLower()
