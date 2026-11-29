#Requires -Version 5.1
<#
    make-icons.ps1

    アプリのアイコン (app.ico と icon_<大きさ>.png) を、原本 icon_1024.png から作り直す。

    なぜ要るか: 作者の原本は、絵 (フォルダーの形) のまわりに透明な余白が多く、絵の幅が枠の 84% ほどしかない。
    他のアプリのアイコン (エクスプローラー、Chrome など) は枠の 97〜100% を使うので、並ぶと TND Finder だけ小さく見える。
    ここでは絵の色も形も変えずに、絵の左右が枠いっぱいになる大きさで置き直す (エクスプローラーのフォルダーと同じ使い方)。

    やること:
      1. icon_1024.png から絵の範囲 (不透明度が 24/255 を超える画素の外接矩形。薄い影は含めない) を測る。
      2. 大きさごとに、絵の幅 = 枠の幅、左右は中央、上下は中央 (下の辺は画素の境目に合わせる) で縮小して描く。
      3. app.ico (16・20・24・32・40・48・64・128・256 の 9 枚。どれも PNG 形式の 32 ビット) と、
         icon_16・20・24・32・48・256.png を書き出す。icon_1024.png (原本) は書き換えない。

    本番機では実行しない。開発機でのみ使う。出力は src\TndFinder.App\Assets (git 管理) なので、結果は git の差分で見られる。

    実行:   powershell -File tools\MakeIcons\make-icons.ps1
    余白を残す (枠の幅に対する左右それぞれの余白の割合。既定は 0 = 枠いっぱい):
            powershell -File tools\MakeIcons\make-icons.ps1 -MarginFraction 0.03
    別のフォルダーへ出す (見比べるとき):
            powershell -File tools\MakeIcons\make-icons.ps1 -OutDir <フォルダー>
#>

[CmdletBinding()]
param(
    # 省略すると src\TndFinder.App\Assets\icon_1024.png
    [string]$Source,
    # 省略すると src\TndFinder.App\Assets
    [string]$OutDir,
    [ValidateRange(0.0, 0.2)]
    [double]$MarginFraction = 0.0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# app.ico に入れる大きさ (作者の app.ico と同じ 9 枚) と、PNG でも書き出す大きさ (作者の予備と同じ)。
$IcoSizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$PngSizes = 16, 20, 24, 32, 48, 256
# 絵と見なす不透明度の下限。原本には不透明度 1〜24 のごく薄い影があり、それは絵の範囲に入れない。
$BodyAlphaThreshold = 24

$AssetDir = Join-Path $PSScriptRoot '..\..\src\TndFinder.App\Assets'
if (-not $Source) { $Source = Join-Path $AssetDir 'icon_1024.png' }
if (-not $OutDir) { $OutDir = $AssetDir }
$Source = (Resolve-Path -LiteralPath $Source).Path
if (-not (Test-Path -LiteralPath $OutDir -PathType Container)) { throw "出力先のフォルダーがありません: $OutDir" }
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path

$src = New-Object System.Drawing.Bitmap $Source
try {
    if ($src.Width -ne 1024 -or $src.Height -ne 1024) { throw "原本は 1024x1024 のはずです: $($src.Width)x$($src.Height)" }

    # --- 1. 絵の範囲を測る ---
    $rect = New-Object System.Drawing.Rectangle 0, 0, $src.Width, $src.Height
    $data = $src.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $buf = New-Object byte[] ($stride * $src.Height)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $buf, 0, $buf.Length)
    $src.UnlockBits($data)
    $minX = $src.Width; $minY = $src.Height; $maxX = -1; $maxY = -1
    for ($y = 0; $y -lt $src.Height; $y++) {
        $row = $y * $stride
        for ($x = 0; $x -lt $src.Width; $x++) {
            if ($buf[$row + $x * 4 + 3] -gt $BodyAlphaThreshold) {
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    if ($maxX -lt 0) { throw '原本に絵が見つかりません (すべて透明)' }
    $bodyW = $maxX - $minX + 1
    $bodyH = $maxY - $minY + 1
    $bodyCenterX = ($minX + $maxX + 1) / 2.0
    $bodyBottom = $maxY + 1
    Write-Host ("原本の絵の範囲: {0}x{1} (左 {2} 上 {3})" -f $bodyW, $bodyH, $minX, $minY)

    # --- 2. 大きさごとに描く ---
    function New-IconBitmap([int]$n) {
        # 左右の余白は画素の整数個にする (小さい大きさで縦の辺がにじまないように)。
        $margin = [math]::Round($n * $MarginFraction)
        $destW = $n - 2 * $margin
        $k = $destW / $bodyW
        $destH = $bodyH * $k
        if ($destH -gt $n) { throw "絵の高さが枠を超えます ($n px)" }
        # 上下は中央。下の辺 (まっすぐで目立つ) を画素の境目に合わせる。
        $destBottom = [math]::Round(($n + $destH) / 2.0)
        $x0 = $n / 2.0 - $bodyCenterX * $k
        $y0 = $destBottom - $bodyBottom * $k

        $bmp = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $ia = New-Object System.Drawing.Imaging.ImageAttributes
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
            # 縁の外を折り返しで埋めて、縁の画素が暗くならないようにする。
            $ia.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
            $pts = [System.Drawing.PointF[]]@(
                (New-Object System.Drawing.PointF ([single]$x0), ([single]$y0)),
                (New-Object System.Drawing.PointF ([single]($x0 + $src.Width * $k)), ([single]$y0)),
                (New-Object System.Drawing.PointF ([single]$x0), ([single]($y0 + $src.Height * $k))))
            $srcRect = New-Object System.Drawing.RectangleF 0, 0, $src.Width, $src.Height
            $g.DrawImage($src, $pts, $srcRect, [System.Drawing.GraphicsUnit]::Pixel, $ia)
        }
        finally {
            $ia.Dispose()
            $g.Dispose()
        }
        return $bmp
    }

    function ConvertTo-PngBytes($bmp) {
        $ms = New-Object System.IO.MemoryStream
        try {
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            return , $ms.ToArray()
        }
        finally { $ms.Dispose() }
    }

    $frames = @{}
    foreach ($n in ($IcoSizes + $PngSizes | Sort-Object -Unique)) {
        $bmp = New-IconBitmap $n
        try { $frames[$n] = ConvertTo-PngBytes $bmp } finally { $bmp.Dispose() }
    }

    # --- 3. 書き出す ---
    foreach ($n in $PngSizes) {
        $path = Join-Path $OutDir "icon_$n.png"
        [System.IO.File]::WriteAllBytes($path, $frames[$n])
        Write-Host "書き出し: $path"
    }

    # ICO: ICONDIR (6 バイト) + ICONDIRENTRY (16 バイト) x 枚数 + 各枚の PNG。
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    try {
        $w.Write([uint16]0)                 # 予約
        $w.Write([uint16]1)                 # 種類: アイコン
        $w.Write([uint16]$IcoSizes.Count)
        $offset = 6 + 16 * $IcoSizes.Count
        foreach ($n in $IcoSizes) {
            $dim = if ($n -ge 256) { 0 } else { $n }   # 256 は 0 と書く決まり
            $w.Write([byte]$dim)            # 幅
            $w.Write([byte]$dim)            # 高さ
            $w.Write([byte]0)               # 色数 (パレット無し)
            $w.Write([byte]0)               # 予約
            $w.Write([uint16]1)             # プレーン
            $w.Write([uint16]32)            # 1 画素のビット数
            $w.Write([uint32]$frames[$n].Length)
            $w.Write([uint32]$offset)
            $offset += $frames[$n].Length
        }
        foreach ($n in $IcoSizes) { $w.Write([byte[]]$frames[$n]) }
        $w.Flush()
        $icoPath = Join-Path $OutDir 'app.ico'
        [System.IO.File]::WriteAllBytes($icoPath, $ms.ToArray())
        Write-Host "書き出し: $icoPath ($($IcoSizes.Count) 枚)"
    }
    finally {
        $w.Dispose()
        $ms.Dispose()
    }
}
finally {
    $src.Dispose()
}
