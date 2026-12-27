# Run on a clean Windows desktop or hosted Windows runner. The installed host is never stopped.
[CmdletBinding()]
param([string]$Archive = 'portable/BetterMonitor-win-x64.zip')
$ErrorActionPreference = 'Stop'

function Write-ProbeFailureAnnotation([string]$Message, [string]$Phase, [int]$HostPid, $View, [int]$CompanionPid, [string]$HelperArgumentShape, $HelperPidMatches, [bool]$BridgeOpen) {
    if ($env:GITHUB_ACTIONS -ne 'true') { return }
    $modules = @()
    try { $hostProcess = Get-Process -Id $HostPid -ErrorAction Stop; $modules = @($hostProcess.Modules | ForEach-Object { $_.ModuleName } | Where-Object { $_ -match '(?i)TrafficMonitor|BetterMonitor' } | Sort-Object -Unique) } catch { $modules = @('unavailable') }
    $engineSeen = $false
    try { $engineSeen = [bool](Get-CimInstance Win32_Process -Filter "ParentProcessId = $CompanionPid AND Name = 'bettermonitor-engine.exe'" | Select-Object -First 1) } catch { $engineSeen = 'unavailable' }
    $bridge = $null
    if ($View) {
        try { $bridge = [ordered]@{ magic=('0x{0:X8}' -f $View.ReadInt32(0)); parent=$View.ReadInt32(4); remaining=$View.ReadInt32(96); active=$View.ReadInt32(100); quota_stamp=$View.ReadInt32(48); quota_rect=@($View.ReadInt32(32),$View.ReadInt32(36),$View.ReadInt32(40),$View.ReadInt32(44)); active_stamp=$View.ReadInt32(80); active_rect=@($View.ReadInt32(64),$View.ReadInt32(68),$View.ReadInt32(72),$View.ReadInt32(76)) } } catch { $bridge = @{ read_error=$_.Exception.GetType().Name } }
    }
    $safeMessage = $Message -replace '(?i)[a-z]:\\[^\s"<>|]+', '[path]'
    $evidence = [ordered]@{ failure=$safeMessage; phase=$Phase; host_pid=$HostPid; host_modules=$modules; companion_seen=($CompanionPid -gt 0); engine_child_seen=$engineSeen; helper_argument_shape=$HelperArgumentShape; helper_pid_matches_host=$HelperPidMatches; bridge_open=$BridgeOpen; bridge=$bridge }
    $json = ($evidence | ConvertTo-Json -Compress -Depth 4).Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
    Write-Output "::error title=Official host probe::$json"
}

if (Get-Process -Name TrafficMonitor -ErrorAction SilentlyContinue) {
    throw 'TrafficMonitor is already running. Use a separate Windows session or a CI runner for this test.'
}
$archivePath = (Resolve-Path $Archive).Path
$area = Join-Path (Get-Location) ('target/official-host/' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)
Expand-Archive -LiteralPath $archivePath -DestinationPath $area
$app = Join-Path $area 'TrafficMonitor'
$profile = Join-Path $area 'codex-fixture'
$now = [DateTimeOffset]::UtcNow
$dir = Join-Path $profile ('sessions/' + $now.ToString('yyyy/MM/dd'))
[void][IO.Directory]::CreateDirectory($dir)
$id = [Guid]::NewGuid().ToString()
$log = Join-Path $dir "rollout-fixture-$id.jsonl"
$records = @(
    @{type='session_meta'; payload=@{id=$id; source='cli'}},
    @{type='event_msg'; payload=@{type='task_started';turn_id='qa'}},
    @{type='turn_context';payload=@{model='gpt-6.2-sol';effort='high'}},
    @{type='event_msg';payload=@{type='token_count';rate_limits=@{limit_id='codex';plan_type='plus';primary=@{used_percent=23;window_minutes=300;resets_at=$now.AddHours(1).ToUnixTimeSeconds()}}}}
)
[string[]]$lines = foreach ($record in $records) { $record.timestamp=$now.ToString('o'); $record | ConvertTo-Json -Compress -Depth 8 }
[IO.File]::WriteAllLines($log, $lines, [Text.UTF8Encoding]::new($false))
$env:CODEX_HOME=$profile
$env:BETTERMONITOR_SETTINGS_DIR=Join-Path $area 'settings-fixture'
[void][IO.Directory]::CreateDirectory($env:BETTERMONITOR_SETTINGS_DIR)
[IO.File]::WriteAllText((Join-Path $env:BETTERMONITOR_SETTINGS_DIR 'settings.json'), '{"DotWarmOnHover":false}', [Text.UTF8Encoding]::new($false))
$env:BETTERMONITOR_PROVIDERS='codex'
$process = Start-Process (Join-Path $app 'TrafficMonitor.exe') -WorkingDirectory $app -PassThru
$bridge=$null
$view=$null
$companion=$null
$companionPid=0
$helperArgumentShape='not observed'
$helperPidMatches=$null
$bridgeOpen=$false
$phase='waiting for the isolated host and companion mapping'
try {
    $timeout=[DateTime]::UtcNow.AddSeconds(50)
    while ([DateTime]::UtcNow -lt $timeout) {
        $process.Refresh()
        if ($process.HasExited) { throw "Official TrafficMonitor exited with $($process.ExitCode)." }
        if (!$bridge) {
            $child=Get-CimInstance Win32_Process -Filter "ParentProcessId = $($process.Id) AND Name = 'BetterMonitor.exe'" | Select-Object -First 1
            if ($child) {
                $companionPid=[int]$child.ProcessId
                $invocation=[regex]::Match($child.CommandLine,'--trafficmonitor\s+"?(Local\\BetterMonitorTM-[^"\s]+)"?\s+(\d+)(?:\s|$)')
                if (!$invocation.Success) {
                    $helperArgumentShape='missing mapping name or trailing host PID'
                    throw 'Companion command line is missing a complete mapping name or trailing host PID.'
                }
                $helperPidMatches=([int]$invocation.Groups[2].Value -eq $process.Id)
                $helperArgumentShape='mapping name and trailing PID present'
                if (!$helperPidMatches) { throw 'Companion trailing host PID does not match the isolated TrafficMonitor process.' }
                $phase='opening the companion mapping'
                $companion=Get-Process -Id $child.ProcessId
                $bridge=[IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting($invocation.Groups[1].Value,[IO.MemoryMappedFiles.MemoryMappedFileRights]::Read)
                $view=$bridge.CreateViewAccessor(0,0,[IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
                $bridgeOpen=$true
            }
        }
        if ($view) { $phase='waiting for expected fixture values in the mapping' }
        if ($view -and $view.ReadInt32(96) -eq 77 -and $view.ReadInt32(100) -eq 1) { break }
        Start-Sleep -Milliseconds 250
    }
    if (!$view -or $view.ReadInt32(96) -ne 77 -or $view.ReadInt32(100) -ne 1) { throw 'Official host failed to start the plugin or receive its agent data.' }
    $phase='checking the native plugin module and bridge header'
    $dll = $process.Modules | Where-Object ModuleName -eq 'BetterMonitorAgents.dll'
    if (!$dll) { throw 'Plugin is missing from native host modules.' }
    if ($view.ReadInt32(0) -ne 0x424D3033 -or $view.ReadInt32(4) -ne $process.Id) { throw 'Plugin bridge header mismatch.' }
    Write-Output "Official TrafficMonitor loaded $($dll.ModuleName) and received 77% / 1 active agent."
    $phase='checking the V1.86 tray tooltip refresh'
    if ($view.ReadInt32(28) -ne 17032) { throw 'Unexpected tray mapping size.' }
    $trayDeadline=[DateTime]::UtcNow.AddSeconds(10)
    $tip=$null
    do {
        $revision=$view.ReadInt32(16668)
        if ($revision -and !($revision -band 1)) {
            $bytes=[byte[]]::new(256)
            $accepted=$view.ReadInt32(16672)
            [void]$view.ReadArray(16676,$bytes,0,256)
            if ($revision -eq $view.ReadInt32(16668)) {
                $tip=[Text.Encoding]::Unicode.GetString($bytes).TrimEnd([char]0)
                break
            }
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $trayDeadline)
    if (!$tip -or $tip.Length -gt 127 -or !$tip.StartsWith("TrafficMonitor`r`n") -or
        !$tip.Contains([char]0x2191) -or !$tip.Contains([char]0x2193) -or !$tip.Contains("RAM ")) {
        throw "The official host did not publish a complete compact tray tooltip (enabled=$($view.ReadInt32(16664)), revision=$revision)."
    }
    # The runner can have a native dialog and no Explorer notification area.
    Write-Output "Official TrafficMonitor refreshed the compact tray text ($($tip.Length)/127 UTF-16 units, shell accepted=$accepted)."
    # Hosted runners can lack Explorer's taskbar. Report painting separately from loading.
    $phase='checking native taskbar paint callbacks'
    $drawDeadline=[DateTime]::UtcNow.AddSeconds(5)
    while ([DateTime]::UtcNow -lt $drawDeadline -and ($view.ReadInt32(48) -eq 0 -or $view.ReadInt32(80) -eq 0)) { Start-Sleep -Milliseconds 150 }
    $drawObserved = [bool]($view.ReadInt32(48) -and $view.ReadInt32(80) -and $view.ReadInt32(40) -gt $view.ReadInt32(32) -and $view.ReadInt32(44) -gt $view.ReadInt32(36))
    if ($drawObserved) {
        Write-Output 'Official TrafficMonitor issued a draw callback with a valid rectangle for the configured Agent status item.'
    } else {
        Write-Output 'No native taskbar paint was observed in this runner session.'
    }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        $drawSummary = if ($drawObserved) { 'observed' } else { 'not observed (host may be running without Explorer taskbar)' }
        Write-Output "::notice title=Official host probe::Smoke passed: BetterMonitorAgents.dll loaded; fixture mapping reported 77% / 1 active agent; native taskbar paint $drawSummary."
    }
} catch {
    Write-ProbeFailureAnnotation -Message $_.Exception.Message -Phase $phase -HostPid $process.Id -View $view -CompanionPid $companionPid -HelperArgumentShape $helperArgumentShape -HelperPidMatches $helperPidMatches -BridgeOpen $bridgeOpen
    throw
} finally {
    if ($view) { $view.Dispose() }
    if ($bridge) { $bridge.Dispose() }
    if (!$process.HasExited) {
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
    }
    if ($companion -and !$companion.HasExited -and !$companion.WaitForExit(5000)) { throw 'Companion survived its host.' }
}
