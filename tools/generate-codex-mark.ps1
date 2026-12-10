# Regenerate the native taskbar coverage mask from the same vector the popup uses.
# Run with Windows PowerShell -STA.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase, PresentationCore
$root = Split-Path -Parent $PSScriptRoot
$svg = [xml](Get-Content -LiteralPath (Join-Path $root 'assets/codex.svg') -Raw)
$geometry = [Windows.Media.Geometry]::Parse($svg.svg.path.d)
$size = 64
$visual = [Windows.Media.DrawingVisual]::new()
$drawing = $visual.RenderOpen()
$drawing.PushTransform([Windows.Media.ScaleTransform]::new($size / 24.0, $size / 24.0))
$drawing.DrawGeometry([Windows.Media.Brushes]::White, $null, $geometry)
$drawing.Pop()
$drawing.Close()
$bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$bytes = [byte[]]::new($size * $size * 4)
$bitmap.CopyPixels($bytes, $size * 4, 0)
$rows = for ($y = 0; $y -lt $size; $y++) {
    $coverage = for ($x = 0; $x -lt $size; $x++) { $bytes[($y * $size + $x) * 4 + 3] }
    '    ' + ($coverage -join ', ') + ','
}
$header = @('// Generated from assets/codex.svg (LobeHub, MIT) by tools/generate-codex-mark.ps1.',
    '#pragma once', 'static constexpr int kCodexMarkSize = 64;',
    'static constexpr unsigned char kCodexMarkAlpha[kCodexMarkSize * kCodexMarkSize] = {') + $rows + '};'
[IO.File]::WriteAllLines((Join-Path $root 'plugin/mark.h'), [string[]]$header)
