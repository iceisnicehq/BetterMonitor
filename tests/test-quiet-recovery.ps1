# Run in a test session without a live copy of TrafficMonitor.
[CmdletBinding()]
param([string]$PluginFolder='dist/v0.15.15/plugins')
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$source=(Resolve-Path -LiteralPath $PluginFolder).ProviderPath
$deadline=[DateTime]::UtcNow.AddSeconds(5)
while (Get-Process -Name TrafficMonitor -ErrorAction SilentlyContinue) {
    if ([DateTime]::UtcNow -gt $deadline) {throw 'Use an isolated test session. Leave the regular monitor running.'}
    Start-Sleep -Milliseconds 100
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw "vswhere.exe not found: $vswhere" }
$vsPath = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1).Trim()
if (-not $vsPath) { throw 'Visual Studio 2019 or later x64 C++ Build Tools were not found.' }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path -LiteralPath $vcvars -PathType Leaf)) { throw "x64 compiler setup script not found: $vcvars" }

# Import the compiler environment into this PowerShell process.
$envLines = & $env:ComSpec /d /c "call `"$vcvars`" >nul && set"
if ($LASTEXITCODE -ne 0) { throw 'Could not initialize the Visual Studio x64 compiler environment.' }
foreach ($line in $envLines) {
    if ($line -match '^([^=]+)=(.*)$') { [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process') }
}
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) { throw 'cl.exe was not found after initializing VS2019.' }
if (-not (Get-Command dumpbin.exe -ErrorAction SilentlyContinue)) { throw 'dumpbin.exe was not found after initializing VS2019.' }


$root=Join-Path $repo ('target\quiet-fixture-'+[guid]::NewGuid().ToString('N'))
$plugins=Join-Path $root 'plugins'
$payload=Join-Path $plugins 'BetterMonitor'
[void][IO.Directory]::CreateDirectory($payload)
Copy-Item -LiteralPath (Join-Path $source 'BetterMonitorAgents.dll') -Destination $plugins
foreach($name in 'BetterMonitor.exe','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','WebView2Loader.dll'){
    Copy-Item -LiteralPath (Join-Path "$source\BetterMonitor" $name) -Destination $payload
}
$exe=Join-Path $root 'TrafficMonitor.exe'
$log=Join-Path $root 'quiet.log'
$oldSettings=$env:BETTERMONITOR_SETTINGS_DIR
$oldGuard=$env:BETTERMONITOR_SENSOR_RESTART
Push-Location $root
try {
    & cl.exe /nologo /MT /utf-8 /EHsc /std:c++17 /DUNICODE /D_UNICODE "/Fe$exe" (Join-Path $PSScriptRoot 'native\QuietRecoveryHost.cpp') user32.lib
    if ($LASTEXITCODE) {throw 'Could not build the focus fixture.'}
    $env:BETTERMONITOR_SETTINGS_DIR=$root
    $env:BETTERMONITOR_SENSOR_RESTART=$null
    [IO.File]::WriteAllText((Join-Path $root 'quiet-fixture.flag'),'offline')
    [IO.File]::WriteAllText((Join-Path $root 'settings.json'),'{"RecoverSensorErrors":true,"ShowResetNews":false,"DotShortcut":false,"DotAlwaysReady":false,"DotWarmOnHover":false,"Providers":[]}')
    & $exe --test
    if ($LASTEXITCODE) {Get-Content -LiteralPath $log;throw 'Focus fixture failed.'}
    $limit=[DateTime]::UtcNow.AddSeconds(12)
    do {
        $lines=@(Get-Content -LiteralPath $log)
        if ($lines -match '^FAIL' -or $lines.Count -ge 3) {break}
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $limit)
    $lines
    if ($lines.Count -ne 3 -or $lines -match '^FAIL' -or !($lines -match '^OK background relaunch')) {
        throw "The background restart did not finish cleanly. See $log"
    }
} finally {
    $env:BETTERMONITOR_SETTINGS_DIR=$oldSettings
    $env:BETTERMONITOR_SENSOR_RESTART=$oldGuard
    Pop-Location
}
