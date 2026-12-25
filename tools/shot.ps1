<#
  截图小工具：抓某个进程主窗口所在矩形（或整个屏幕）。
  用法：
    .\shot.ps1 -Out ..\.artifacts\m1-shell.png                 # 抓 FrostNote 主窗口
    .\shot.ps1 -Out ..\.artifacts\screen.png -Full             # 抓整屏
    .\shot.ps1 -Out x.png -ProcessName chrome -Rect 0,0,800,600
#>
param(
  [Parameter(Mandatory = $true)][string]$Out,
  [string]$ProcessName = 'FrostNote',
  [switch]$Full,
  [int[]]$Rect,
  [int]$Pad = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Add-Type -Namespace Native -Name Shots -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)]
public struct RECT { public int Left, Top, Right, Bottom; }
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
'@

[Native.Shots]::SetProcessDPIAware() | Out-Null

if ($Rect) {
  $x, $y, $w, $h = $Rect
} elseif ($Full) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $x, $y, $w, $h = $b.X, $b.Y, $b.Width, $b.Height
} else {
  $p = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
       Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
  if (-not $p) { throw "找不到进程 $ProcessName 的可见主窗口" }

  $r = New-Object Native.Shots+RECT
  [Native.Shots]::GetWindowRect($p.MainWindowHandle, [ref]$r) | Out-Null
  $x = $r.Left - $Pad
  $y = $r.Top - $Pad
  $w = ($r.Right - $r.Left) + 2 * $Pad
  $h = ($r.Bottom - $r.Top) + 2 * $Pad
}

$bmp = New-Object System.Drawing.Bitmap $w, $h
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size $w, $h))
$g.Dispose()

$dir = Split-Path -Parent $Out
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

"{0}  ({1}x{2})" -f $Out, $w, $h
