# Draws the SyncBridge icon (blue rounded square with two white sync arrows)
# and writes Assets/syncbridge.png (256 px) and Assets/syncbridge.ico (16-256 px).
# Run on Windows:  powershell -ExecutionPolicy Bypass -File build\make-icon.ps1
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot "..\src\SyncBridge.Desktop\Assets"
New-Item -ItemType Directory -Force $assets | Out-Null

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $size / 256.0
    # Rounded square with a diagonal gradient.
    $r = 56 * $s
    $rect = New-Object System.Drawing.RectangleF (8 * $s), (8 * $s), (240 * $s), (240 * $s)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, $r, $r, 180, 90)
    $path.AddArc($rect.Right - $r, $rect.Y, $r, $r, 270, 90)
    $path.AddArc($rect.Right - $r, $rect.Bottom - $r, $r, $r, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $r, $r, $r, 90, 90)
    $path.CloseFigure()
    $c1 = [System.Drawing.Color]::FromArgb(255, 59, 130, 246)
    $c2 = [System.Drawing.Color]::FromArgb(255, 29, 78, 216)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, 45.0
    $g.FillPath($brush, $path)

    # Two arcs with arrow heads, forming a circle.
    $penWidth = [Math]::Max(1.5, 22 * $s)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $penWidth
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Flat
    $cx = 128 * $s; $cy = 128 * $s; $rad = 64 * $s
    $arcRect = New-Object System.Drawing.RectangleF ($cx - $rad), ($cy - $rad), (2 * $rad), (2 * $rad)
    $g.DrawArc($pen, $arcRect, 200, 130)
    $g.DrawArc($pen, $arcRect, 20, 130)

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    foreach ($end in @(330, 150)) {
        $a = $end * [Math]::PI / 180
        $px = $cx + $rad * [Math]::Cos($a); $py = $cy + $rad * [Math]::Sin($a)
        # Tangent direction (clockwise).
        $tx = -[Math]::Sin($a); $ty = [Math]::Cos($a)
        $nx = [Math]::Cos($a); $ny = [Math]::Sin($a)
        $len = 40 * $s; $half = 30 * $s
        $tip = New-Object System.Drawing.PointF ([float]($px + $tx * $len)), ([float]($py + $ty * $len))
        $b1 = New-Object System.Drawing.PointF ([float]($px + $nx * $half)), ([float]($py + $ny * $half))
        $b2 = New-Object System.Drawing.PointF ([float]($px - $nx * $half)), ([float]($py - $ny * $half))
        $g.FillPolygon($white, [System.Drawing.PointF[]]@($tip, $b1, $b2))
    }
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @{}
foreach ($sz in $sizes) {
    $bmp = New-IconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs[$sz] = $ms.ToArray()
    if ($sz -eq 256) { $bmp.Save((Join-Path $assets "syncbridge.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# ICO container with PNG-compressed images.
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($sz in $sizes) {
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$sz].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$sz].Length
}
foreach ($sz in $sizes) { $w.Write($pngs[$sz]) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets "syncbridge.ico"), $out.ToArray())
Write-Output "Wrote $assets\syncbridge.png and syncbridge.ico"
