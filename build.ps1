# Builds bin\LegionAmbient.exe with the C# compiler that ships inside Windows (.NET Framework 4.8).
# Nothing to install. Run:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc (.NET Framework 4.x is part of Windows 10/11)." }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$running = Get-Process -Name LegionAmbient -ErrorAction SilentlyContinue
if ($running) { throw 'LegionAmbient.exe is running. Exit it from the tray icon first, then build again.' }

$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
# WPF is only used by the --showcase window (a separate process); the tray app never loads it.
$fw = Split-Path $csc
$wpf = Join-Path $fw 'WPF'
$refs = @("$wpf\PresentationFramework.dll", "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll", "$fw\System.Xaml.dll") | ForEach-Object { "/r:$_" }
& $csc /nologo /target:winexe /platform:x64 /optimize+ /debug- /warn:4 $refs `
    /out:"$bin\LegionAmbient.exe" `
    /win32manifest:"$root\src\app.manifest" `
    $sources
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

Copy-Item (Join-Path $root 'src\LegionAmbient.exe.config') $bin -Force
Write-Host "Built $bin\LegionAmbient.exe"
