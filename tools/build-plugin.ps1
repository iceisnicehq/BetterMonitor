# Compile and validate the TrafficMonitor x64 plugin using the installed MSVC.
[CmdletBinding()]
param(
    [string]$OutputDirectory = 'dist/v0.15.11',
    [switch]$Temperatures,
    [switch]$Test
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $out = [System.IO.Path]::GetFullPath($OutputDirectory)
} else {
    $out = [System.IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
}
$pluginDir = Join-Path $repo 'plugin'
$vendorDir = Join-Path $pluginDir 'vendor'
$header = Join-Path $vendorDir 'PluginInterface.h'
$license = Join-Path $vendorDir 'LICENSE'
if (-not (Test-Path -LiteralPath $header -PathType Leaf)) { throw "Required TrafficMonitor SDK header is missing: $header" }
if (-not (Test-Path -LiteralPath $license -PathType Leaf)) { throw "Required TrafficMonitor license is missing: $license" }

# Only compile native implementation sources directly under plugin/. Tests and
# vendored SDK files are deliberately never passed to cl.exe.
$sourceDir = if ($Temperatures) { Join-Path $pluginDir 'temperatures' } else { $pluginDir }
$sources = @(Get-ChildItem -LiteralPath $sourceDir -File -Filter '*.cpp' |
    Where-Object { $_.Name -notmatch '(^|[._-])(test|tests)([._-]|$)' } |
    Sort-Object Name)
if ($sources.Count -eq 0) { throw "No plugin sources found in $sourceDir." }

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

$dllDir = Join-Path $out 'plugins'
New-Item -ItemType Directory -Force -Path $dllDir | Out-Null
$pluginName = if ($Temperatures) { 'BetterMonitorTemperatures' } else { 'BetterMonitorAgents' }
$dll = Join-Path $dllDir "$pluginName.dll"
$objDir = Join-Path $out 'plugin-obj'
New-Item -ItemType Directory -Force -Path $objDir | Out-Null
$compilerArgs = @(
    '/nologo', '/LD', '/MT', '/O2', '/W4', '/EHsc', '/std:c++17', '/DUNICODE', '/D_UNICODE',
    "/I$vendorDir", "/Fo$objDir\", "/Fe$dll"
)
$compilerArgs += $sources | ForEach-Object { $_.FullName }
$compilerArgs += @(
    '/link', '/MACHINE:X64', "/IMPLIB:$objDir\$pluginName.lib",
    'user32.lib', 'gdi32.lib', 'msimg32.lib', 'ole32.lib', 'oleaut32.lib', 'shell32.lib', 'comctl32.lib', 'uuid.lib'
)
& cl.exe @compilerArgs
if ($LASTEXITCODE) { throw 'MSVC plugin compilation failed.' }

$headers = & dumpbin.exe /headers $dll | Out-String
if ($headers -notmatch '8664 machine \(x64\)') { throw 'The produced plugin is not an x64 DLL.' }
$exports = & dumpbin.exe /exports $dll | Out-String
if ($exports -notmatch '(?m)\bTMPluginGetInstance\b') { throw 'The plugin does not export TMPluginGetInstance.' }
if (!$Temperatures -and $exports -notmatch '(?m)\bBMOpenDot\b') { throw 'The plugin does not export the normal-user Dot launcher.' }
$dependencies = & dumpbin.exe /dependents $dll | Out-String
if ($dependencies -match '(?im)\b(?:VCRUNTIME|MSVCP|CONCRT)[^\s]*\.dll\b') {
    throw 'The plugin imports a Visual C++ runtime DLL despite the required /MT build.'
}

if ($Test) {
    if ($Temperatures) {
        $probe = Join-Path $objDir 'TemperatureTest.exe'
        & cl.exe /nologo /MT /EHsc /std:c++17 /DUNICODE /D_UNICODE "/I$vendorDir" "/Fo$objDir\" "/Fe$probe" (Join-Path $repo 'tests/native/TemperatureTest.cpp') user32.lib gdi32.lib
        if ($LASTEXITCODE) { throw 'Temperature test compilation failed.' }
        & $probe $dll
        if ($LASTEXITCODE) { throw 'Temperature plugin test failed.' }
    }
    if (!$Temperatures) {
        foreach ($testName in @('TrayTipText','TrayTipHost')) {
            $trayProbe = Join-Path $objDir "$testName.exe"
            & cl.exe /nologo /MT /EHsc /std:c++17 /DUNICODE /D_UNICODE "/Fo$objDir\" "/Fe$trayProbe" (Join-Path $repo "tests/native/$testName.cpp") user32.lib shell32.lib comctl32.lib
            if ($LASTEXITCODE) { throw "$testName compilation failed." }
            & $trayProbe
            if ($LASTEXITCODE) { throw "$testName failed." }
        }
        $probe = Join-Path $objDir 'IconRender.exe'
        & cl.exe /nologo /MT /EHsc /std:c++17 /DUNICODE /D_UNICODE "/Fo$objDir\" "/Fe$probe" (Join-Path $repo 'tests/native/IconRender.cpp') user32.lib gdi32.lib msimg32.lib ole32.lib shell32.lib comctl32.lib
        if ($LASTEXITCODE) { throw 'Icon renderer test compilation failed.' }
        & $probe (Join-Path $objDir 'IconRender.bmp')
        if ($LASTEXITCODE) { throw 'Icon renderer test failed.' }
    }
    Write-Output 'Plugin checks passed: x64 machine, TMPluginGetInstance export, no VC runtime DLL dependency.'
}
Write-Output $dll
if ($Temperatures) {
    # Write only the two expected entries, even if a previous stage contains other files.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $out 'BetterMonitor-Temperatures-x64.zip'
    $file = [IO.File]::Create($zip)
    try {
        $package = [IO.Compression.ZipArchive]::new($file,[IO.Compression.ZipArchiveMode]::Create)
        try {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($package,$dll,'plugins/BetterMonitorTemperatures.dll')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($package,$license,'LICENSE')
        } finally { $package.Dispose() }
    } finally { $file.Dispose() }
    Write-Output $zip
}
