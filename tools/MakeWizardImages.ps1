# ByeByeBit — картинки для мастера установки (Inno Setup): боковая панель и значок в шапке.
# Запуск:  powershell -ExecutionPolicy Bypass -File tools\MakeWizardImages.ps1
param([string]$OutDir = (Join-Path $PSScriptRoot "..\installer\images"))
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$logo = [System.Drawing.Image]::FromFile((Resolve-Path (Join-Path $PSScriptRoot "..\Assets\byebyebit.png")))

$bgTop = [System.Drawing.Color]::FromArgb(255, 24, 25, 32)
$bgBottom = [System.Drawing.Color]::FromArgb(255, 11, 12, 16)
$cyan = [System.Drawing.Color]::FromArgb(255, 235, 235, 238)
$magenta = [System.Drawing.Color]::FromArgb(255, 130, 131, 138)

function Save-Bmp($bmp, $path) {
    # 24-битный BMP — самый совместимый формат для Inno Setup
    $flat = New-Object System.Drawing.Bitmap($bmp.Width, $bmp.Height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($flat)
    $g.DrawImage($bmp, 0, 0, $bmp.Width, $bmp.Height)
    $g.Dispose()
    $flat.Save($path, [System.Drawing.Imaging.ImageFormat]::Bmp)
    $flat.Dispose()
}

function Draw-Side([int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush((New-Object System.Drawing.Point(0, 0)), (New-Object System.Drawing.Point(0, $h)), $bgTop, $bgBottom)
    $g.FillRectangle($bg, 0, 0, $w, $h)

    $k = $w / 164.0
    # рассыпающиеся «биты» снизу вверх
    $rnd = New-Object System.Random(7)
    for ($i = 0; $i -lt 46; $i++) {
        $t = $rnd.NextDouble()
        $x = [single]($rnd.NextDouble() * $w)
        $y = [single]($h * (0.42 + 0.58 * $t))
        $s = [single]([Math]::Max(1, (1 + 4 * $rnd.NextDouble()) * $k))
        $a = [int](25 + 150 * $t)
        $c = if ($rnd.NextDouble() -lt 0.55) { $cyan } else { $magenta }
        $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($a, $c))
        $g.FillRectangle($b, $x, $y, $s, $s); $b.Dispose()
    }

    # логотип
    $ls = [int](92 * $k)
    $g.DrawImage($logo, [int](($w - $ls) / 2), [int](58 * $k), $ls, $ls)

    # название и подпись
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'
    $f1 = New-Object System.Drawing.Font("Segoe UI Semibold", [single](15 * $k), [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $f2 = New-Object System.Drawing.Font("Segoe UI", [single](10 * $k), [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 236, 237, 241))
    $grey = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 154, 159, 172))
    $g.DrawString("ByeByeBit", $f1, $white, (New-Object System.Drawing.RectangleF(0, [single](166 * $k), $w, [single](24 * $k))), $sf)
    $g.DrawString("удаляю под чистую", $f2, $grey, (New-Object System.Drawing.RectangleF(0, [single](190 * $k), $w, [single](18 * $k))), $sf)
    $g.Dispose()
    return $bmp
}

function Draw-Small([int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.Clear([System.Drawing.Color]::FromArgb(255, 17, 18, 22))
    $s = [int]([Math]::Min($w, $h) * 0.92)
    $g.DrawImage($logo, [int](($w - $s) / 2), [int](($h - $s) / 2), $s, $s)
    $g.Dispose()
    return $bmp
}

$side = @(@(164, 314), @(192, 386), @(246, 459), @(273, 556), @(328, 604), @(355, 700), @(410, 797))
$small = @(@(55, 55), @(64, 68), @(83, 80), @(92, 97), @(110, 106), @(119, 123), @(138, 140))
$i = 0
foreach ($s in $side) { $b = Draw-Side $s[0] $s[1]; Save-Bmp $b (Join-Path $OutDir ("side_{0}.bmp" -f $i)); $b.Dispose(); $i++ }
$i = 0
foreach ($s in $small) { $b = Draw-Small $s[0] $s[1]; Save-Bmp $b (Join-Path $OutDir ("small_{0}.bmp" -f $i)); $b.Dispose(); $i++ }
$logo.Dispose()
Write-Host "Готово: $OutDir"
