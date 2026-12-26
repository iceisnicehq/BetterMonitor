[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DestinationDirectory
)

$ErrorActionPreference = 'Stop'
$version = '1.0.3650.58'
$expectedHash = '911A472128C82AC8BAA0C486C23342CC9DD6E7DC50D754E676726642CA065C60'
$packageName = "microsoft.web.webview2.$version.nupkg"
$cacheDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) ".cache/webview2/$version"
$packagePath = Join-Path $cacheDirectory $packageName
$packageUrl = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/$packageName"

[void][IO.Directory]::CreateDirectory($cacheDirectory)
$validPackage = $false
if (Test-Path -LiteralPath $packagePath -PathType Leaf) {
    $actualHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
    $validPackage = [string]::Equals($actualHash, $expectedHash, [StringComparison]::OrdinalIgnoreCase)
    if (-not $validPackage) {
        Remove-Item -LiteralPath $packagePath -Force
    }
}

if (-not $validPackage) {
    $downloadPath = Join-Path $cacheDirectory ('.download-' + [Guid]::NewGuid().ToString('N') + '.nupkg')
    try {
        Invoke-WebRequest -Uri $packageUrl -OutFile $downloadPath -UseBasicParsing
        $actualHash = (Get-FileHash -LiteralPath $downloadPath -Algorithm SHA256).Hash
        if (-not [string]::Equals($actualHash, $expectedHash, [StringComparison]::OrdinalIgnoreCase)) {
            throw "WebView2 NuGet SHA-256 mismatch. Expected $expectedHash; got $actualHash."
        }
        Move-Item -LiteralPath $downloadPath -Destination $packagePath
    } finally {
        if (Test-Path -LiteralPath $downloadPath) {
            Remove-Item -LiteralPath $downloadPath -Force
        }
    }
}

$destination = [IO.Path]::GetFullPath($DestinationDirectory)
[void][IO.Directory]::CreateDirectory($destination)
$stageName = '.webview2-' + [Guid]::NewGuid().ToString('N')
$stage = Join-Path $cacheDirectory $stageName
$archiveCopy = Join-Path $cacheDirectory ($stageName + '.zip')
$stageFull = [IO.Path]::GetFullPath($stage).TrimEnd('\')
$cacheFull = [IO.Path]::GetFullPath($cacheDirectory).TrimEnd('\')
if (-not $stageFull.StartsWith($cacheFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "WebView2 extraction path escapes its cache directory: $stageFull"
}

$files = @(
    @{ Source = 'lib/net462/Microsoft.Web.WebView2.Core.dll'; Name = 'Microsoft.Web.WebView2.Core.dll' },
    @{ Source = 'lib/net462/Microsoft.Web.WebView2.Wpf.dll'; Name = 'Microsoft.Web.WebView2.Wpf.dll' },
    @{ Source = 'runtimes/win-x64/native/WebView2Loader.dll'; Name = 'WebView2Loader.dll' },
    @{ Source = 'LICENSE.txt'; Name = 'WebView2-LICENSE.txt' },
    @{ Source = 'NOTICE.txt'; Name = 'WebView2-NOTICE.txt' }
)

try {
    Copy-Item -LiteralPath $packagePath -Destination $archiveCopy
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($archiveCopy)
    try {
        foreach ($entry in $archive.Entries) {
            $relativeEntry = $entry.FullName.Replace('/', '\')
            if ([IO.Path]::IsPathRooted($relativeEntry)) {
                throw "WebView2 archive contains a rooted path: $($entry.FullName)"
            }
            $entryFull = [IO.Path]::GetFullPath((Join-Path $stage $relativeEntry))
            if (-not $entryFull.StartsWith($stageFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw "WebView2 archive path escapes extraction directory: $($entry.FullName)"
            }
        }
    } finally {
        $archive.Dispose()
    }
    Expand-Archive -LiteralPath $archiveCopy -DestinationPath $stage -Force
    foreach ($file in $files) {
        $sourcePath = Join-Path $stage ($file.Source.Replace('/', '\'))
        $sourceFull = [IO.Path]::GetFullPath($sourcePath)
        if (-not $sourceFull.StartsWith($stageFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "WebView2 archive path escapes extraction directory: $sourceFull"
        }
        if (-not (Test-Path -LiteralPath $sourceFull -PathType Leaf)) {
            throw "Required WebView2 package file is missing: $($file.Source)"
        }
        Copy-Item -LiteralPath $sourceFull -Destination (Join-Path $destination $file.Name) -Force
    }
} finally {
    if (Test-Path -LiteralPath $archiveCopy) {
        Remove-Item -LiteralPath $archiveCopy -Force
    }
    if ((Test-Path -LiteralPath $stage) -and [string]::Equals(
        [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)).TrimEnd('\'),
        $cacheFull,
        [StringComparison]::OrdinalIgnoreCase
    )) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
