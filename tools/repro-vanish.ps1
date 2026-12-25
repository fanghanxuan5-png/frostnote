# Reproduce: list content disappears after typing for a while
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File repro-vanish.ps1
$ErrorActionPreference = 'Continue'
$data = "D:\MainCodes\frostnote\.artifacts\data-vanish"
$exe = "D:\MainCodes\frostnote\src\FrostNote.App\bin\Debug\net10.0-windows\win-x64\FrostNote.exe"
$log = "$data\app.log"
$notes = "$data\notes.json"

Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}
"@

Get-Process FrostNote -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $data | Out-Null

$env:FROSTNOTE_DATA = $data
Start-Process -FilePath $exe | Out-Null
Start-Sleep -Seconds 5

function Say($text) {
  $p = Get-Process FrostNote | Select-Object -First 1
  [Win]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
  Start-Sleep -Milliseconds 350
  [System.Windows.Forms.SendKeys]::SendWait($text + "{ENTER}")
  Start-Sleep -Milliseconds 500
}

function Stat($tag) {
  $count = "NOFILE"
  if (Test-Path $notes) {
    try { $count = @(Get-Content $notes -Raw -Encoding UTF8 | ConvertFrom-Json).Count } catch { $count = "BADJSON" }
  }
  $p = Get-Process FrostNote -ErrorAction SilentlyContinue | Select-Object -First 1
  $ws = 0
  $vis = $false
  if ($p) {
    $ws = [math]::Round($p.WorkingSet64 / 1MB, 1)
    $vis = [Win]::IsWindowVisible($p.MainWindowHandle)
  }
  $stamp = Get-Date -Format 'HH:mm:ss'
  Write-Output "$stamp [$tag] notes=$count WS=$ws MB visible=$vis"
}

Write-Output "=== type 3 notes, 3s apart ==="
Say "note one from keyboard"
Start-Sleep -Seconds 3
Stat "after-1"
Say "note two from keyboard"
Start-Sleep -Seconds 3
Stat "after-2"
Say "note three from keyboard"
Start-Sleep -Seconds 3
Stat "after-3"

Write-Output "=== idle observation, 12 x 20s ==="
for ($i = 1; $i -le 12; $i++) {
  Start-Sleep -Seconds 20
  Stat "idle-$i"
}

Write-Output "=== tail of app.log ==="
if (Test-Path $log) { Get-Content $log -Encoding UTF8 | Select-Object -Last 30 }

Write-Output "=== screenshot ==="
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "D:\MainCodes\frostnote\tools\shot.ps1" -Out "D:\MainCodes\frostnote\.artifacts\bug-vanish.png" -Pad 0
