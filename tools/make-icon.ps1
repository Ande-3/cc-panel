# 生成多尺寸 app.ico（圆角渐变 + 白色 C），供 csproj 的 ApplicationIcon 使用
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$sizeList = @(16, 24, 32, 48, 64, 128, 256)
$images = New-Object System.Collections.ArrayList

foreach ($size in $sizeList) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($size * 0.03)
    $rect = [System.Drawing.RectangleF]::new($pad, $pad, [float]($size - 2 * $pad), [float]($size - 2 * $pad))
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        $rect,
        [System.Drawing.Color]::FromArgb(124, 58, 237),
        [System.Drawing.Color]::FromArgb(37, 99, 235),
        45.0)
    $g.FillEllipse($brush, $rect)

    $font = [System.Drawing.Font]::new(
        "Segoe UI",
        [float]($size * 0.56),
        [System.Drawing.FontStyle]::Bold,
        [System.Drawing.GraphicsUnit]::Pixel)
    $fmt = [System.Drawing.StringFormat]::new()
    $fmt.Alignment = [System.Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
    $textRect = [System.Drawing.RectangleF]::new(0, [float]($size * 0.02), $size, $size)
    $g.DrawString("C", $font, [System.Drawing.Brushes]::White, $textRect, $fmt)

    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [void]$images.Add(@{ Size = $size; Bytes = $ms.ToArray() })

    $font.Dispose()
    $fmt.Dispose()
    $brush.Dispose()
    $g.Dispose()
    $bmp.Dispose()
    $ms.Dispose()
}

$outPath = Join-Path (Split-Path $PSScriptRoot -Parent) "app.ico"
$fs = [System.IO.File]::Create($outPath)
$bw = [System.IO.BinaryWriter]::new($fs)

$bw.Write([UInt16]0)              # reserved
$bw.Write([UInt16]1)              # type: icon
$bw.Write([UInt16]$images.Count)  # count

$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $dim = if ($img.Size -ge 256) { 0 } else { $img.Size }
    $bw.Write([byte]$dim)                 # width
    $bw.Write([byte]$dim)                 # height
    $bw.Write([byte]0)                    # color count
    $bw.Write([byte]0)                    # reserved
    $bw.Write([UInt16]1)                  # planes
    $bw.Write([UInt16]32)                 # bit count
    $bw.Write([UInt32]$img.Bytes.Length)  # bytes in resource
    $bw.Write([UInt32]$offset)            # image offset
    $offset += $img.Bytes.Length
}

foreach ($img in $images) {
    $bw.Write([byte[]]$img.Bytes)
}

$bw.Flush()
$bw.Close()
$fs.Close()

Write-Host "图标已生成：$outPath"
