# make-icon.ps1
<#
.SYNOPSIS
Draws the application icon and writes it as src\Blackglass.Trace\app.ico.
The icon is three log lines on dark glass, one for each severity, drawn as shards of glass
in the tones of the Blackglass mark.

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
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 58, 61, 70), [System.Drawing.Color]::FromArgb(255, 16, 17, 20), 90.0)
    $g.FillPath($fill, $path)
    $edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 86, 90, 102), [Math]::Max(1.0, 1.5 * $s))
    $g.DrawPath($edge, $path)

    # Three entries: a severity mark, and a line of text drawn as a shard of glass. The slanted
    # ends and the three tones (pale steel, light blue, deep blue) come from the Blackglass mark.
    $rows = @(
        @{ Y = 17; Mark = @(76, 159, 255); Width = 31; From = @(244, 247, 252); To = @(169, 184, 208) },
        @{ Y = 29; Mark = @(224, 169, 27); Width = 23; From = @(125, 187, 255); To = @(44, 123, 230) },
        @{ Y = 41; Mark = @(240, 98, 93); Width = 28; From = @(26, 86, 176); To = @(61, 139, 239) }
    )
    foreach ($row in $rows) {
        $mark = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, $row.Mark[0], $row.Mark[1], $row.Mark[2]))
        $g.FillEllipse($mark, (12 * $s), ($row.Y * $s), (7 * $s), (7 * $s))

        $left = 23 * $s; $top = $row.Y * $s; $right = (23 + $row.Width) * $s; $bottom = ($row.Y + 6) * $s
        $shard = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF($left, $top)),
            (New-Object System.Drawing.PointF(($right - 9 * $s), $top)),
            (New-Object System.Drawing.PointF($right, $bottom)),
            (New-Object System.Drawing.PointF($left, $bottom)))
        $bounds = New-Object System.Drawing.RectangleF($left, $top, ($right - $left), ($bottom - $top))
        $glass = New-Object System.Drawing.Drawing2D.LinearGradientBrush($bounds,
            [System.Drawing.Color]::FromArgb(255, $row.From[0], $row.From[1], $row.From[2]),
            [System.Drawing.Color]::FromArgb(255, $row.To[0], $row.To[1], $row.To[2]), 0.0)
        $g.FillPolygon($glass, $shard)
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