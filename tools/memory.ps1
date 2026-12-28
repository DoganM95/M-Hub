# Private memory of an M Hub build in its usual states, as Task Manager's Memory column shows it. Takes about two minutes.
# Starts a test copy with its own settings folder (--data), so a running M Hub and its settings are left alone. -Config copies
# real settings in, with pointer speed and DPI set to 0, so Windows' pointer speed and the mouse are left alone too.
# Needs an unlocked desktop you aren't using meanwhile. In a locked or disconnected session no window gets the focus, so M Hub never
# sees its window go to the background, and the minimised row stays high.
# Usage: .\memory.ps1 -Exe <MHub.exe> [-Config <config.json>]
param([Parameter(Mandatory)][string]$Exe, [string]$Config)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:TEMP ('mhub-memory-' + [guid]::NewGuid().ToString('N').Substring(0, 6)); New-Item -ItemType Directory $data | Out-Null
if ($Config) {
  $c = Get-Content $Config -Raw | ConvertFrom-Json
  $c | Add-Member BackupFolder (Join-Path $data 'backups') -Force; $c | Add-Member AutoUpdate $false -Force
  foreach ($p in $c.Profiles) { $p | Add-Member PointerSpeed 0 -Force; $p | Add-Member Dpi 0 -Force }
  [IO.File]::WriteAllText((Join-Path $data 'config.json'), ($c | ConvertTo-Json -Depth 30 -Compress))
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Name U -Namespace MemoryTool -MemberDefinition '[DllImport("user32")] public static extern bool PostMessage(System.IntPtr h, int m, System.IntPtr w, System.IntPtr l);'
$A = [Windows.Automation.AutomationElement]
function Measure-Private($state) {
  $mb = (Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "IDProcess=$($app.Id)").WorkingSetPrivate / 1MB
  [pscustomobject]@{ State = $state; 'Private MB' = [math]::Round($mb, 1) }
}
$app = Start-Process $Exe -ArgumentList '--tray', '--data', "`"$data`"" -PassThru
try {
  Start-Sleep 40; Measure-Private 'tray, 40 s after start'; Stop-Process -Id $app.Id; $app.WaitForExit()
  $app = Start-Process $Exe -ArgumentList '--data', "`"$data`"" -PassThru # started from here, the window gets the focus, as when you start M Hub
  Start-Sleep 8; Measure-Private 'window open 8 s, untouched'
  $win = $A::RootElement.FindFirst('Children', (New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty, $app.Id)))
  foreach ($page in 'Macros', 'Settings', 'Button check', 'Buttons') {
    $tab = $win.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition($A::NameProperty, $page)))
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2
  }
  Measure-Private 'right after visiting every page'
  $h = [IntPtr]$win.Current.NativeWindowHandle; $win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState('Minimized'); Start-Sleep 8; Measure-Private 'minimised 8 s'
  [void][MemoryTool.U]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep 35; Measure-Private 'window closed 35 s' # 0x10: close
}
finally { Stop-Process -Id $app.Id -ErrorAction SilentlyContinue; Remove-Item -Recurse $data -ErrorAction SilentlyContinue }
