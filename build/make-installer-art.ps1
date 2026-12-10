# make-installer-art.ps1
<#
.SYNOPSIS
Draws the picture shown down the left of the installer's last screen and writes it as
installer\dialog.bmp. It is the dark Blackglass glass with the app icon on it; the rest of the
picture is left white, because the installer writes its text there.

#>
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# The size Windows Installer expects for a full dialog picture, and the width of its left panel.
$width = 493; $height = 312; $panel = 164

$bitmap = New-Object System.Drawing.Bitmap($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [System.Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.Clear([System.Drawing.Color]::White)

$left = New-Object System.Drawing.Rectangle(0, 0, $panel, $height)
$glass = New-Object System.Drawing.Drawing2D.LinearGradientBrush($left, [System.Drawing.Color]::FromArgb(255, 52, 54, 62), [System.Drawing.Color]::FromArgb(255, 17, 17, 20), 90.0)
$g.FillRectangle($glass, $left)

# The largest picture in the app icon, drawn smaller.
$ico = New-Object System.Drawing.Icon((Join-Path $root 'src\Blackglass.Trace\app.ico'), 256, 256)
$icon = $ico.ToBitmap()
$size = 96
$g.DrawImage($icon, [int](($panel - $size) / 2), 56, $size, $size)
$icon.Dispose()
$ico.Dispose()

$font = New-Object System.Drawing.Font('Segoe UI', 11, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Point)
$small = New-Object System.Drawing.Font('Segoe UI', 8, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Point)
$centre = New-Object System.Drawing.StringFormat
$centre.Alignment = 'Center'
$g.TextRenderingHint = 'AntiAlias'
$g.DrawString('Trace', $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF(0, 164, $panel, 24)), $centre)
$dim = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 154, 154, 162))
$g.DrawString('Blackglass Software', $small, $dim, (New-Object System.Drawing.RectangleF(0, 280, $panel, 18)), $centre)

$g.Dispose()
$target = Join-Path $root 'installer\dialog.bmp'
$bitmap.Save($target, [System.Drawing.Imaging.ImageFormat]::Bmp)
"wrote $((Get-Item $target).Length) bytes to $target"