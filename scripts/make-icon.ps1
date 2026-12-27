# Draws FileDeck's icon (a teal-to-blue rounded square with a white folder split in two panes) as icon-256.png + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\FileDeck\Assets'))
[void][Reflection.Assembly]::Load('System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a')
$ErrorActionPreference = 'Stop'
$Out = (Resolve-Path $Out).Path

function New-Round([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $p.AddArc($x, $y, $r * 2, $r * 2, 180, 90)
  $p.AddArc($x + $w - $r * 2, $y, $r * 2, $r * 2, 270, 90)
  $p.AddArc($x + $w - $r * 2, $y + $h - $r * 2, $r * 2, $r * 2, 0, 90)
  $p.AddArc($x, $y + $h - $r * 2, $r * 2, $r * 2, 90, 90)
  $p.CloseFigure()
  $p
}

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF ([float](256 * $f)), ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0x24, 0xC6, 0xB0)), ([System.Drawing.Color]::FromArgb(255, 0x2F, 0x6B, 0xE8))
  $g.FillPath($grad, (New-Round (10 * $f) (10 * $f) (236 * $f) (236 * $f) (48 * $f)))
  $white = { param($a) New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($a, 255, 255, 255)) }
  # the folder's back with its tab, then two panes in front of it
  $g.FillPath((& $white 130), (New-Round (44 * $f) (62 * $f) (84 * $f) (60 * $f) (14 * $f)))
  $g.FillPath((& $white 130), (New-Round (44 * $f) (80 * $f) (168 * $f) (60 * $f) (14 * $f)))
  $g.FillPath((& $white 245), (New-Round (44 * $f) (102 * $f) (79 * $f) (92 * $f) (14 * $f)))
  $g.FillPath((& $white 245), (New-Round (133 * $f) (102 * $f) (79 * $f) (92 * $f) (14 * $f)))
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
