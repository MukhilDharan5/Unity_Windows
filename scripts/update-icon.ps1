# Rasterizes the geometry of Assets/Unity.svg, copied unchanged from Unity Linux.
# System.Drawing is included with Windows PowerShell; no image service is used.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/Unity.Windows/Assets'
function RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc(($x + $w - $d), $y, $d, $d, 270, 90)
    $p.AddArc(($x + $w - $d), ($y + $h - $d), $d, $d, 0, 90)
    $p.AddArc($x, ($y + $h - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()
foreach ($size in $sizes) {
    $large = New-Object Drawing.Bitmap ($size * 4), ($size * 4)
    $g = [Drawing.Graphics]::FromImage($large)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform(($size * 4 / 128), ($size * 4 / 128))
    $blue = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#3584e4'))
    $white = New-Object Drawing.Pen ([Drawing.Color]::White), 6
    $white.StartCap = $white.EndCap = 'Round'
    $outer = RoundedRect 8 8 112 112 26
    $monitor = RoundedRect 26 34 52 44 5
    $phone = RoundedRect 80 48 23 46 5
    $g.FillPath($blue, $outer)
    $g.DrawPath($white, $monitor)
    $g.DrawLine($white, 36, 90, 68, 90)
    $g.DrawLine($white, 52, 78, 52, 90)
    $g.FillPath($blue, $phone)
    $white.Width = 5
    $g.DrawPath($white, $phone)
    $white.Width = 3
    $g.DrawLine($white, 89, 86, 94, 86)
    $small = New-Object Drawing.Bitmap $size, $size
    $scaled = [Drawing.Graphics]::FromImage($small)
    $scaled.InterpolationMode = 'HighQualityBicubic'
    $scaled.DrawImage($large, 0, 0, $size, $size)
    $png = New-Object IO.MemoryStream
    $small.Save($png, [Drawing.Imaging.ImageFormat]::Png)
    $images += ,$png.ToArray()
    $png.Dispose(); $scaled.Dispose(); $small.Dispose(); $g.Dispose(); $large.Dispose()
    $outer.Dispose(); $monitor.Dispose(); $phone.Dispose(); $blue.Dispose(); $white.Dispose()
}
$file = [IO.File]::Create((Join-Path $assetRoot 'Unity.ico'))
$writer = New-Object IO.BinaryWriter $file
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = $sizes[$i] % 256
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
}
finally { $writer.Dispose(); $file.Dispose() }
