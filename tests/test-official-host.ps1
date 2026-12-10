# Run on a clean Windows desktop or hosted Windows runner. The installed host is never stopped.
[CmdletBinding()]
param([string]$Archive = 'portable/BetterMonitor-win-x64.zip')
$ErrorActionPreference = 'Stop'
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
$env:BETTERMONITOR_PROVIDERS='codex'
$process = Start-Process (Join-Path $app 'TrafficMonitor.exe') -WorkingDirectory $app -PassThru
$bridge=$null
$view=$null
$companion=$null
try {
    $timeout=[DateTime]::UtcNow.AddSeconds(50)
    while ([DateTime]::UtcNow -lt $timeout) {
        $process.Refresh()
        if ($process.HasExited) { throw "Official TrafficMonitor exited with $($process.ExitCode)." }
        if (!$bridge) {
            $child=Get-CimInstance Win32_Process -Filter "ParentProcessId = $($process.Id) AND Name = 'BetterMonitor.exe'" | Select-Object -First 1
            if ($child -and $child.CommandLine -match '(Local\\BetterMonitorTM-[^"\s]+)') {
                $companion=Get-Process -Id $child.ProcessId
                $bridge=[IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting($matches[1],[IO.MemoryMappedFiles.MemoryMappedFileRights]::Read)
                $view=$bridge.CreateViewAccessor(0,128,[IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
            }
        }
        if ($view -and $view.ReadInt32(96) -eq 77 -and $view.ReadInt32(100) -eq 1) { break }
        Start-Sleep -Milliseconds 250
    }
    if (!$view -or $view.ReadInt32(96) -ne 77 -or $view.ReadInt32(100) -ne 1) { throw 'Official host failed to start the plugin or receive its agent data.' }
    $dll = $process.Modules | Where-Object ModuleName -eq 'BetterMonitorAgents.dll'
    if (!$dll) { throw 'Plugin is missing from native host modules.' }
    if ($view.ReadInt32(0) -ne 0x424D3033 -or $view.ReadInt32(4) -ne $process.Id) { throw 'Plugin bridge header mismatch.' }
    Write-Output "Official TrafficMonitor loaded $($dll.ModuleName) and received 77% / 1 active agent."
    # Hosted runners can lack Explorer's taskbar. Report painting separately from loading.
    $drawDeadline=[DateTime]::UtcNow.AddSeconds(5)
    while ([DateTime]::UtcNow -lt $drawDeadline -and ($view.ReadInt32(48) -eq 0 -or $view.ReadInt32(80) -eq 0)) { Start-Sleep -Milliseconds 150 }
    if ($view.ReadInt32(48) -and $view.ReadInt32(80) -and $view.ReadInt32(40) -gt $view.ReadInt32(32) -and $view.ReadInt32(44) -gt $view.ReadInt32(36)) {
        Write-Output 'Official TrafficMonitor issued a draw callback with a valid rectangle for the configured Agent status item.'
    } else {
        Write-Output 'No native taskbar paint was observed in this runner session.'
    }
} finally {
    if ($view) { $view.Dispose() }
    if ($bridge) { $bridge.Dispose() }
    if (!$process.HasExited) {
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
    }
    if ($companion -and !$companion.HasExited -and !$companion.WaitForExit(5000)) { throw 'Companion survived its host.' }
}
