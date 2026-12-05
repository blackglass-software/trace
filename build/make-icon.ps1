# make-icon.ps1
<#
.SYNOPSIS
Draws the application icon and writes it as src\Blackglass.Trace\app.ico.
The icon is three log lines on dark glass, one for each severity.
#>
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 64.0

    # The glass: a dark rounded square, slightly lighter at the top.
    $radius = 13 * $s
    $rect = New-Object System.Drawing.RectangleF((2 * $s), (2 * $s), (60 * $s), (60 * $s))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 52, 54, 62), [System.Drawing.Color]::FromArgb(255, 17, 17, 20), 90.0)
    $g.FillPath($fill, $path)
    $edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 86, 90, 102), [Math]::Max(1.0, 1.5 * $s))
    $g.DrawPath($edge, $path)

    # Three entries: a severity mark and a line of text each.
    $rows = @(
        @{ Y = 17; Colour = [System.Drawing.Color]::FromArgb(255, 76, 159, 255); Width = 30 },
        @{ Y = 29; Colour = [System.Drawing.Color]::FromArgb(255, 224, 169, 27); Width = 22 },
        @{ Y = 41; Colour = [System.Drawing.Color]::FromArgb(255, 240, 98, 93); Width = 27 }
    )
    $text = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 214, 216, 224))
    foreach ($row in $rows) {
        $mark = New-Object System.Drawing.SolidBrush($row.Colour)
        $g.FillEllipse($mark, (12 * $s), ($row.Y * $s), (7 * $s), (7 * $s))
        $g.FillRectangle($text, (23 * $s), (($row.Y + 1.5) * $s), ($row.Width * $s), (4 * $s))
    }

    $g.Dispose()
    $bitmap
}

function Get-FrameBytes([System.Drawing.Bitmap]$bitmap) {
    $size = $bitmap.Width
    $stream = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }

    # Smaller sizes are stored uncompressed, which every reader of .ico files understands.
    $w = New-Object System.IO.BinaryWriter($stream)
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) {
            $p = $bitmap.GetPixel($x, $y)
            $w.Write([byte]$p.B); $w.Write([byte]$p.G); $w.Write([byte]$p.R); $w.Write([byte]$p.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $size)))
    $w.Flush()
    ,$stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = foreach ($size in $sizes) { ,(Get-FrameBytes (New-Frame $size)) }
$target = Join-Path $PSScriptRoot '..\src\Blackglass.Trace\app.ico'
$out = New-Object System.IO.BinaryWriter([System.IO.File]::Create($target))
$out.Write([int16]0); $out.Write([int16]1); $out.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $out.Write([byte]$dimension); $out.Write([byte]$dimension); $out.Write([byte]0); $out.Write([byte]0)
    $out.Write([int16]1); $out.Write([int16]32); $out.Write([int]$frames[$i].Length); $out.Write([int]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $out.Write($frame) }
$out.Close()
"wrote $((Get-Item $target).Length) bytes to $((Resolve-Path $target).Path)"