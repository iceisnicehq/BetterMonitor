# Run on an isolated Windows test desktop. Only the fixture's own host
# and companion are started. No hardware library or collector is copied.
[CmdletBinding()]
param([string]$OutputDirectory = 'dist/v0.15.14')
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$source=(Resolve-Path -LiteralPath $OutputDirectory).ProviderPath
if (Get-Process -Name TrafficMonitor -ErrorAction SilentlyContinue) {throw 'Use an isolated test session. Leave the regular monitor running.'}
$folder=Join-Path $repo 'target'
[void][IO.Directory]::CreateDirectory($folder)
$root=Join-Path $folder ('sensor-test-'+[Guid]::NewGuid().ToString('N'))
$plugin=Join-Path $root 'plugins\BetterMonitor'
[void][IO.Directory]::CreateDirectory($plugin)
foreach($name in 'BetterMonitor.exe','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','WebView2Loader.dll'){
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $plugin
}
$fixture=Join-Path $root 'TrafficMonitor.exe'
$log=Join-Path $root 'fixture.log'
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:exe /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll "/out:$fixture" (Join-Path $PSScriptRoot 'SensorRecoveryHost.cs')
if ($LASTEXITCODE) {throw 'Could not compile the test host.'}
foreach ($mode in 'disabled','orphan','normal') {
    & $fixture $mode
    if ($LASTEXITCODE) {Get-Content -LiteralPath $log;throw "Sensor recovery failed in $mode mode."}
}
$limit=[datetime]::UtcNow.AddSeconds(15)
do {
    $lines=@(Get-Content -LiteralPath $log)
    if ($lines -match '^FAIL' -or $lines -contains 'ok guard'){break}
    Start-Sleep -Milliseconds 150
} while ([datetime]::UtcNow -lt $limit)
if (($lines -join ',') -ne 'ok disabled,ok orphan,ok normal,ok guard') {
    $lines
    throw "Restart missing or duplicated. See $log"
}
'Packaged companion passed opt-out, orphaned error, unrelated dialogs, repeated failures, restart and loop guard.'
