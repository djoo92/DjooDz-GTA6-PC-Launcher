# DJOO DZ — License Key Generator (dev tool)
# Generates a key and registers it in HKCU\Software\DjooDz\ValidKeys
# The launcher accepts only keys present in that list (when the list is non-empty).

$chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"  # no I/O/0/1 — typo-proof
function New-Key {
    $p1 = -join (1..4 | ForEach-Object { $chars[(Get-Random -Max $chars.Length)] })
    $p2 = -join (1..4 | ForEach-Object { $chars[(Get-Random -Max $chars.Length)] })
    $p3 = -join (1..4 | ForEach-Object { $chars[(Get-Random -Max $chars.Length)] })
    return "DJOO-$p1-$p2-$p3"
}

$count = 1
if ($args.Count -gt 0) { $count = [int]$args[0] }

$regPath = "HKCU:\Software\DjooDz"
if (-not (Test-Path $regPath)) { New-Item -Path $regPath -Force | Out-Null }
$existing = (Get-ItemProperty -Path $regPath -Name ValidKeys -ErrorAction SilentlyContinue).ValidKeys
if (-not $existing) { $existing = "" }

$keys = @()
for ($i = 0; $i -lt $count; $i++) {
    $k = New-Key
    $keys += $k
    $existing = ($existing.TrimEnd(';') + ";" + $k).TrimStart(';')
}
Set-ItemProperty -Path $regPath -Name ValidKeys -Value $existing

Write-Host ""
Write-Host "  Generated $count license key(s):" -ForegroundColor Cyan
foreach ($k in $keys) { Write-Host "    $k" -ForegroundColor Green }
Write-Host ""
Write-Host "  Registered in: HKCU\Software\DjooDz\ValidKeys" -ForegroundColor DarkGray
Write-Host "  Send the key to the buyer (email/Telegram). They enter it in the launcher." -ForegroundColor DarkGray
Write-Host ""
