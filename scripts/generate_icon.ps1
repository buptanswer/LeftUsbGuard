$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir
$outPath = Join-Path $rootDir "assets\app.ico"
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outPath) | Out-Null

function Render-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.06

    # Rounded dark slate shield/squircle background
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, ($s - 2 * $pad), ($s - 2 * $pad))
    $radius = $s * 0.24
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 22, 30, 44),
        [System.Drawing.Color]::FromArgb(255, 13, 18, 28)
    )
    $g.FillPath($bgBrush, $path)

    $borderW = [Math]::Max(1.4, $s * 0.055)
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 52, 211, 153), $borderW)
    $g.DrawPath($borderPen, $path)

    # Crisp USB Trident symbol in emerald/cyan
    $accent = [System.Drawing.Color]::FromArgb(255, 74, 222, 128)
    $accentBrush = New-Object System.Drawing.SolidBrush($accent)
    $stroke = [Math]::Max(1.6, $s * 0.075)
    $usbPen = New-Object System.Drawing.Pen($accent, $stroke)
    $usbPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $usbPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $usbPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $cx = $s * 0.50
    $botY = $s * 0.77
    $topY = $s * 0.24

    # Main stem
    $g.DrawLine($usbPen, $cx, $botY, $cx, $topY)

    # Bottom circle node
    $rBot = $s * 0.095
    $g.FillEllipse($accentBrush, $cx - $rBot, $botY - $rBot, $rBot * 2, $rBot * 2)

    # Top arrow head
    $aw = $s * 0.095
    $ah = $s * 0.11
    $tri = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($cx, ($topY - $ah * 0.75))),
        (New-Object System.Drawing.PointF(($cx - $aw), ($topY + $ah * 0.45))),
        (New-Object System.Drawing.PointF(($cx + $aw), ($topY + $ah * 0.45)))
    )
    $g.FillPolygon($accentBrush, $tri)

    # Left branch (circle tip)
    $lx = $s * 0.29
    $ly = $s * 0.44
    $g.DrawLine($usbPen, $cx, $s * 0.62, $lx, $s * 0.52)
    $g.DrawLine($usbPen, $lx, $s * 0.52, $lx, $ly)
    $rL = $s * 0.068
    $g.FillEllipse($accentBrush, $lx - $rL, $ly - $rL, $rL * 2, $rL * 2)

    # Right branch (square tip)
    $rx = $s * 0.71
    $ry = $s * 0.39
    $g.DrawLine($usbPen, $cx, $s * 0.56, $rx, $s * 0.47)
    $g.DrawLine($usbPen, $rx, $s * 0.47, $rx, $ry)
    $sq = $s * 0.115
    $g.FillRectangle($accentBrush, $rx - $sq / 2, $ry - $sq / 2, $sq, $sq)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose()
    $usbPen.Dispose()
    $accentBrush.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $path.Dispose()
    $g.Dispose()
    $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 32, 48, 256)
$images = @()
foreach ($sz in $sizes) {
    $images += ,(Render-IconPng $sz)
}

# Write standard ICO container with PNG payloads
$outStream = [System.IO.File]::Create($outPath)
$bw = New-Object System.IO.BinaryWriter($outStream)
try {
    $bw.Write([UInt16]0)             # Reserved
    $bw.Write([UInt16]1)             # Type = Icon
    $bw.Write([UInt16]$sizes.Count)  # Image count

    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        $b = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $data = $images[$i]
        $bw.Write($b)                     # Width
        $bw.Write($b)                     # Height
        $bw.Write([byte]0)                # Color palette
        $bw.Write([byte]0)                # Reserved
        $bw.Write([UInt16]1)              # Color planes
        $bw.Write([UInt16]32)             # Bits per pixel
        $bw.Write([UInt32]$data.Length)   # Size in bytes
        $bw.Write([UInt32]$offset)        # Offset
        $offset += $data.Length
    }
    foreach ($data in $images) {
        $bw.Write($data)
    }
}
finally {
    $bw.Dispose()
    $outStream.Dispose()
}

Write-Output ("Generated icon: {0} ({1:N0} bytes)" -f $outPath, (Get-Item $outPath).Length)
