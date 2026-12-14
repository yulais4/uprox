# Generates Assets/UProx.png and Assets/UProx.ico (orange rounded square with a server rack).
param([string]$OutDir = (Join-Path $PSScriptRoot '..\src\UProx\Assets'))

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $size / 256.0
    $rect = New-Object System.Drawing.RectangleF (8 * $s), (8 * $s), (240 * $s), (240 * $s)
    $r = 52 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Y, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x9A, 0x1F)), ([System.Drawing.Color]::FromArgb(255, 0xD9, 0x4F, 0x00)), 45
    $g.FillPath($brush, $path)

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $orange = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xE5, 0x70, 0x00))
    foreach ($i in 0..2) {
        $y = (58 + $i * 50) * $s
        $bar = New-Object System.Drawing.Drawing2D.GraphicsPath
        $bx = 56 * $s; $bw = 144 * $s; $bh = 38 * $s; $br = 10 * $s
        $bar.AddArc($bx, $y, 2 * $br, 2 * $br, 180, 90)
        $bar.AddArc($bx + $bw - 2 * $br, $y, 2 * $br, 2 * $br, 270, 90)
        $bar.AddArc($bx + $bw - 2 * $br, $y + $bh - 2 * $br, 2 * $br, 2 * $br, 0, 90)
        $bar.AddArc($bx, $y + $bh - 2 * $br, 2 * $br, 2 * $br, 90, 90)
        $bar.CloseFigure()
        $g.FillPath($white, $bar)
        $g.FillEllipse($orange, (72 * $s), ($y + 12 * $s), (14 * $s), (14 * $s))
        $g.FillRectangle($orange, (100 * $s), ($y + 16 * $s), (80 * $s), (6 * $s))
    }
    $g.Dispose()
    return $bmp
}

New-IconBitmap 256 | ForEach-Object { $_.Save((Join-Path $OutDir 'UProx.png'), [System.Drawing.Imaging.ImageFormat]::Png); $_.Dispose() }

# ICO with PNG-compressed entries
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) {
    $b = New-IconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $b.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'UProx.ico'), $out.ToArray())
Write-Output "Icon written to $OutDir"
