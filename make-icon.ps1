# Draws MonitorSwitch.ico: a blue monitor with two white arrows. Run again after a change; -Preview also writes a PNG.
param([string]$Preview)
Add-Type -AssemblyName System.Drawing
$blue  = [Drawing.Color]::FromArgb(255, 37, 99, 235)
$stand = [Drawing.Color]::FromArgb(255, 120, 144, 176)   # visible on a dark and on a light taskbar

function New-Frame([int]$s) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($s / 16.0, $s / 16.0)               # everything below is on a grid of 16
    $b = New-Object Drawing.SolidBrush $stand
    $g.FillRectangle($b, 6.5, 12, 3, 2)
    $g.FillRectangle($b, 4, 14, 8, 1)
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    # Rectangles of floats: bare numbers would pick the overload that rounds them.
    $r = 3.0
    foreach ($c in @(0, 1, 180), @((16 - $r), 1, 270), @((16 - $r), (12 - $r), 0), @(0, (12 - $r), 90)) {
        $p.AddArc((New-Object Drawing.RectangleF $c[0], $c[1], $r, $r), [float]$c[2], [float]90)
    }
    $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush $blue), $p)
    $w = [Drawing.Brushes]::White
    # Upper arrow to the right, lower arrow to the left
    $g.FillRectangle($w, 3, 4, 7, 1)
    $g.FillPolygon($w, [Drawing.PointF[]]@((New-Object Drawing.PointF 9.5, 2), (New-Object Drawing.PointF 13, 4.5), (New-Object Drawing.PointF 9.5, 7)))
    $g.FillRectangle($w, 6, 8, 7, 1)
    $g.FillPolygon($w, [Drawing.PointF[]]@((New-Object Drawing.PointF 6.5, 6), (New-Object Drawing.PointF 3, 8.5), (New-Object Drawing.PointF 6.5, 11)))
    $g.Dispose()
    $bmp
}

$sizes = 16, 20, 24, 28, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) { $m = New-Object IO.MemoryStream; $f = New-Frame $s; $f.Save($m, [Drawing.Imaging.ImageFormat]::Png); $f.Dispose(); , $m.ToArray() }
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)
    $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($x in $pngs) { $w.Write([byte[]]$x) }
[IO.File]::WriteAllBytes("$PSScriptRoot\MonitorSwitch.ico", $o.ToArray())

if ($Preview) {
    $c = New-Object Drawing.Bitmap 760, 300; $g = [Drawing.Graphics]::FromImage($c)
    $g.Clear([Drawing.Color]::White)
    $row = 0
    foreach ($bg in [Drawing.Color]::FromArgb(32, 32, 32), [Drawing.Color]::FromArgb(238, 242, 248)) {
        $g.FillRectangle((New-Object Drawing.SolidBrush $bg), 0, $row * 150, 760, 150)
        $x = 15; foreach ($s in 16, 24, 28, 32, 48) { $f = New-Frame $s; $g.DrawImage($f, $x, $row * 150 + 20, $s, $s); $x += $s + 20 }
        $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
        $g.DrawImage((New-Frame 16), 300, $row * 150 + 10, 128, 128); $g.DrawImage((New-Frame 28), 450, $row * 150 + 5, 140, 140); $g.DrawImage((New-Frame 128), 610, $row * 150 + 10, 128, 128)
        $row++
    }
    $c.Save($Preview); $g.Dispose()
}
