# Builds and signs the MC Hub filter driver package (MCHubFilter.dll, mchubfilter.inf, mchubfilter.cat, mchub-driver.cer).
# Needs the VS Build Tools (MSVC), the Windows SDK, and the WDK NuGet package Microsoft.Windows.WDK.x64 unpacked at -Wdk (its c\ folder).
# -Cert is the thumbprint of a code-signing certificate in CurrentUser\My. The released package was signed with a
# self-signed certificate whose private key was deleted right after signing, so nothing else can ever be signed with it.
param([Parameter(Mandatory)][string]$Wdk, [string]$Cert)
$ErrorActionPreference = 'Stop'; Set-Location $PSScriptRoot
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -property installationPath
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" | Sort-Object Name | Select-Object -Last 1).FullName
$kit = "${env:ProgramFiles(x86)}\Windows Kits\10"; $sdk = (Get-ChildItem "$kit\Include" | Sort-Object Name | Select-Object -Last 1).Name
$env:INCLUDE = "$vc\include;$kit\Include\$sdk\ucrt;$kit\Include\$sdk\um;$kit\Include\$sdk\shared;$Wdk\Include\wdf\umdf\2.15"
$env:LIB = "$vc\lib\x64;$kit\Lib\$sdk\ucrt\x64;$kit\Lib\$sdk\um\x64;$Wdk\Lib\wdf\umdf\x64\2.15"
$obj = Join-Path $env:TEMP "mchubfilter-$(Get-Random)"; New-Item -ItemType Directory $obj | Out-Null
$cl = "/nologo", "/W4", "/WX", "/wd4324", "/O2", "/MT", "/GS", "/Gy", "/DUNICODE", "/D_UNICODE", "/DUMDF_VERSION_MAJOR=2", "/DUMDF_VERSION_MINOR=15", "/Fo$obj\\"
& "$vc\bin\HostX64\x64\cl.exe" @cl "/Fe$obj\scaletest.exe" scaletest.c /link WdfDriverStubUm.lib ntdll.lib | Out-Null; if ($LASTEXITCODE) { exit 1 }
& "$obj\scaletest.exe"; if ($LASTEXITCODE) { 'The scaling test failed.'; exit 1 }
& "$vc\bin\HostX64\x64\cl.exe" @cl /c MCHubFilter.c
if ($LASTEXITCODE) { exit 1 }
& "$vc\bin\HostX64\x64\link.exe" /nologo /DLL /RELEASE /OPT:REF /DYNAMICBASE /NXCOMPAT /EXPORT:FxDriverEntryUm /OUT:MCHubFilter.dll "$obj\MCHubFilter.obj" WdfDriverStubUm.lib kernel32.lib ntdll.lib
if ($LASTEXITCODE) { exit 1 }
Remove-Item -Recurse $obj; Remove-Item MCHubFilter.lib, MCHubFilter.exp -ErrorAction SilentlyContinue
if (-not $Cert) { 'Built MCHubFilter.dll (unsigned).'; exit }
$st = "$kit\bin\$sdk\x64\signtool.exe"
& $st sign /q /fd sha256 /sha1 $Cert /s My MCHubFilter.dll; if ($LASTEXITCODE) { exit 1 }
& "$Wdk\bin\$sdk\x86\Inf2Cat.exe" /driver:. /os:10_X64 /uselocaltime; if ($LASTEXITCODE) { exit 1 }
& $st sign /q /fd sha256 /sha1 $Cert /s My mchubfilter.cat; if ($LASTEXITCODE) { exit 1 }
Export-Certificate -Cert "Cert:\CurrentUser\My\$Cert" -FilePath mchub-driver.cer | Out-Null
'Built and signed the driver package.'
