#Requires -Version 5.1
# 生成多尺寸 app.ico（16/24/32/48/64/128 用 32bpp DIB，256 用 PNG），避免托盘 16px 下糊
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$outDir = 'D:\MainCodes\frostnote\src\FrostNote.App\Assets'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outPath = Join-Path $outDir 'app.ico'

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $r * 2
  $p.AddArc($x, $y, $d, $d, 180, 90)
  $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure()
  return $p
}

function New-IconBitmap([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.Clear([System.Drawing.Color]::Transparent)

  # 圆角方块：淡蓝 → 深蓝渐变
  $pad = [single]($size * 0.04)
  $w = [single]($size - $pad * 2)
  $path = New-RoundedPath $pad $pad $w $w ([single]($size * 0.24))
  $rect = New-Object System.Drawing.RectangleF $pad, $pad, $w, $w
  $c1 = [System.Drawing.Color]::FromArgb(255, 138, 178, 250)
  $c2 = [System.Drawing.Color]::FromArgb(255, 62, 91, 168)
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, 90.0
  $g.FillPath($brush, $path)

  # 雪花：6 条主臂；尺寸 >= 24 才加侧枝（小尺寸加了只会糊）
  $cx = [single]($size / 2.0)
  $cy = [single]($size / 2.0)
  $len = [single]($size * 0.29)
  $thick = [single]($size * 0.068)
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $thick
  $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
  $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

  for ($i = 0; $i -lt 6; $i++) {
    $a = $i * [Math]::PI / 3.0
    $g.DrawLine($pen, $cx, $cy, ($cx + $len * [Math]::Cos($a)), ($cy + $len * [Math]::Sin($a)))

    if ($size -ge 24) {
      $bx = $cx + $len * 0.56 * [Math]::Cos($a)
      $by = $cy + $len * 0.56 * [Math]::Sin($a)
      foreach ($sign in @(-1, 1)) {
        $ba = $a + $sign * [Math]::PI / 3.0
        $g.DrawLine($pen, $bx, $by, ($bx + $len * 0.34 * [Math]::Cos($ba)), ($by + $len * 0.34 * [Math]::Sin($ba)))
      }
    }
  }

  $pen.Dispose(); $brush.Dispose(); $path.Dispose(); $g.Dispose()
  return $bmp
}

function Get-DibEntry([System.Drawing.Bitmap]$bmp) {
  # BMP 文件头 14 字节之后就是 BITMAPINFOHEADER + 自底向上的 BGRA 像素，正是 ICO 需要的 DIB
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp)
  $all = $ms.ToArray()
  $ms.Dispose()
  $dib = New-Object byte[] ($all.Length - 14)
  [Array]::Copy($all, 14, $dib, 0, $dib.Length)

  # ICO 里的 DIB 高度必须是「图像高 + 掩码高」＝两倍，否则解析出来的图标只有一半高
  $twiceHeight = [BitConverter]::GetBytes([int32]($bmp.Height * 2))
  [Array]::Copy($twiceHeight, 0, $dib, 8, 4)

  $size = $bmp.Width
  $maskRow = [int]([Math]::Floor(($size + 31) / 32) * 4)
  $mask = New-Object byte[] ($maskRow * $size)   # 全 0：透明度交给 alpha 通道

  $entry = New-Object byte[] ($dib.Length + $mask.Length)
  [Array]::Copy($dib, 0, $entry, 0, $dib.Length)
  [Array]::Copy($mask, 0, $entry, $dib.Length, $mask.Length)
  return , $entry
}

function Get-PngEntry([System.Drawing.Bitmap]$bmp) {
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $bytes = $ms.ToArray()
  $ms.Dispose()
  return , $bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$entries = @()
foreach ($s in $sizes) {
  $bmp = New-IconBitmap $s
  if ($s -ge 256) {
    $entries += , @{ Size = $s; Bytes = (Get-PngEntry $bmp); IsPng = $true }
  }
  else {
    $entries += , @{ Size = $s; Bytes = (Get-DibEntry $bmp); IsPng = $false }
  }
  $bmp.Dispose()
}

$fs = [System.IO.File]::Create($outPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0)                       # reserved
$bw.Write([uint16]1)                       # type = icon
$bw.Write([uint16]$entries.Count)

$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
  $dim = if ($e.Size -ge 256) { 0 } else { $e.Size }
  $bw.Write([byte]$dim)
  $bw.Write([byte]$dim)
  $bw.Write([byte]0)                       # 调色板数
  $bw.Write([byte]0)                       # reserved
  $bw.Write([uint16]1)                     # planes
  $bw.Write([uint16]32)                    # bpp
  $bw.Write([uint32]$e.Bytes.Length)
  $bw.Write([uint32]$offset)
  $offset += $e.Bytes.Length
}
foreach ($e in $entries) { $bw.Write($e.Bytes) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

$fi = Get-Item $outPath
"生成 $($fi.FullName)  $($fi.Length) 字节  尺寸=$($sizes -join '/')"

# 自检：能被 Icon 类读出来，且尺寸符合预期
$ico = New-Object System.Drawing.Icon $outPath
"自检：Icon.Size = $($ico.Width)x$($ico.Height)"
$ico.Dispose()
