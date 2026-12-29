# 生成 MarkIn 沉稳工业风 3D 图标（深钛灰底座 + 磨砂银白端正文档卡片 + 利落折角，克制专业）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path -Parent $PSScriptRoot
$icoPath = Join-Path $repo 'MarkIn.ico'
$previewPng = Join-Path $repo '.temp\markin-icon-preview.png'
$assetsPng = Join-Path $repo 'Assets\markin-icon.png'

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2.0
    $gp.AddArc($x, $y, $d, $d, 180, 90)
    $gp.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $gp.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $gp.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $gp.CloseFigure()
    return $gp
}

function Render-MarkInBitmap([int]$size) {
    $s = [Math]::Max(256, $size * 4)
    $hi = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($hi)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # 1. 底层纯净磨砂白立体底页（右下仅克制微露一道约 5% 精致边角）
    $baseW = $s * 0.72
    $baseH = $s * 0.77
    $baseX = $s * 0.165
    $baseY = $s * 0.145
    $radius = $s * 0.13
    $thick = [int]($s * 0.036)

    for ($step = $thick; $step -ge 1; $step--) {
        $p = New-RoundedRectPath $baseX ($baseY + $step) $baseW $baseH $radius
        $br = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 198, 208, 224))
        $g.FillPath($br, $p)
        $br.Dispose(); $p.Dispose()
    }
    $basePath = New-RoundedRectPath $baseX $baseY $baseW $baseH $radius
    $baseBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF([float]$baseX, [float]$baseY)),
        (New-Object System.Drawing.PointF([float]($baseX + $baseW), [float]($baseY + $baseH))),
        [System.Drawing.Color]::FromArgb(255, 250, 252, 255),
        [System.Drawing.Color]::FromArgb(255, 228, 234, 244))
    $g.FillPath($baseBrush, $basePath)
    $baseBrush.Dispose(); $basePath.Dispose()

    # 2. 上层清爽高级靛紫主卡片（端正大气，与底层保持约 5% 细腻错落）
    $cardW = $s * 0.71
    $cardH = $s * 0.76
    $cardX = $s * 0.115
    $cardY = $s * 0.095
    $cardR = $s * 0.125

    # 柔和接触阴影
    for ($sh = 4; $sh -ge 1; $sh--) {
        $sp = New-RoundedRectPath ($cardX + $sh * $s * 0.006) ($cardY + $sh * $s * 0.008) $cardW $cardH $cardR
        $sbr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(30, 30, 27, 75))
        $g.FillPath($sbr, $sp)
        $sbr.Dispose(); $sp.Dispose()
    }

    # 卡片微厚度边缘
    for ($step = [int]($s * 0.032); $step -ge 1; $step--) {
        $p = New-RoundedRectPath $cardX ($cardY + $step) $cardW $cardH $cardR
        $br = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 67, 56, 202))
        $g.FillPath($br, $p)
        $br.Dispose(); $p.Dispose()
    }

    $cardPath = New-RoundedRectPath $cardX $cardY $cardW $cardH $cardR
    $cardBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF([float]$cardX, [float]$cardY)),
        (New-Object System.Drawing.PointF([float]($cardX + $cardW), [float]($cardY + $cardH))),
        [System.Drawing.Color]::FromArgb(255, 129, 140, 248),
        [System.Drawing.Color]::FromArgb(255, 79, 70, 229))
    $g.FillPath($cardBrush, $cardPath)

    # 精致高光内描边
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 255, 255, 255), [float]($s * 0.008))
    $g.DrawPath($borderPen, $cardPath)
    $borderPen.Dispose(); $cardBrush.Dispose(); $cardPath.Dispose()

    # 3. 居中端正的纯白 M 几何字标 + 两条柔和半透明白排版横线
    $cxStart = $cardX + $cardW * 0.20
    $cxEnd = $cardX + $cardW * 0.80
    $myTop = $cardY + $cardH * 0.21
    $myBot = $cardY + $cardH * 0.49

    $penM = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(250, 255, 255, 255), [float]($s * 0.056))
    $penM.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $penM.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $penM.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $g.DrawLines($penM, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF([float]$cxStart, [float]$myBot)),
        (New-Object System.Drawing.PointF([float]$cxStart, [float]$myTop)),
        (New-Object System.Drawing.PointF([float](($cxStart + $cxEnd) / 2.0), [float]($myTop + ($myBot - $myTop) * 0.56))),
        (New-Object System.Drawing.PointF([float]$cxEnd, [float]$myTop)),
        (New-Object System.Drawing.PointF([float]$cxEnd, [float]$myBot))
    ))

    # 下方两条柔白排版线
    $penLine = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(190, 224, 231, 255), [float]($s * 0.036))
    $penLine.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $penLine.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($penLine, [float]$cxStart, [float]($cardY + $cardH * 0.65), [float]$cxEnd, [float]($cardY + $cardH * 0.65))
    $g.DrawLine($penLine, [float]$cxStart, [float]($cardY + $cardH * 0.77), [float]($cxStart + ($cxEnd - $cxStart) * 0.62), [float]($cardY + $cardH * 0.77))

    $penM.Dispose(); $penLine.Dispose()
    $g.Dispose()

    if ($s -eq $size) { return $hi }
    $out = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g2 = [System.Drawing.Graphics]::FromImage($out)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g2.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g2.DrawImage($hi, 0, 0, $size, $size)
    $g2.Dispose(); $hi.Dispose()
    return $out
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($sz in $sizes) {
    $bmp = Render-MarkInBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    if ($sz -eq 256) {
        [IO.File]::WriteAllBytes($previewPng, $bytes)
        [IO.File]::WriteAllBytes($assetsPng, $bytes)
    }
    $frames += [PSCustomObject]@{ Size = $sz; Bytes = $bytes }
    $ms.Dispose(); $bmp.Dispose()
}

$fs = [IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$frames.Count)

$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
    $bw.Write($dim)
    $bw.Write($dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$f.Bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $f.Bytes.Length
}
foreach ($f in $frames) {
    $bw.Write($f.Bytes)
}
$bw.Dispose(); $fs.Dispose()
Write-Output "GENERATED: $icoPath ($((Get-Item $icoPath).Length) bytes)"
