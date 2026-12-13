param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$appOut = Join-Path $root "dist\_app_stage"
$payloadZip = Join-Path $root "src\OwlAI.Installer\Payload\OwlAI-payload.zip"
$setupOut = Join-Path $root "dist\Setup"
$zipOut = Join-Path $root "dist\OwlAI-Windows-Setup.zip"

if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $payloadZip) | Out-Null

Write-Host "Building Owl AI ($Configuration)..."
dotnet build (Join-Path $root "src\OwlAI\OwlAI.csproj") -c $Configuration -o $appOut

Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($appOut, $payloadZip)

Write-Host "Building Owl AI Windows Setup Wizard..."
dotnet build (Join-Path $root "src\OwlAI.Installer\OwlAI.Installer.csproj") -c $Configuration -o $setupOut

if (Test-Path $zipOut) { Remove-Item $zipOut -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($setupOut, $zipOut)
Remove-Item $appOut -Recurse -Force

Write-Host ""
Write-Host "Installer ready:"
Write-Host "  GUI Installer: $setupOut\OwlAI-Setup.exe"
Write-Host "  Zip Bundle:    $zipOut"

