# DjooDz Unified Build Script
# UTF-8 without BOM for XAML compatibility

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

# Ensure UTF-8 encoding for output
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$PSDefaultParameterValues['Out-File:Encoding'] = 'utf8'

Write-Host "=== DjooDz Build Script ===" -ForegroundColor Cyan
Write-Host "Encoding: UTF-8" -ForegroundColor Gray

# Find Roslyn csc.dll
$cscDll = Get-ChildItem 'C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll' -ErrorAction SilentlyContinue |
              Sort-Object FullName -Descending |
              Select-Object -First 1

if (-not $cscDll) {
    Write-Host "[ERROR] Roslyn csc.dll not found. Install .NET SDK." -ForegroundColor Red
    exit 1
}

Write-Host "[OK] csc.dll: $($cscDll.FullName)" -ForegroundColor Green

# .NET Framework path
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path $fw)) {
    Write-Host "[ERROR] .NET Framework 4.0 not found." -ForegroundColor Red
    exit 1
}

# References
$refs = @(
  "$fw\mscorlib.dll","$fw\System.dll","$fw\System.Core.dll","$fw\System.Xaml.dll",
  "$fw\System.Xml.dll","$fw\System.Drawing.dll","$fw\Microsoft.CSharp.dll",
  "$fw\WPF\WindowsBase.dll","$fw\WPF\PresentationCore.dll","$fw\WPF\PresentationFramework.dll",
  "$fw\System.Runtime.Serialization.dll","$fw\System.Net.Http.dll","$fw\System.Management.dll","$fw\System.Windows.Forms.dll",
  "$fw\System.IO.Compression.dll","$fw\System.IO.Compression.FileSystem.dll"
) | ForEach-Object { "/reference:$_" }

# Check source files
$sourceFile = "$here\Launcher.cs"
$xamlFile = "$here\MainWindow.xaml"
$iconFile = "$here\djoodz.ico"
$logoFile = "$here\logo.png"

Write-Host "Checking source files..." -ForegroundColor Yellow
$missing = @()
if (-not (Test-Path $sourceFile)) { $missing += "Launcher.cs" }
if (-not (Test-Path $xamlFile)) { $missing += "MainWindow.xaml" }
if (-not (Test-Path $iconFile)) { $missing += "djoodz.ico" }
if (-not (Test-Path $logoFile)) { $missing += "logo.png" }

if ($missing.Count -gt 0) {
    Write-Host "[ERROR] Missing files: $($missing -join ', ')" -ForegroundColor Red
    exit 1
}

# Check for Mojibake in source files
Write-Host "Checking for Mojibake..." -ForegroundColor Yellow
$sourceContent = Get-Content $sourceFile -Raw -Encoding UTF8
$xamlContent = Get-Content $xamlFile -Raw -Encoding UTF8

# Check for common Mojibake patterns
$mojibake = @()
if ($sourceContent.Contains("Â·") -or $sourceContent.Contains("â") -or $sourceContent.Contains("€")) {
    $mojibake += "Launcher.cs contains potential Mojibake"
}
if ($xamlContent.Contains("Â·") -or $xamlContent.Contains("â") -or $xamlContent.Contains("€")) {
    $mojibake += "MainWindow.xaml contains potential Mojibake"
}

if ($mojibake.Count -gt 0) {
    Write-Host "[WARNING] Potential Mojibake detected:" -ForegroundColor Yellow
    foreach ($m in $mojibake) { Write-Host "  - $m" -ForegroundColor Yellow }
    Write-Host "[INFO] Ensure files are saved as UTF-8 without BOM." -ForegroundColor Yellow
}

Write-Host "[OK] All source files present" -ForegroundColor Green

# Archive old build
$oldExe = "$here\DjooDz.exe"
$archiveDir = "$here\archive"
if (Test-Path $oldExe) {
    if (-not (Test-Path $archiveDir)) {
        New-Item -ItemType Directory -Path $archiveDir | Out-Null
    }
    $timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $archivePath = "$archiveDir\DjooDz_$timestamp.exe"
    Move-Item -Path $oldExe -Destination $archivePath -Force
    Write-Host "[INFO] Archived old build: $archivePath" -ForegroundColor Gray
}

# Build
Write-Host "Building DjooDz.exe..." -ForegroundColor Yellow
& dotnet $cscDll.FullName /nologo /target:winexe /platform:anycpu /optimize+ /langversion:latest /nullable:disable `
  "/out:$here\DjooDz.exe" "/win32icon:$here\djoodz.ico" `
  "/resource:$here\MainWindow.xaml,MainWindow.xaml" "/resource:$here\logo.png,logo.png" `
  $refs "$here\Launcher.cs"

if ($LASTEXITCODE -ne 0) {
    Write-Host "[ERROR] Build failed with exit code: $LASTEXITCODE" -ForegroundColor Red
    exit 1
}

# Verify output
if (-not (Test-Path $oldExe)) {
    Write-Host "[ERROR] Output file not created" -ForegroundColor Red
    exit 1
}

$item = Get-Item $oldExe
Write-Host "[SUCCESS] Build completed" -ForegroundColor Green
Write-Host "Output: $($item.FullName)" -ForegroundColor Cyan
Write-Host "Size: $([math]::Round($item.Length / 1KB, 2)) KB" -ForegroundColor Cyan

Write-Host "=== Build Complete ===" -ForegroundColor Green
exit 0
