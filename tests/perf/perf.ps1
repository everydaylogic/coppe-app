# 2つの coppe.exe（今の main と、変えた版）を交互に起動して、起動の速さとメモリを比べる。
# 使い方: perf.ps1 -Base base\coppe.exe -Candidate cand\coppe.exe [-Rounds 5]
param([string]$Base, [string]$Candidate, [int]$Rounds = 5)
$ErrorActionPreference = 'Stop'
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
  [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
}
"@

function Run($exe, $data) {
  Get-Process coppe -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep 1
  $time = [Diagnostics.Stopwatch]::StartNew()
  $p = Start-Process $exe -ArgumentList "--data `"$data`"" -PassThru
  # 呼び出しキー（Alt+V）を coppe が取ったら、使える状態
  while ($time.ElapsedMilliseconds -lt 30000) {
    if ([W]::RegisterHotKey([IntPtr]::Zero, 77, 1, 0x56)) { [W]::UnregisterHotKey([IntPtr]::Zero, 77) | Out-Null } else { break }
    Start-Sleep -Milliseconds 5
  }
  $start = $time.ElapsedMilliseconds
  Start-Sleep 10
  $p.Refresh()
  $private = [math]::Round($p.PrivateMemorySize64 / 1MB); $ws = [math]::Round($p.WorkingSet64 / 1MB)
  # もう1つ起動すると、動いている方のパネルが開く
  $panel = [W]::FindWindow($null, "coppe パネル")
  $time.Restart()
  Start-Process $exe -ArgumentList "--data `"$data`"" | Out-Null
  while (-not [W]::IsWindowVisible($panel) -and $time.ElapsedMilliseconds -lt 5000) { Start-Sleep -Milliseconds 2 }
  $open = $time.ElapsedMilliseconds
  Start-Sleep 2
  $p.Refresh()
  $wsOpen = [math]::Round($p.WorkingSet64 / 1MB)
  Stop-Process $p -Force
  [pscustomobject]@{ start = $start; private = $private; ws = $ws; open = $open; wsOpen = $wsOpen }
}

$results = @{ base = @(); cand = @() }
foreach ($name in 'base', 'cand') {
  $dir = Join-Path $env:TEMP "coppe-perf-$name"
  Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
  New-Item $dir -ItemType Directory | Out-Null
  Set-Content (Join-Path $dir 'settings.ini') "Welcomed=1"
}
# 1回目は、どちらも準備（Windows がファイルを読み込む分や、初回だけの準備を外す）
foreach ($name in 'base', 'cand') {
  $exe = if ($name -eq 'base') { $Base } else { $Candidate }
  $r = Run $exe (Join-Path $env:TEMP "coppe-perf-$name")
  "初回 $name : 起動 $($r.start)ms"
}
for ($i = 1; $i -le $Rounds; $i++) {
  foreach ($name in $(if ($i % 2) { 'base', 'cand' } else { 'cand', 'base' })) {
    $exe = if ($name -eq 'base') { $Base } else { $Candidate }
    $r = Run $exe (Join-Path $env:TEMP "coppe-perf-$name")
    $results[$name] += $r
    "$i $name : 起動 $($r.start)ms / 専有 $($r.private)MB / 実使用 $($r.ws)MB / パネル $($r.open)ms / 開いた後 $($r.wsOpen)MB"
  }
}
foreach ($name in 'base', 'cand') {
  $s = $results[$name]
  $median = { param($xs) $v = $xs | Sort-Object; $v[[int][math]::Floor(($v.Count - 1) / 2)] }
  "まとめ $name : 起動 $(& $median ($s.start))ms / 専有 $(& $median ($s.private))MB / 実使用 $(& $median ($s.ws))MB / パネル $(& $median ($s.open))ms / 開いた後 $(& $median ($s.wsOpen))MB（中央値）"
}
