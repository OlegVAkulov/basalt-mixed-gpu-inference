# Генератор иконки Qwen Launcher: многоразмерный .ico (16/24/32/48/64/128/256).
# Дизайн: силуэт кнопки питания внутри контура микросхемы, графитово-синяя гамма приложения.
# Запуск: Windows PowerShell 5.1 (System.Drawing). Файл .ico перезаписывается.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\src\QwenLauncher\assets'
$outDir = [System.IO.Path]::GetFullPath($outDir)
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$icoPath = Join-Path $outDir 'app-icon.ico'

$Graphite   = [System.Drawing.Color]::FromArgb(255, 35, 40, 46)    # #23282E — фон приложения
$ChipBlue   = [System.Drawing.Color]::FromArgb(255, 71, 137, 192)  # #4789C0 — контур микросхемы
$PowerBlue  = [System.Drawing.Color]::FromArgb(255, 185, 217, 242) # #B9D9F2 — символ питания (хорошо читаем в центре)

function New-IconBitmap([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic

    # Фон: скруглённый графитовый квадрат.
    $radius = [math]::Max(2, $S * 0.215)
    $bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bgPath.AddArc(0, 0, $radius * 2, $radius * 2, 180, 90)
    $bgPath.AddArc($S - $radius * 2, 0, $radius * 2, $radius * 2, 270, 90)
    $bgPath.AddArc($S - $radius * 2, $S - $radius * 2, $radius * 2, $radius * 2, 0, 90)
    $bgPath.AddArc(0, $S - $radius * 2, $radius * 2, $radius * 2, 90, 90)
    $bgPath.CloseFigure()
    $bgBrush = New-Object System.Drawing.SolidBrush $Graphite
    $g.FillPath($bgBrush, $bgPath)
    $bgBrush.Dispose(); $bgPath.Dispose()

    # Контур микросхемы: скруглённый квадрат по центру.
    $small = $S -le 24
    $chipSide = $S * ($(if ($small) { 0.66 } else { 0.58 }))
    $chipX = ($S - $chipSide) / 2
    $chipStroke = [math]::Max(1.4, $S * ($(if ($small) { 0.085 } else { 0.052 })))
    $chipRadius = $chipSide * 0.22

    $chipPen = New-Object System.Drawing.Pen $ChipBlue, $chipStroke
    $chipPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $chipPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $chipPath.AddArc($chipX, $chipX, $chipRadius * 2, $chipRadius * 2, 180, 90)
    $chipPath.AddArc($chipX + $chipSide - $chipRadius * 2, $chipX, $chipRadius * 2, $chipRadius * 2, 270, 90)
    $chipPath.AddArc($chipX + $chipSide - $chipRadius * 2, $chipX + $chipSide - $chipRadius * 2, $chipRadius * 2, $chipRadius * 2, 0, 90)
    $chipPath.AddArc($chipX, $chipX + $chipSide - $chipRadius * 2, $chipRadius * 2, $chipRadius * 2, 90, 90)
    $chipPath.CloseFigure()
    $g.DrawPath($chipPen, $chipPath)
    $chipPath.Dispose()

    # Выводы микросхемы (только для размеров от 48: на 16–32 они читаются как шум).
    if ($S -ge 48) {
        $pinLen = $S * 0.08
        $pinPen = New-Object System.Drawing.Pen $ChipBlue, $chipStroke
        $pinPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pinPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        foreach ($frac in @(0.25, 0.5, 0.75)) {
            $p = $chipX + $chipSide * $frac
            # верх и низ
            $g.DrawLine($pinPen, $p, $chipX - $pinLen * 0.6, $p, $chipX + $chipStroke * 0.4)
            $g.DrawLine($pinPen, $p, $chipX + $chipSide - $chipStroke * 0.4, $p, $chipX + $chipSide + $pinLen * 0.6)
            # лево и право
            $g.DrawLine($pinPen, $chipX - $pinLen * 0.6, $p, $chipX + $chipStroke * 0.4, $p)
            $g.DrawLine($pinPen, $chipX + $chipSide - $chipStroke * 0.4, $p, $chipX + $chipSide + $pinLen * 0.6, $p)
        }
        $pinPen.Dispose()
    }

    # Символ питания: кольцо с разрывом сверху и вертикальная линия.
    $cx = $S / 2.0
    $cy = $S / 2.0
    $ringR = $S * 0.165
    $ringW = [math]::Max(1.6, $S * ($(if ($small) { 0.095 } else { 0.075 })))
    $gapHalf = 40.0  # градусов

    $powerPen = New-Object System.Drawing.Pen $PowerBlue, $ringW
    $powerPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $powerPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    # Дуга кольца: разрыв по центру верха (270° в осях GDI+, где 0° — вверх по X, угол растёт по часовой).
    $arcRect = New-Object System.Drawing.RectangleF ([float]($cx - $ringR)), ([float]($cy - $ringR)), ([float]($ringR * 2)), ([float]($ringR * 2))
    $g.DrawArc($powerPen, $arcRect, [float](270 + $gapHalf), [float](360 - 2 * $gapHalf))

    # Вертикальная линия символа: от разрыва кольца почти к его центру.
    $barTop = $cy - $ringR * 1.38
    $barBottom = $cy - $ringR * 0.12
    $g.DrawLine($powerPen, [float]$cx, [float]$barTop, [float]$cx, [float]$barBottom)
    $powerPen.Dispose()

    $g.Dispose()
    return $bmp
}

function Get-PngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
    # Унарная запятая: не давать PowerShell развернуть byte[] в Object[].
    return ,$bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $images += ,@{ Size = $s; Png = Get-PngBytes $bmp }
    $bmp.Dispose()
}

# Превью 256 для визуальной проверки.
$previewDir = Join-Path $PSScriptRoot '..\.tmp'
$previewDir = [System.IO.Path]::GetFullPath($previewDir)
New-Item -ItemType Directory -Force -Path $previewDir | Out-Null
[System.IO.File]::WriteAllBytes((Join-Path $previewDir 'icon-256.png'), $images[$sizes.Count - 1].Png)
foreach ($s in @(16, 24, 32, 48)) {
    $idx = [array]::IndexOf($sizes, $s)
    $bmp = New-IconBitmap $s
    [System.IO.File]::WriteAllBytes((Join-Path $previewDir "icon-$s.png"), (Get-PngBytes $bmp))
    $bmp.Dispose()
}

# Сборка ICO: заголовок + директория записей + PNG-данные каждого размера.
$count = $images.Count
$stream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $stream

$writer.Write([uint16]0)   # reserved
$writer.Write([uint16]1)   # type: icon
$writer.Write([uint16]$count)

$offset = 6 + 16 * $count
foreach ($img in $images) {
    $w = $img.Size; $h = $img.Size
    $writer.Write([byte]($(if ($w -ge 256) { 0 } else { $w })))
    $writer.Write([byte]($(if ($h -ge 256) { 0 } else { $h })))
    $writer.Write([byte]0)  # color count
    $writer.Write([byte]0)  # reserved
    $writer.Write([uint16]1)  # planes
    $writer.Write([uint16]32) # bit count
    $writer.Write([uint32]$img.Png.Length)
    $writer.Write([uint32]$offset)
    $offset += $img.Png.Length
}
foreach ($img in $images) { $writer.Write($img.Png) }

$writer.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $stream.ToArray())
$writer.Dispose(); $stream.Dispose()

Write-Output ("ICO: {0} ({1:N0} байт, размеры: {2})" -f $icoPath, (Get-Item $icoPath).Length, ($sizes -join ', '))