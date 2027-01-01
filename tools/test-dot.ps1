# Run the bridge against a local, disposable WebView2 test page. No sign-in.
[CmdletBinding()]
param([string]$OutputDirectory = 'dist/v0.15.15')
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$assemblies = 'System.Xaml.dll','WPF\PresentationFramework.dll','WPF\PresentationCore.dll','WPF\WindowsBase.dll'
$refs = $assemblies | ForEach-Object { "/r:$(Join-Path $framework $_)" }
Push-Location $repository
try {
    $out = (Resolve-Path -LiteralPath $OutputDirectory).Path
    $exe = Join-Path $out 'DotFixture.exe'
    & "$framework\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 @refs "/r:$out\Microsoft.Web.WebView2.Core.dll" "/r:$out\Microsoft.Web.WebView2.Wpf.dll" "/out:$exe" tests\DotFixture.cs
    if ($LASTEXITCODE) { throw 'Could not compile the Dot fixture.' }
    $target = [IO.Directory]::CreateDirectory((Join-Path $repository 'target')).FullName
    $profile = Join-Path $target ('dot-fixture-' + [Guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $profile) { throw 'Unexpected fixture path collision.' }
    try {
        & $exe (Join-Path $repository 'ui\DotSurface.js') $profile
        if ($LASTEXITCODE) { throw 'Dot fixture failed.' }
    } finally {
        if (Test-Path -LiteralPath $profile) {
            $resolved = (Resolve-Path -LiteralPath $profile).Path
            if ([IO.Path]::GetDirectoryName($resolved) -ne $target -or [IO.Path]::GetFileName($resolved) -notmatch '^dot-fixture-[0-9a-f]{32}$') {
                throw 'Refusing to clean an unexpected profile path.'
            }
            # The runtime may take a moment to drop the last file handle.
            for ($n = 0; $n -lt 12; ++$n) {
                try { Remove-Item -LiteralPath $resolved -Recurse -Force; break }
                catch { if ($n -eq 11) { throw }; Start-Sleep -Milliseconds 250 }
            }
        }
    }
} finally { Pop-Location }
