# Draws the Spaces app icon (three stacked layers, the front one in the accent blue) and writes
#   src\Spaces.ico            all sizes Windows asks for (exe, taskbar, tray, Alt+Tab, Start)
#   src\ui\img\icon.png       256 px, for the web pages
# Run: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$Preview)
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = 2 * $r
  $p.AddArc($x, $y, $d, $d, 180, 90)
  $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure()
  return $p
}

function Draw-Icon([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)
  $s = $size / 256.0
  # Small sizes get fewer, bolder layers so they stay readable.
  if ($size -le 24) { $layers = @(@(30, 30, 0.55), @(100, 100, 1.0)); $box = 126; $radius = 30 }
  else { $layers = @(@(20, 20, 0.38), @(60, 60, 0.68), @(100, 100, 1.0)); $box = 136; $radius = 28 }
  $gap = [Math]::Max(1.0, 12 * $s)
  foreach ($layer in $layers) {
    $x = $layer[0] * $s; $y = $layer[1] * $s; $w = $box * $s; $r = $radius * $s
    # Cut a transparent gap around the layer so the layers read separately at every size.
    $cut = New-RoundRect ($x - $gap) ($y - $gap) ($w + 2 * $gap) ($w + 2 * $gap) ($r + $gap)
    $g.CompositingMode = 'SourceCopy'
    $clear = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0, 0, 0, 0))
    $g.FillPath($clear, $cut)
    $g.CompositingMode = 'SourceOver'
    $path = New-RoundRect $x $y $w $w $r
    $alpha = [int](255 * $layer[2])
    if ($layer[2] -ge 1) {
      $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF $x, $y), (New-Object System.Drawing.PointF ($x + $w), ($y + $w)), ([System.Drawing.Color]::FromArgb(255, 0x93, 0xc8, 0xff)), ([System.Drawing.Color]::FromArgb(255, 0x25, 0x63, 0xeb))
    } else {
      $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($alpha, 0x60, 0xa5, 0xfa))
    }
    $g.FillPath($brush, $path)
    if ($layer[2] -ge 1 -and $size -ge 32) {
      # A soft light edge on the front layer, like Fluent icons.
      $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(90, 255, 255, 255)), ([Math]::Max(1.0, 4 * $s))
      $inner = New-RoundRect ($x + 2 * $s) ($y + 2 * $s) ($w - 4 * $s) ($w - 4 * $s) ($r - 2 * $s)
      $g.DrawPath($pen, $inner)
    }
  }
  $g.Dispose()
  return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$pngs = foreach ($size in $sizes) {
  $bmp = Draw-Icon $size
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  if ($size -eq 256) { New-Item -ItemType Directory -Force (Join-Path $root 'src\ui\img') | Out-Null; $bmp.Save((Join-Path $root 'src\ui\img\icon.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
  $bmp.Dispose()
  ,$ms.ToArray()
}

# ICO: header, one directory entry per size, then the PNG images.
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $w.Write($png) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $root 'src\Spaces.ico'), $out.ToArray())
"Wrote src\Spaces.ico ($($out.Length) bytes, sizes $($sizes -join ', '))"

if ($Preview) {
  # A sheet of every size on dark and light backgrounds, enlarged, for checking by eye.
  $sheet = New-Object System.Drawing.Bitmap 1400, 640
  $g = [System.Drawing.Graphics]::FromImage($sheet)
  $g.InterpolationMode = 'NearestNeighbor'
  $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(32, 32, 32))), 0, 0, 1400, 320)
  $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(243, 243, 243))), 0, 320, 1400, 320)
  $x = 10
  foreach ($size in 16, 20, 24, 32, 48, 256) {
    $icon = Draw-Icon $size
    $scale = if ($size -le 48) { [Math]::Floor(200 / $size) } else { 1 }
    foreach ($top in 20, 340) { $g.DrawImage($icon, $x, $top, $size * $scale, $size * $scale) }
    $x += $size * $scale + 20
    $icon.Dispose()
  }
  $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
}
