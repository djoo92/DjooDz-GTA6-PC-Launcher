$root = $PSScriptRoot
$stg = Join-Path $env:TEMP "djoodz_zip_staging"
$out = Join-Path ([Environment]::GetFolderPath('Desktop')) "DJOO-DZ-Full-v0.7.0.zip"
$pkg = Join-Path $stg "DJOO DZ"
if (Test-Path $stg) { Remove-Item $stg -Recurse -Force }
New-Item -ItemType Directory -Path $pkg -Force | Out-Null
Copy-Item (Join-Path $root "DjooDz.exe") $pkg
Copy-Item (Join-Path $root "backgrounds") $pkg -Recurse
Copy-Item (Join-Path $root "social") $pkg -Recurse
@'
DJOO DZ - Full Version v0.7.0 (Polaris Edition)
================================================

WHAT IS THIS?
Premium GTA VI PC launcher optimized for AMD Radeon RX 580.

HOW TO INSTALL:
1. Keep this whole "DJOO DZ" folder together - do NOT move files out.
2. Run DjooDz.exe
3. On first launch you get a 24-hour free trial.
4. To keep full access after the trial, enter the license key
   sent to your email after purchase.

NEED HELP?
Discord: https://discord.gg/7wx3K4K4Z9
Website: https://payhip.com/b/SdyWH

(c) DJOO DZ - All rights reserved.
'@ | Out-File -FilePath (Join-Path $pkg "INFO.txt") -Encoding utf8
if (Test-Path $out) { Remove-Item $out -Force }
Compress-Archive -Path (Join-Path $stg "*") -DestinationPath $out -Force
Remove-Item $stg -Recurse -Force
Write-Output "ZIP: $out"
Get-Item $out | Select-Object Name, Length
