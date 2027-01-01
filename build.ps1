# Build BetterMonitor and the TrafficMonitor x64 plugin release package.
[CmdletBinding()]
param(
    [switch]$Test,
    [string]$OutputDirectory = 'dist/v0.15.14'
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $target = 'x86_64-pc-windows-msvc'
    $out = [System.IO.Path]::GetFullPath(
        $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    )
    New-Item -ItemType Directory -Force -Path $out | Out-Null

    & (Join-Path $PSScriptRoot 'tools/get-webview2.ps1') -DestinationDirectory $out
    if ($LASTEXITCODE) { throw 'WebView2 dependency preparation failed.' }

    if ($Test) {
        cargo test --locked --target $target
        if ($LASTEXITCODE) { throw 'Rust tests failed.' }
    }
    cargo build --locked --release --target $target
    if ($LASTEXITCODE) { throw 'Rust build failed.' }

    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $references = @(
        'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Web.Extensions.dll',
        'System.IO.Compression.dll', 'System.Xaml.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll',
        'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll'
    )
    $applicationIcon = Join-Path $out 'BetterMonitor.ico'
    & (Join-Path $PSScriptRoot 'tools/build-icon.ps1') -Destination $applicationIcon
    # Compile a PS 2.0 effect once, then embed it in the companion. Users need
    # neither the SDK nor an extra shader file in their plugin directory.
    $fxc = (Get-Command fxc.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Path
    if (!$fxc) {
        $kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
        $fxc = Get-ChildItem -Path (Join-Path $kits 'bin\*\x64\fxc.exe') -File |
            Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (!$fxc) { throw 'Install the Windows SDK with the x64 DirectX shader compiler (fxc.exe).' }
    $shader = Join-Path $out 'GlassLens.ps'
    & $fxc /nologo /T ps_2_0 /E main /O3 /Fo $shader ui\GlassLens.hlsl
    if ($LASTEXITCODE) { throw 'Glass shader build failed.' }

    $ui = Join-Path $out 'BetterMonitor.exe'
    $argsCsc = @(
        '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output',
        '/codepage:65001', '/win32manifest:ui/app.manifest', "/win32icon:$applicationIcon",
        '/resource:assets/BetterMonitor.xaml,BetterMonitor.Brand.xaml',
        '/resource:assets/openai.svg,BetterMonitor.OpenAi.svg',
        '/resource:assets/codex.svg,BetterMonitor.Codex.svg', "/out:$ui"
    )
    $argsCsc += $references | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    $argsCsc += @(
        "/reference:$(Join-Path $out 'Microsoft.Web.WebView2.Core.dll')",
        "/reference:$(Join-Path $out 'Microsoft.Web.WebView2.Wpf.dll')"
    )
    $argsCsc += "/resource:$shader,BetterMonitor.GlassLens.ps"
    $argsCsc += '/resource:ui/DotSurface.js,BetterMonitor.DotSurface.js'
    $argsCsc += '/resource:ui/SettingsControls.xaml,BetterMonitor.SettingsControls.xaml'
    $argsCsc += Get-ChildItem -LiteralPath 'ui' -Filter '*.cs' | ForEach-Object { $_.FullName }
    & (Join-Path $framework 'csc.exe') @argsCsc
    if ($LASTEXITCODE) { throw 'Windows UI build failed.' }

    if ($Test) {
        $scrollCheck = Join-Path $out 'ChatScrollTest.exe'
        $wpfReferences = $references | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
        $iconTest = Join-Path $out 'IconMediaTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$iconTest" @wpfReferences ui\Preferences.cs ui\IconMedia.cs ui\IconSource.cs ui\IconPublisher.cs tests\IconMediaTest.cs
        if ($LASTEXITCODE) { throw 'Icon test build failed.' }
        & $iconTest assets\codex.svg assets\openai.svg
        if ($LASTEXITCODE) { throw 'Icon tests failed.' }
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 "/out:$scrollCheck" "/reference:$ui" @wpfReferences tests\ChatScroll.cs
        if ($LASTEXITCODE) { throw 'Chat list test build failed.' }
        & $scrollCheck
        if ($LASTEXITCODE) { throw 'Chat list test failed.' }
        $check = Join-Path $PSScriptRoot 'target/preferences-alerts-test.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$check" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ui\Preferences.cs ui\Alerts.cs ui\QuotaAlerts.cs tests\PreferencesAndAlerts.cs
        if ($LASTEXITCODE) { throw 'Settings and alert test build failed.' }
        & $check
        if ($LASTEXITCODE) { throw 'Settings or alert check failed.' }
        foreach ($component in 'ResetFeed','ResetNotice') {
            $newsCheck = Join-Path $out ($component+'Test.exe')
            $newsSources = @("ui\$component.cs","tests\${component}Test.cs")
            if ($component -eq 'ResetNotice') { $newsSources += 'ui\ResetAnnouncements.cs' }
            & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$newsCheck" /r:System.Web.Extensions.dll @newsSources
            if ($LASTEXITCODE) { throw "$component test build failed." }
            & $newsCheck
            if ($LASTEXITCODE) { throw "$component checks failed." }
        }
        $sensorCheck = Join-Path $out 'SensorRecoveryTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$sensorCheck" ui\SensorRecovery.cs tests\SensorRecoveryTest.cs
        if ($LASTEXITCODE) { throw 'Sensor recovery test build failed.' }
        & $sensorCheck
        if ($LASTEXITCODE) { throw 'Sensor recovery checks failed.' }
        $dotCheck = Join-Path $out 'DotBoundsAndNavigationTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$dotCheck" "/reference:$ui" /reference:System.Drawing.dll tests\DotBoundsAndNavigation.cs
        if ($LASTEXITCODE) { throw 'Dot test build failed.' }
        Push-Location $out
        try { & $dotCheck $ui }
        finally { Pop-Location }
        if ($LASTEXITCODE) { throw 'Dot navigation, bounds, or protocol checks failed.' }
        $appearanceCheck = Join-Path $out 'DotAppearanceCheck.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$appearanceCheck" @wpfReferences ui\DotAppearance.cs tests\DotAppearanceCheck.cs
        if ($LASTEXITCODE) { throw 'Dot appearance test build failed.' }
        & $appearanceCheck
        if ($LASTEXITCODE) { throw 'Dot appearance test failed.' }
        $views = Join-Path $out 'MonitorViews.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$views" @wpfReferences tests\MonitorViews.cs
        if ($LASTEXITCODE) { throw 'Monitor surface test build failed.' }
        & $views $ui
        if ($LASTEXITCODE) { throw 'Monitor surface tests failed.' }
        $hoverCheck = Join-Path $out 'ResetHoverTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$hoverCheck" @wpfReferences tests\ResetHoverTest.cs
        if ($LASTEXITCODE) { throw 'Reset link test build failed.' }
        & $hoverCheck $ui
        if ($LASTEXITCODE) { throw 'Reset link checks failed.' }
        $pillCheck = Join-Path $out 'ResetPillTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$pillCheck" @wpfReferences tests\ResetPillTest.cs
        if ($LASTEXITCODE) { throw 'Reset announcement test build failed.' }
        & $pillCheck $ui
        if ($LASTEXITCODE) { throw 'Reset announcement checks failed.' }
        $lensCheck = Join-Path $out 'GlassLensTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$lensCheck" @wpfReferences tests\GlassLensTest.cs
        if ($LASTEXITCODE) { throw 'Glass lens test build failed.' }
        & $lensCheck $ui
        if ($LASTEXITCODE) { throw 'Glass lens rendering checks failed.' }
        $layerCheck = Join-Path $out 'TaskbarLayerTest.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$layerCheck" @wpfReferences tests\TaskbarLayer.cs
        if ($LASTEXITCODE) { throw 'Taskbar layer test build failed.' }
        & $layerCheck $ui
        if ($LASTEXITCODE) { throw 'Taskbar layer checks failed.' }
        $caption = Join-Path $out 'SettingsCaption.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$caption" @wpfReferences tests\SettingsCaption.cs
        if ($LASTEXITCODE) { throw 'Settings caption test build failed.' }
        & $caption $ui
        if ($LASTEXITCODE) { throw 'Settings caption test failed.' }
        $recovery = Join-Path $out 'EngineRecovery.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$recovery" tests\EngineRecovery.cs
        if ($LASTEXITCODE) { throw 'Collector recovery test build failed.' }
        & $recovery $ui
        if ($LASTEXITCODE) { throw 'Collector recovery tests failed.' }
        $standalone = Join-Path $out 'StandaloneChecks.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$standalone" @wpfReferences tests\StandaloneChecks.cs
        if ($LASTEXITCODE) { throw 'Standalone test build failed.' }
        & $standalone $ui
        if ($LASTEXITCODE) { throw 'Standalone checks failed.' }
    }

    Copy-Item -LiteralPath "target/$target/release/bettermonitor-engine.exe" -Destination (Join-Path $out 'bettermonitor-engine.exe') -Force
    Copy-Item -LiteralPath 'README.md', 'NOTICE.md' -Destination $out -Force
    Copy-Item -LiteralPath 'plugin/vendor/LICENSE' -Destination (Join-Path $out 'LICENSE-TrafficMonitor.txt') -Force

    & (Join-Path $PSScriptRoot 'tools/build-plugin.ps1') -OutputDirectory $out -Test:$Test
    if ($LASTEXITCODE) { throw 'TrafficMonitor plugin build failed.' }
    if ($Test) {
        $preview = Join-Path $out 'PreviewMotion.exe'
        & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 "/out:$preview" @wpfReferences tests\PreviewMotion.cs
        if ($LASTEXITCODE) { throw 'Preview test build failed.' }
        & $preview $ui
        if ($LASTEXITCODE) { throw 'Preview checks failed.' }
    }

    $zip = Join-Path $out 'BetterMonitor-TrafficMonitor-x64.zip'
    $outFull = [System.IO.Path]::GetFullPath($out).TrimEnd('\')
    $package = Join-Path $out ('.package-' + [Guid]::NewGuid().ToString('N'))
    $packageFull = [System.IO.Path]::GetFullPath($package)
    $packageParent = [System.IO.Path]::GetDirectoryName($packageFull).TrimEnd('\')
    if (-not [string]::Equals($packageParent, $outFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Package staging path is not a direct child of the output directory: $packageFull"
    }
    if (Test-Path -LiteralPath $packageFull) { throw "Refusing to overwrite package staging directory: $packageFull" }
    $stageCreated = $false
    try {
        $pluginDir = Join-Path $package 'plugins/BetterMonitor'
        New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
        $stageCreated = $true
        Copy-Item -LiteralPath (Join-Path $out 'BetterMonitor.exe'), (Join-Path $out 'bettermonitor-engine.exe'), (Join-Path $out 'Microsoft.Web.WebView2.Core.dll'), (Join-Path $out 'Microsoft.Web.WebView2.Wpf.dll'), (Join-Path $out 'WebView2Loader.dll'), (Join-Path $out 'WebView2-LICENSE.txt'), (Join-Path $out 'WebView2-NOTICE.txt') -Destination $pluginDir
        Copy-Item -LiteralPath (Join-Path $out 'plugins/BetterMonitorAgents.dll') -Destination (Join-Path $package 'plugins')
        Copy-Item -LiteralPath (Join-Path $out 'README.md'), (Join-Path $out 'NOTICE.md') -Destination $package
        Copy-Item -LiteralPath 'plugin/vendor/LICENSE' -Destination (Join-Path $package 'LICENSE')
        Copy-Item -LiteralPath 'assets/LICENSE-LobeHub.txt','assets/LICENSE-Normalization.txt' -Destination $package
        $imageDirectory = Join-Path $package 'docs/images'
        [void][IO.Directory]::CreateDirectory($imageDirectory)
        Copy-Item -LiteralPath 'docs/images/codex-popup.png','docs/images/windows-settings.png','docs/images/hardware-popup.png','docs/images/usage-strip.png','docs/images/usage-news.png','docs/images/reset-announcement.png','docs/images/glass-comparison.png' -Destination $imageDirectory

        Compress-Archive -Path (Join-Path $package '*') -DestinationPath $zip -Force
    } finally {
        if ($stageCreated -and [string]::Equals(
            [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($package)).TrimEnd('\'),
            $outFull,
            [StringComparison]::OrdinalIgnoreCase
        )) {
            Remove-Item -LiteralPath $packageFull -Recurse -Force
        }
    }
    Write-Output $zip
} finally {
    Pop-Location
}
