$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
Add-Type -AssemblyName System.Drawing
$src = "$here\logo.png"
$bmp = New-Object System.Drawing.Bitmap($src)
# square canvas 256x256, keep aspect, transparent bg
$size = 256
$out = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($out)
$g.Clear([System.Drawing.Color]::Transparent)
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
# fit inside with small margin
$scale = [Math]::Min(($size-16)/$bmp.Width, ($size-16)/$bmp.Height)
$w = [int]($bmp.Width*$scale); $h = [int]($bmp.Height*$scale)
$g.DrawImage($bmp, ($size-$w)/2, ($size-$h)/2, $w, $h)
$ms = New-Object System.IO.MemoryStream
$out.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$png = $ms.ToArray()
# ICO container: ICONDIR + 1 ICONDIRENTRY + PNG data
$fs = [System.IO.File]::Create("$here\djoodz.ico")
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)  # reserved, type=icon, count=1
$bw.Write([byte]0); $bw.Write([byte]0)   # 256x256
$bw.Write([byte]0); $bw.Write([byte]0)   # colors, reserved
$bw.Write([uint16]1); $bw.Write([uint16]32)  # planes, bpp
$bw.Write([uint32]$png.Length); $bw.Write([uint32]22)  # size, offset
$bw.Write($png)
$bw.Close(); $fs.Close()
Write-Output "ICO written: $((Get-Item "$here\djoodz.ico").Length) bytes"
