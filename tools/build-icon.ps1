# Render the same vector used in Settings into a multi-resolution Windows icon.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase
$source=Join-Path (Split-Path -Parent $PSScriptRoot) 'assets/BetterMonitor.xaml'
$art=[System.Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($source))
$art.Freeze()
$sizes=16,20,24,32,40,48,64,96,128,256
$frames=foreach ($size in $sizes) {
    $drawing=[Windows.Media.DrawingVisual]::new()
    $context=$drawing.RenderOpen()
    try { $context.DrawImage($art,[Windows.Rect]::new(0,0,$size,$size)) } finally { $context.Close() }
    $target=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($drawing)
    $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($target))
    $buffer=[IO.MemoryStream]::new()
    try {
        $png.Save($buffer)
        [pscustomobject]@{Size=$size;Bytes=$buffer.ToArray()}
    } finally { $buffer.Dispose() }
}
$file=[IO.BinaryWriter]::new([IO.File]::Create($Destination))
try {
    $file.Write([uint16]0); $file.Write([uint16]1); $file.Write([uint16]$frames.Count)
    $position=6+16*$frames.Count
    foreach($frame in $frames) {
        $dim=[byte]($frame.Size % 256)
        $file.Write($dim); $file.Write($dim)
        $file.Write([uint16]0); $file.Write([uint16]1); $file.Write([uint16]32)
        $file.Write([uint32]$frame.Bytes.Length); $file.Write([uint32]$position)
        $position+=$frame.Bytes.Length
    }
    foreach($frame in $frames){$file.Write([byte[]]$frame.Bytes)}
} finally { $file.Dispose() }
