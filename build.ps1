# Build the portable x64 package with Rust and the Windows .NET Framework compiler.
[CmdletBinding()]
param([switch]$Test, [string]$OutputDirectory = 'dist')
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $target = 'x86_64-pc-windows-msvc'
    if ($Test) {
        cargo test --locked --target $target
        if ($LASTEXITCODE) { throw 'Rust tests failed.' }
    }
    cargo build --locked --release --target $target
    if ($LASTEXITCODE) { throw 'Rust build failed.' }

    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $out = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $references = @('System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Web.Extensions.dll',
                    'System.Xaml.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll',
                    'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll')
    $argsCsc = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output',
                 '/codepage:65001', '/win32manifest:ui/app.manifest', '/resource:assets/openai.svg,BetterMonitor.OpenAi.svg',
                 "/out:$out\BetterMonitor.exe")
    $argsCsc += $references | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    $argsCsc += Get-ChildItem -LiteralPath 'ui' -Filter '*.cs' | ForEach-Object { $_.FullName }
    & (Join-Path $framework 'csc.exe') @argsCsc
    if ($LASTEXITCODE) { throw 'Windows UI build failed.' }
    if ($Test) {
        $check = Join-Path $PSScriptRoot 'target/preferences-alerts-test.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$check" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll ui\Preferences.cs ui\Alerts.cs tests\PreferencesAndAlerts.cs
        if ($LASTEXITCODE) { throw 'Settings and alert test build failed.' }
        & $check
        if ($LASTEXITCODE) { throw 'Settings or alert check failed.' }
    }

    Copy-Item -LiteralPath "target/$target/release/bettermonitor-engine.exe" -Destination $out
    Copy-Item -LiteralPath 'README.md', 'NOTICE.md' -Destination $out
    $entries = 'BetterMonitor.exe','bettermonitor-engine.exe','README.md','NOTICE.md' | ForEach-Object { Join-Path $out $_ }
    Compress-Archive -LiteralPath $entries -DestinationPath "$out/BetterMonitor-win-x64.zip" -Force
    Write-Output "$out/BetterMonitor-win-x64.zip"
} finally {
    Pop-Location
}
