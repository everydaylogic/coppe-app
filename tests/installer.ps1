# インストーラーを実際に動かして確かめる。検証機の中だけで使うこと（koppe の履歴の場所も使う）。
param([string]$Shots = '')
$ErrorActionPreference = 'Stop'
$setup = "$PSScriptRoot\..\out\koppe-setup.exe"; $portable = "$PSScriptRoot\..\out\koppe.exe"
$app = "$env:LOCALAPPDATA\Programs\koppe"; $data = "$env:LOCALAPPDATA\koppe"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$list = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F0B4B52-6C1E-4C0B-9C55-6B6F70706501}_is1'
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\koppe.lnk"
$script:bad = 0
function Report($name, $want, $got) {
  if ("$want" -eq "$got") { "ok    $name" } else { $script:bad++; "FAIL  $name`n      期待: $want`n      実際: $got" }
}
function Startup { (Get-ItemProperty $run -Name koppe -ErrorAction SilentlyContinue).koppe }
function Running { @(Get-Process koppe -ErrorAction SilentlyContinue).Path -join ',' }
function Start-Koppe($exe) {
  # 起動の終わりに、初回の目印を設定に書く。2回目からは、少し長めに待つ
  Start-Process $exe
  for ($i = 0; $i -lt 120 -and -not ((Test-Path "$data\settings.ini") -and (Select-String 'Welcomed=1' "$data\settings.ini" -Quiet)); $i++) { Start-Sleep -Milliseconds 500 }
  Start-Sleep 6
}
function Install($more = '') { (Start-Process $setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $more" -Wait -PassThru).ExitCode }
function Fine { Test-Path "$app\koppe-read.onnx" }
function Uninstall($silent = '/VERYSILENT') {
  Start-Process "$app\unins000.exe" $silent -Wait
  for ($i = 0; $i -lt 40 -and (Test-Path "$app\unins000.exe"); $i++) { Start-Sleep -Milliseconds 250 }
}

# そのまま使う版が動いているところへ入れる
Start-Koppe $portable
Report '前提: そのまま使う版が動いている' (Resolve-Path $portable) (Running)
$before = (Get-FileHash "$data\key.dat").Hash
$time = [Diagnostics.Stopwatch]::StartNew()
Report '入れられる' 0 (Install)
"      かかった時間 $($time.ElapsedMilliseconds)ms、大きさ $([int]((Get-Item $setup).Length / 1KB))KB"
Report '動いていた koppe は、終わっている' '' (Running)
Report 'exe が入る' (Get-FileHash $portable).Hash (Get-FileHash "$app\koppe.exe").Hash
Report 'スタートメニューに出る' "$app\koppe.exe" (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath
Report '起動時に始める' "`"$app\koppe.exe`"" (Startup)
Report '「インストールされているアプリ」に出る' "koppe $((Get-Item $portable).VersionInfo.ProductVersion -replace '\+.*')" "$((Get-ItemProperty $list).DisplayName) $((Get-ItemProperty $list).DisplayVersion)"
Report '選ばなければ、高精度の読み取りは入らない' 'False' (Fine)
Report '前の履歴の鍵はそのまま' $before (Get-FileHash "$data\key.dat").Hash

# 使っている最中に更新する。起動時に始める設定を切っていたら、切ったまま
Start-Koppe "$app\koppe.exe"
Report '入れたものが動く' "$app\koppe.exe" (Running)
Remove-ItemProperty $run -Name koppe
Report '動いたまま更新できる' 0 (Install)
Report '更新の前に、動いていたものは終わる' '' (Running)
Report '更新しても、起動時に始める設定は切ったまま' '' (Startup)

# 後から、高精度の読み取りを足す。次の更新では、選び直さなくても残る
Report '高精度の読み取りを足せる' '0 True' "$(Install '/MERGETASKS=fine') $(Fine)"
Report '足した部品は、元と同じ' (Get-FileHash "$PSScriptRoot\..\read\koppe-read.onnx").Hash (Get-FileHash "$app\koppe-read.onnx").Hash
Report '更新しても、高精度のまま' '0 True' "$(Install) $(Fine)"
Report '外して入れ直すと、部品は消える' '0 False' "$(Install '/MERGETASKS=!fine') $(Fine)"
Install '/MERGETASKS=fine' | Out-Null
Copy-Item "$app\koppe-read.onnx" "$data\koppe-read.onnx"     # koppe の設定から足した分のつもり

Start-Koppe "$app\koppe.exe"
Set-ItemProperty $run -Name koppe -Value "`"$app\koppe.exe`""
Uninstall
Report '消すと、動いていたものも終わる' '' (Running)
Report '消すと、ファイルもスタートメニューも残らない' 'False False False' "$(Test-Path $app) $(Test-Path $link) $(Test-Path $list)"
Report '消すと、起動時に始める設定も消える' '' (Startup)
Report '消すと、高精度の部品も残らない' 'False False' "$(Fine) $(Test-Path "$data\koppe-read.onnx")"
Report '履歴は残る' $before (Get-FileHash "$data\key.dat").Hash

if ($Shots) {
  Add-Type -AssemblyName System.Windows.Forms, System.Drawing
  function Shot($name) {
    $b = New-Object Drawing.Bitmap 1024, 768; $g = [Drawing.Graphics]::FromImage($b); $g.CopyFromScreen(0, 0, 0, 0, $b.Size)
    $b.Save("$Shots\$name.png"); $g.Dispose(); $b.Dispose()
  }
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  # 検証機ではキーが届かないことがあるので、ボタンを直接押す
  function Press($name) {
    for ($i = 0; $i -lt 80; $i++) {
      foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($window.Current.Name -notmatch 'koppe|アンインストール') { continue }
        foreach ($button in $window.FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)))) {
          if ($button.Current.Name -match $name -and $button.Current.IsEnabled) { $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); return }
        }
      }
      Start-Sleep -Milliseconds 250
    }
    "      「$name」のボタンが出ない"
  }
  New-Item $Shots -ItemType Directory -Force | Out-Null
  Start-Process $setup; Start-Sleep 5; Shot 'setup-1'
  Press '^入れる'; Start-Sleep 6; Shot 'setup-2'
  Press '^完了'; Start-Sleep 12; Shot 'setup-3'
  Report '画面の案内どおりに進めると、koppe が始まる' "$app\koppe.exe" (Running)
  Start-Process "$app\unins000.exe"; Start-Sleep 4; Shot 'remove-1'
  Press '^(Yes|はい)'; Start-Sleep 8; Shot 'remove-2'
  Press '^(Yes|はい)'; Start-Sleep 4; Shot 'remove-3'
  Press '^OK'; Start-Sleep 3
  Report '履歴も消すと答えれば、消える' 'False False' "$(Test-Path $app) $(Test-Path $data)"
}
if ($script:bad) { "$($script:bad) 件失敗"; exit 1 }
'すべて成功'
