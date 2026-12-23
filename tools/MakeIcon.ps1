# ByeByeBit — генератор фирменной иконки.
# Тёмный скруглённый квадрат, неоновый пиксельный бит «0/1», где «1» рассыпается на частицы.
# Пишет Assets\byebyebit.ico (16, 24, 32, 48, 64, 128, 256) и Assets\byebyebit.png (256).
# Запуск:  powershell -ExecutionPolicy Bypass -File tools\MakeIcon.ps1

param(
    [string]$OutDir = (Join-Path $PSScriptRoot "..\Assets")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Пиксельные глифы 5x7
$zero = @(".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###.")
$one  = @("..#..", ".##..", "#.#..", "..#..", "..#..", "..#..", "####.")

# Частицы, отлетающие от «1»: dx, dy (в клетках от правого края «1»), размер (доля клетки), прозрачность
$particles = @(
    @(0.15, 5.85, 0.95, 255), @(0.95, 4.60, 0.75, 235), @(1.55, 3.30, 0.62, 210),
    @(0.70, 2.10, 0.55, 190), @(2.25, 1.65, 0.48, 170), @(1.70, 0.25, 0.40, 150),
    @(2.75, 3.95, 0.36, 130), @(2.95, 0.90, 0.30, 110), @(2.35, -0.45, 0.26, 90),
    @(3.20, 2.55, 0.22, 75)
)

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Mix([System.Drawing.Color]$a, [System.Drawing.Color]$b, [double]$t) {
    $r = [int]($a.R + ($b.R - $a.R) * $t)
    $g = [int]($a.G + ($b.G - $a.G) * $t)
    $bl = [int]($a.B + ($b.B - $a.B) * $t)
    return [System.Drawing.Color]::FromArgb(255, $r, $g, $bl)
}

# Хромированный пиксель: вертикальный градиент «металл» по всей высоте глифа + мягкий белый ореол
$script:ChromeTop = 0; $script:ChromeBottom = 1
function Draw-Pixel($g, [single]$x, [single]$y, [single]$size, [System.Drawing.Color]$color, [int]$alpha, [bool]$glow) {
    if ($glow) {
        foreach ($layer in @(@(0.3, 14))) {
            $pad = $size * $layer[0]
            $a = [int]($layer[1] * $alpha / 255)
            $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($a, 255, 255, 255))
            $g.FillRectangle($brush, [single]($x - $pad), [single]($y - $pad), [single]($size + 2 * $pad), [single]($size + 2 * $pad))
            $brush.Dispose()
        }
    }
    # тон пикселя зависит от высоты: сверху почти белый, снизу графит — как у отполированного металла
    $span = [Math]::Max(1, $script:ChromeBottom - $script:ChromeTop)
    $t = [Math]::Min(1, [Math]::Max(0, ($y - $script:ChromeTop) / $span))
    $tone = Mix ([System.Drawing.Color]::FromArgb(255, 246, 246, 248)) ([System.Drawing.Color]::FromArgb(255, 118, 120, 128)) $t
    $gap = if ($size -ge 8) { [single]($size * 0.07) } else { [single]0 }
    $core = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($alpha, $tone))
    $g.FillRectangle($core, [single]($x + $gap), [single]($y + $gap), [single]($size - 2 * $gap), [single]($size - 2 * $gap))
    $core.Dispose()
    if ($size -ge 8) {
        # блик по верхней кромке и тень по нижней — объём «плитки»
        $hl = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb([int](110 * $alpha / 255), 255, 255, 255))
        $g.FillRectangle($hl, [single]($x + $gap), [single]($y + $gap), [single]($size - 2 * $gap), [single]($size * 0.14))
        $hl.Dispose()
        $sh = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb([int](70 * $alpha / 255), 0, 0, 0))
        $g.FillRectangle($sh, [single]($x + $gap), [single]($y + $size - $gap - $size * 0.14), [single]($size - 2 * $gap), [single]($size * 0.14))
        $sh.Dispose()
    }
}

function Draw-Icon([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap($S, $S, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Фон: тёмный скруглённый квадрат с лёгким градиентом и тонкой рамкой
    $m = [single][Math]::Max(0.5, $S * 0.03)
    $rect = New-RoundRect $m $m ([single]($S - 2 * $m)) ([single]($S - 2 * $m)) ([single]($S * 0.2))
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($S, $S)),
        [System.Drawing.Color]::FromArgb(255, 40, 40, 44),
        [System.Drawing.Color]::FromArgb(255, 12, 12, 14))
    $g.FillPath($bg, $rect)
    $bg.Dispose()
    if ($S -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 70, 70, 76)), ([single][Math]::Max(1, $S / 128))
        $g.DrawPath($pen, $rect)
        $pen.Dispose()
    }

    $cyan = [System.Drawing.Color]::FromArgb(255, 0, 229, 255)
    $magenta = [System.Drawing.Color]::FromArgb(255, 255, 46, 136)
    $glow = $S -ge 48

    # Сетка: «0» (5) + зазор (1) + «1» (5) + место под частицы (~3) = 14 клеток
    $cell = [Math]::Max(1, [Math]::Floor($S / 16.0))
    $x0 = [Math]::Floor(($S - 14 * $cell) / 2.0)
    $y0 = [Math]::Floor(($S - 7 * $cell) / 2.0)
    $script:ChromeTop = $y0; $script:ChromeBottom = $y0 + 6 * $cell

    if ($S -lt 48) { $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::None }

    for ($r = 0; $r -lt 7; $r++) {
        for ($c = 0; $c -lt 5; $c++) {
            if ($zero[$r][$c] -eq '#') {
                Draw-Pixel $g ([single]($x0 + $c * $cell)) ([single]($y0 + $r * $cell)) ([single]$cell) $cyan 255 $glow
            }
        }
    }

    $xOne = $x0 + 6 * $cell
    for ($r = 0; $r -lt 7; $r++) {
        for ($c = 0; $c -lt 5; $c++) {
            if ($one[$r][$c] -eq '#') {
                Draw-Pixel $g ([single]($xOne + $c * $cell)) ([single]($y0 + $r * $cell)) ([single]$cell) $magenta 255 $glow
            }
        }
    }

    # Рассыпание: частицы уходят вправо-вверх и меняют цвет с маджента на циан
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $count = if ($S -le 16) { 3 } elseif ($S -le 32) { 6 } else { $particles.Count }
    $baseX = $xOne + 4 * $cell
    for ($i = 0; $i -lt $count; $i++) {
        $p = $particles[$i]
        $t = $i / [double]([Math]::Max(1, $particles.Count - 1))
        $size = [single][Math]::Max(1, $cell * $p[2])
        $px = [single]($baseX + $p[0] * $cell)
        $py = [single]($y0 + $p[1] * $cell)
        if ($px + $size -gt $S - $m) { $px = [single]($S - $m - $size - 1) }
        Draw-Pixel $g $px $py $size $cyan ([int]$p[3]) $false
    }

    $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width
    $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $raw = New-Object byte[] ($stride * $h)
    [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
    $bmp.UnlockBits($data)

    $maskStride = [int]([Math]::Floor(($w + 31) / 32) * 4)
    $ms = New-Object IO.MemoryStream
    $bw = New-Object IO.BinaryWriter($ms)
    # BITMAPINFOHEADER (высота удвоена: XOR-картинка + AND-маска)
    $bw.Write([int]40)
    $bw.Write([int]$w)
    $bw.Write([int]($h * 2))
    $bw.Write([int16]1)
    $bw.Write([int16]32)
    $bw.Write([int]0)
    $bw.Write([int]($w * $h * 4 + $maskStride * $h))
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        $bw.Write($raw, $y * $stride, $w * 4)
    }
    $bw.Write((New-Object byte[] ($maskStride * $h)))
    $bw.Flush()
    return ,$ms.ToArray()
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
foreach ($s in $sizes) {
    $bmp = Draw-Icon $s
    if ($s -eq 256) {
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $ms.ToArray()
        $bmp.Save((Join-Path $OutDir "byebyebit.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    else {
        $bytes = Get-DibBytes $bmp
    }
    $images += , @($s, $bytes)
    $bmp.Dispose()
}

$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter($out)
$w.Write([int16]0)              # reserved
$w.Write([int16]1)              # тип: иконка
$w.Write([int16]$images.Count)  # количество кадров
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $s = $img[0]
    $b = [byte[]]$img[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim)
    $w.Write([byte]$dim)
    $w.Write([byte]0)
    $w.Write([byte]0)
    $w.Write([int16]1)
    $w.Write([int16]32)
    $w.Write([int]$b.Length)
    $w.Write([int]$offset)
    $offset += $b.Length
}
foreach ($img in $images) { $w.Write([byte[]]$img[1]) }
$w.Flush()

$icoPath = Join-Path $OutDir "byebyebit.ico"
[IO.File]::WriteAllBytes($icoPath, $out.ToArray())
Write-Host "Готово: $icoPath ($($sizes -join ', ') px) и byebyebit.png"
