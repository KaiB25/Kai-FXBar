# Draws the plugin icons (a lightning bolt on a rounded square) with System.Drawing.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\plugin\icons'))
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Icon([int]$size, [string]$path) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.Clear([System.Drawing.Color]::Transparent)
  $r = [Math]::Max(2, [int]($size * 0.22))
  $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $r * 2; $w = $size - 1
  $gp.AddArc(0, 0, $d, $d, 180, 90); $gp.AddArc($w - $d, 0, $d, $d, 270, 90)
  $gp.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $gp.AddArc(0, $w - $d, $d, $d, 90, 90); $gp.CloseFigure()
  $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 61, 142, 240))), $gp)
  $s = $size / 48.0
  $pts = @(@(27,6), @(12,27), @(23,27), @(19,42), @(36,19), @(25,19), @(29,6)) | ForEach-Object { New-Object System.Drawing.PointF ([float]($_[0] * $s)), ([float]($_[1] * $s)) }
  $g.FillPolygon([System.Drawing.Brushes]::White, [System.Drawing.PointF[]]$pts)
  $g.Dispose()
  $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
}

New-Icon 23 (Join-Path $OutDir 'panel.png')
New-Icon 46 (Join-Path $OutDir 'panel@2x.png')
New-Icon 48 (Join-Path $OutDir 'plugin.png')
New-Icon 96 (Join-Path $OutDir 'plugin@2x.png')
Get-ChildItem $OutDir | Select-Object Name, Length
