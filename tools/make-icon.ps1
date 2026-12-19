# Draws Orbit's mark into src/Orbit.Windows/Assets/Orbit.ico at the sizes Windows asks for.
# The shapes match OrbitFrame and OrbitNotch in Theme.xaml.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$frame = [Windows.Media.Geometry]::Parse('M23,5 L23,20 Q18,22 18,31 L18,68 Q18,82 32,82 L68,82 Q82,82 82,68 L82,31 Q82,22 77,20 L77,5 Q96,8 96,31 L96,68 Q96,96 68,96 L32,96 Q4,96 4,68 L4,31 Q4,8 23,5 Z')
$notch = [Windows.Media.Geometry]::Parse('M30,4 L70,4 L70,16 Q70,26 60,26 L40,26 Q30,26 30,16 Z')
$tile = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(16, 16, 18))
$orange = [Windows.Media.LinearGradientBrush]::new(
    [Windows.Media.Color]::FromRgb(255, 201, 140), [Windows.Media.Color]::FromRgb(255, 130, 41), 90)

$images = foreach ($size in 16, 20, 24, 32, 48, 64, 256) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size / 100, $size / 100))
    # A dark tile keeps the white mark visible on a light taskbar.
    $dc.DrawRoundedRectangle($tile, $null, [Windows.Rect]::new(0, 0, 100, 100), 24, 24)
    $dc.PushTransform([Windows.Media.MatrixTransform]::new(0.72, 0, 0, 0.72, 14, 14))
    $dc.DrawGeometry([Windows.Media.Brushes]::White, $null, $frame)
    $dc.DrawGeometry($orange, $null, $notch)
    $dc.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
}

$path = Join-Path $PSScriptRoot '..\src\Orbit.Windows\Assets\Orbit.ico'
New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
$writer = [IO.BinaryWriter]::new([IO.File]::Create([IO.Path]::GetFullPath($path)))
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($image in $images) {
        $writer.Write([byte]($image.Size % 256)); $writer.Write([byte]($image.Size % 256))
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$image.Bytes.Length); $writer.Write([uint32]$offset)
        $offset += $image.Bytes.Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image.Bytes) }
}
finally { $writer.Dispose() }
"Wrote $([IO.Path]::GetFullPath($path))"
