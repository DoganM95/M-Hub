# CPU use of a running process, in exact cycles over a while. Windows' CPU times move in 15.6 ms steps, too coarse for an idle tray app.
# Usage: .\cpu.ps1 -Id <process id> [-Seconds 30]
param([Parameter(Mandatory)][int]$Id, [int]$Seconds = 30)
Add-Type -Name P -Namespace Cycles -MemberDefinition @'
[DllImport("kernel32")] public static extern System.IntPtr OpenProcess(int access, bool inherit, int id);
[DllImport("kernel32")] public static extern bool QueryProcessCycleTime(System.IntPtr h, out ulong cycles);
[DllImport("kernel32")] public static extern bool CloseHandle(System.IntPtr h);
'@
$h = [Cycles.P]::OpenProcess(0x1000, $false, $Id) # 0x1000: query limited information
if ($h -eq [IntPtr]::Zero) { throw "Can't open process $Id." }
[UInt64]$a = 0; [UInt64]$b = 0
[void][Cycles.P]::QueryProcessCycleTime($h, [ref]$a); Start-Sleep $Seconds; [void][Cycles.P]::QueryProcessCycleTime($h, [ref]$b); [void][Cycles.P]::CloseHandle($h)
$hz = (Get-CimInstance Win32_Processor | Select-Object -First 1).MaxClockSpeed * 1e6; $perSecond = ($b - $a) / $Seconds
'{0:N0} cycles per second: about {1:N3}% of one core at {2:N1} GHz' -f $perSecond, (100 * $perSecond / $hz), ($hz / 1e9)
