# Builds the public release ZIP: one self-contained .exe that starts with default settings.
# Usage (from this folder):  powershell -ExecutionPolicy Bypass -File build-release.ps1
# Output: publish\Tiny-Rogues-Editor-v<version>-windows.zip
#
# Settings, the list of saved changes and the game folder are stored per user in
# %AppData%\TinyRoguesEditor, never next to the program, so nothing personal ends up in the ZIP.
# A personal Source\background.png is left out (PublicRelease=true).

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$version = ([xml](Get-Content "$root\Source\TinyRoguesEditor.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in Source\TinyRoguesEditor.csproj" }

$out = Join-Path $root "publish"
$app = Join-Path $out "Tiny Rogues Editor"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish "$root\Source\TinyRoguesEditor.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublicRelease=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $app
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

Copy-Item "$root\HOW TO USE.txt" $app
Copy-Item "$root\LICENSE" "$app\LICENSE.txt"

# Only these files may be shipped.
$allowed = @("Tiny Rogues Editor.exe", "classdata.tpk", "HOW TO USE.txt", "LICENSE.txt")
$extra = Get-ChildItem $app -Recurse -File | Where-Object { $allowed -notcontains $_.Name }
if ($extra) { throw "Unexpected files in the release: $($extra.Name -join ', ')" }

$zip = Join-Path $out "Tiny-Rogues-Editor-v$version-windows.zip"
Compress-Archive -Path $app -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Release ready: $zip"
