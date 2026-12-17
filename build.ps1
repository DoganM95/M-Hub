# Builds Mouse9.exe with the Visual Studio Build Tools. Add -Test to run the self-test afterwards.
param([switch]$Test, [string]$Old)
$ms = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
& $ms "$PSScriptRoot\Mouse9.csproj" /nologo /v:m; if ($LASTEXITCODE) { exit $LASTEXITCODE }
if ($Test) {
  $d = Join-Path $env:TEMP "mouse9-test-$(Get-Random)"; $r = "$d.txt"; $a = '--selftest', "`"$r`"", '--data', "`"$d`""; if ($Old) { $a += '--old', "`"$Old`"" }
  $p = Start-Process "$PSScriptRoot\bin\Mouse9.exe" -ArgumentList $a -PassThru; $p.WaitForExit(); Get-Content $r -Encoding UTF8; exit $p.ExitCode
}
