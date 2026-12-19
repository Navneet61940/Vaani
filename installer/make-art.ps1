<#
 make-art.ps1 - draws the Vaani wizard pictures from src\VAANI.Shell\Assets\vaani-logo.png (neutral violet brand).
 Output (build outputs, NOT committed): <OutDir>\wizard-side.bmp (164x314 base, drawn 2x) and wizard-small.bmp.
#>
param([string]$OutDir = (Join-Path $PSScriptRoot 'art'), [string]$Logo)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Logo) { throw 'pass -Logo <png>: a logo image of your own (none is bundled)' }
if (-not (Test-Path $Logo)) { throw "logo not found: $Logo" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$navy = [Drawing.Color]::FromArgb(255, 11, 20, 66); $navy2 = [Drawing.Color]::FromArgb(255, 14, 26, 85)
$blue = [Drawing.Color]::FromArgb(255, 11, 60, 242); $orange = [Drawing.Color]::FromArgb(255, 255, 143, 60)
$logoImg = [Drawing.Image]::FromFile($Logo)

function New-Canvas([int]$w, [int]$h) {
  $b = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.InterpolationMode = 'HighQualityBicubic'
  return $b, $g
}
function Add-Glow($g, [single]$cx, [single]$cy, [single]$r, [Drawing.Color]$c, [int]$alpha) {
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $p.AddEllipse($cx - $r, $cy - $r, 2 * $r, 2 * $r)
  $br = New-Object Drawing.Drawing2D.PathGradientBrush $p
  $br.CenterColor = [Drawing.Color]::FromArgb($alpha, $c); $br.SurroundColors = @([Drawing.Color]::FromArgb(0, $c))
  $g.FillPath($br, $p); $br.Dispose(); $p.Dispose()
}
function Add-Logo($g, [single]$cx, [single]$cy, [single]$w) {
  $h = $w * $logoImg.Height / $logoImg.Width
  # white rounded plate so the logo reads on the navy background
  $pad = $w * 0.08; $rx = $cx - $w / 2 - $pad; $ry = $cy - $h / 2 - $pad; $rw = $w + 2 * $pad; $rh = $h + 2 * $pad; $d = $rh * 0.35
  $gp = New-Object Drawing.Drawing2D.GraphicsPath
  $gp.AddArc($rx, $ry, $d, $d, 180, 90); $gp.AddArc($rx + $rw - $d, $ry, $d, $d, 270, 90)
  $gp.AddArc($rx + $rw - $d, $ry + $rh - $d, $d, $d, 0, 90); $gp.AddArc($rx, $ry + $rh - $d, $d, $d, 90, 90); $gp.CloseFigure()
  $g.FillPath([Drawing.Brushes]::White, $gp); $gp.Dispose()
  $g.DrawImage($logoImg, [single]($cx - $w / 2), [single]($cy - $h / 2), [single]$w, [single]$h)
}
function Save-Bmp24($bmp, [string]$path) {
  $o = New-Object Drawing.Bitmap $bmp.Width, $bmp.Height, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
  $g = [Drawing.Graphics]::FromImage($o); $g.DrawImage($bmp, 0, 0, $bmp.Width, $bmp.Height); $g.Dispose(); $o.Save($path, [Drawing.Imaging.ImageFormat]::Bmp); $o.Dispose()
}

# side picture (welcome + finish pages)
$W = 328; $H = 628
$b, $g = New-Canvas $W $H
$br = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0, 0, $W, $H), $navy2, $navy, 90.0
$g.FillRectangle($br, 0, 0, $W, $H); $br.Dispose()
Add-Glow $g 30 40 300 $blue 120; Add-Glow $g 320 560 260 $orange 55
Add-Logo $g ($W / 2) 150 220
$sf = New-Object Drawing.StringFormat; $sf.Alignment = 'Center'
$f1 = New-Object Drawing.Font 'Segoe UI', 52, ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)
$g.DrawString('VAANI', $f1, [Drawing.Brushes]::White, (New-Object Drawing.RectangleF 0, 250, $W, 70), $sf)
$f2 = New-Object Drawing.Font 'Segoe UI', 20, ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
$g.DrawString('your personal AI companion', $f2, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 200, 208, 240))), (New-Object Drawing.RectangleF 0, 322, $W, 34), $sf)
$pen = New-Object Drawing.Pen $orange, 3; $g.DrawLine($pen, ($W / 2 - 30), 366, ($W / 2 + 30), 366); $pen.Dispose()
$f3 = New-Object Drawing.Font 'Segoe UI', 16, ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
$g.DrawString('VAANI', $f3, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 155, 161, 172))), (New-Object Drawing.RectangleF 0, 585, $W, 28), $sf)
$g.Dispose(); Save-Bmp24 $b (Join-Path $OutDir 'wizard-side.bmp'); $b.Dispose()

# small picture (top right of inner pages)
$S = 110
$b, $g = New-Canvas $S $S
$br = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0, 0, $S, $S), $navy2, $navy, 90.0
$g.FillRectangle($br, 0, 0, $S, $S); $br.Dispose()
Add-Logo $g ($S / 2) ($S / 2) 78
$g.Dispose(); Save-Bmp24 $b (Join-Path $OutDir 'wizard-small.bmp'); $b.Dispose()
$logoImg.Dispose()
Write-Host "art written: $OutDir"
