# Build and run the standalone native ABI host against the packaged plugin.
[CmdletBinding()]
param(
    [string]$Archive = 'dist/v0.15.10/BetterMonitor-TrafficMonitor-x64.zip',
    [string]$OutputDirectory = 'target/native-abi',
    [ValidateSet('Both', 'Enabled', 'Disabled')]
    [string]$HardwareHover = 'Both',
    [switch]$KeepRunDirectory,
    [switch]$CompileOnly
)

$ErrorActionPreference = 'Stop'
$repo = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if ([System.IO.Path]::IsPathRooted($Archive)) {
    $archivePath = [System.IO.Path]::GetFullPath($Archive)
} else {
    $archivePath = [System.IO.Path]::GetFullPath((Join-Path $repo $Archive))
}
if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "Release archive not found: $archivePath" }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw "vswhere.exe not found: $vswhere" }
$vsPath = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1).Trim()
if (-not $vsPath) { throw 'Visual Studio 2019 or later x64 C++ Build Tools were not found.' }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path -LiteralPath $vcvars -PathType Leaf)) { throw "x64 compiler setup script not found: $vcvars" }

$target = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    [System.IO.Path]::GetFullPath($OutputDirectory)
} else {
    [System.IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
}
New-Item -ItemType Directory -Force -Path $target | Out-Null
$hostExe = Join-Path $target 'TrafficMonitorNativeAbi.exe'
$hostObject = Join-Path $target 'TrafficMonitorNativeAbi.obj'

$savedEnvironment = @{}
$envLines = & $env:ComSpec /d /c "call `"$vcvars`" >nul && set"
if ($LASTEXITCODE -ne 0) { throw 'Could not initialize the Visual Studio x64 compiler environment.' }
foreach ($line in $envLines) {
    if ($line -match '^([^=]+)=(.*)$') {
        $name = $Matches[1]
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $Matches[2], 'Process')
    }
}
try {
    $compiler = Get-Command cl.exe -ErrorAction SilentlyContinue
    if (-not $compiler) { throw 'cl.exe was not found after initializing Visual Studio.' }
    $hostSource = Join-Path $PSScriptRoot 'TrafficMonitorNativeAbi.cpp'
    $headerDir = Join-Path $repo 'plugin/vendor'
    $compilerArgs = @(
        '/nologo', '/std:c++17', '/EHsc', '/MT', '/O2', '/W4', '/utf-8',
        "/I$headerDir", "/Fo$hostObject", "/Fe$hostExe", $hostSource, 'user32.lib', 'gdi32.lib', 'comctl32.lib'
    )
    & cl.exe @compilerArgs
    if ($LASTEXITCODE) { throw 'Native ABI harness compilation failed.' }
} finally {
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
}

if ($CompileOnly) {
    Write-Output "Native ABI host compiled: $hostExe"
    return
}

if ($HardwareHover -eq 'Both') {
    foreach ($mode in @('Enabled', 'Disabled')) {
        $modeTarget = Join-Path $target ("hover-" + $mode.ToLowerInvariant())
        & $PSCommandPath -Archive $archivePath -OutputDirectory $modeTarget -HardwareHover $mode -KeepRunDirectory:$KeepRunDirectory
        if ($LASTEXITCODE) { throw "Native hover mode $mode failed with exit code $LASTEXITCODE." }
    }
    return
}

$runRoot = Join-Path $target ('run-' + [Guid]::NewGuid().ToString('N'))
$runFull = [System.IO.Path]::GetFullPath($runRoot)
$targetFull = [System.IO.Path]::GetFullPath($target).TrimEnd('\')
if (-not [string]::Equals([System.IO.Path]::GetDirectoryName($runFull).TrimEnd('\'), $targetFull, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Run directory is not a direct child of the native test output directory: $runFull"
}
$runCreated = $false
$oldCodexHome = $env:CODEX_HOME
$oldSettingsDir = $env:BETTERMONITOR_SETTINGS_DIR
$oldProviders = $env:BETTERMONITOR_PROVIDERS
$oldInterval = $env:BETTERMONITOR_INTERVAL_MS
$oldHardwareHover = $env:BETTERMONITOR_TEST_HARDWARE_HOVER
try {
    New-Item -ItemType Directory -Path $runFull | Out-Null
    $runCreated = $true
    $packageDir = Join-Path $runFull 'package'
    Expand-Archive -LiteralPath $archivePath -DestinationPath $packageDir
    $dll = Join-Path $packageDir 'plugins/BetterMonitorAgents.dll'
    $helper = Join-Path $packageDir 'plugins/BetterMonitor/BetterMonitor.exe'
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf) -or -not (Test-Path -LiteralPath $helper -PathType Leaf)) {
        throw 'Release archive does not contain the plugin DLL and WPF helper at the expected relative paths.'
    }
    $clickOnlyDir = Join-Path $runFull 'click-only'
    New-Item -ItemType Directory -Path $clickOnlyDir | Out-Null
    $clickOnlyDll = Join-Path $clickOnlyDir 'BetterMonitorAgents.dll'
    Copy-Item -LiteralPath $dll -Destination $clickOnlyDll

    $codexHome = Join-Path $runFull 'codex-fixture'
    $settingsDir = Join-Path $runFull 'settings-fixture'
    $now = [DateTimeOffset]::UtcNow
    $sessionId = [Guid]::NewGuid().ToString()
    $sessionDir = Join-Path $codexHome ('sessions/' + $now.ToString('yyyy/MM/dd'))
    New-Item -ItemType Directory -Force -Path $sessionDir | Out-Null
    $records = @(
        @{ type = 'session_meta'; payload = @{ id = $sessionId; source = 'cli' } },
        @{ type = 'event_msg'; payload = @{ type = 'task_started'; turn_id = 'native-harness' } },
        @{ type = 'turn_context'; payload = @{ model = 'gpt-6.2-sol'; effort = 'high' } },
        @{ type = 'event_msg'; payload = @{ type = 'token_count'; rate_limits = @{ limit_id = 'codex'; plan_type = 'plus'; primary = @{ used_percent = 23; window_minutes = 300; resets_at = $now.AddHours(1).ToUnixTimeSeconds() } } } }
    )
    [string[]]$lines = foreach ($record in $records) {
        $record.timestamp = $now.ToString('o')
        $record | ConvertTo-Json -Compress -Depth 8
    }
    [IO.File]::WriteAllLines((Join-Path $sessionDir "rollout-fixture-$sessionId.jsonl"), $lines, [Text.UTF8Encoding]::new($false))

    $settings = @{
        Providers = @('codex')
        Roots = @{ codex = $codexHome }
        IntervalMs = 1000
        HoverDelayMs = 600
        RefreshCodexLimits = $false
        DotShortcut = $false
        PluginAgentPadding = 4
        PluginAgentGap = 4
        PluginFontSizePt = 0
        Animations = $true
        HardwareHover = ($HardwareHover -eq 'Enabled')
        DotWarmOnHover = $false
    } | ConvertTo-Json -Depth 8
    New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $settingsDir 'settings.json'), $settings, [Text.UTF8Encoding]::new($false))

    $env:CODEX_HOME = $codexHome
    $env:BETTERMONITOR_SETTINGS_DIR = $settingsDir
    $env:BETTERMONITOR_PROVIDERS = 'codex'
    $env:BETTERMONITOR_INTERVAL_MS = '1000'
    $env:BETTERMONITOR_TEST_HARDWARE_HOVER = if ($HardwareHover -eq 'Enabled') { '1' } else { '0' }
    Write-Output "Running native host against isolated package: $packageDir"
    $bitmap = Join-Path $target 'BetterMonitorNativeRows.bmp'
    & $hostExe $dll '--bitmap' $bitmap '--click-dll' $clickOnlyDll
    if ($LASTEXITCODE) { throw "Native host failed with exit code $LASTEXITCODE." }
} finally {
    $env:CODEX_HOME = $oldCodexHome
    $env:BETTERMONITOR_SETTINGS_DIR = $oldSettingsDir
    $env:BETTERMONITOR_PROVIDERS = $oldProviders
    $env:BETTERMONITOR_INTERVAL_MS = $oldInterval
    $env:BETTERMONITOR_TEST_HARDWARE_HOVER = $oldHardwareHover
    if ($runCreated -and -not $KeepRunDirectory -and [string]::Equals(
        [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($runRoot)).TrimEnd('\'),
        $targetFull,
        [StringComparison]::OrdinalIgnoreCase
    )) {
        Remove-Item -LiteralPath $runFull -Recurse -Force
    }
}

Write-Output 'Native TrafficMonitor ABI and packaged companion checks passed.'
