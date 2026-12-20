# Builds dist/orbit-windows-setup.exe from the folder that tools/package.ps1 made.
# Run installer/get-inno.ps1 first, or pass -Compiler with the path to ISCC.exe from the same version.
param(
    [string]$Source = (Join-Path (Split-Path $PSScriptRoot) 'dist\Orbit'),
    [string]$Output = (Join-Path (Split-Path $PSScriptRoot) 'dist'),
    [string]$Compiler = (Join-Path (Split-Path $PSScriptRoot) 'dist\inno\ISCC.exe')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Source = (Resolve-Path $Source).Path
if (!(Test-Path $Compiler)) { throw 'Run installer/get-inno.ps1 first' }

# The program already knows its version, so the two can't disagree.
$version = (Get-Item (Join-Path $Source 'Orbit.exe')).VersionInfo.ProductVersion.Split('+')[0]
if ($version -notmatch '^(\d+\.\d+\.\d+)(-[0-9A-Za-z.-]+)?$') { throw "Unexpected version: $version" }
$numeric = $Matches[1] + '.0'

# Wizard pictures, drawn from the app icon.
Add-Type -AssemblyName System.Drawing
$images = Join-Path $root 'dist\wizard'
New-Item -ItemType Directory -Force $images, $Output | Out-Null
$stream = [IO.File]::OpenRead((Join-Path $root 'src\Orbit.Windows\Assets\Orbit.ico'))
try { $icon = [Drawing.Icon]::new($stream, 256, 256) } finally { $stream.Dispose() }
$mark = $icon.ToBitmap()
function Save-Picture($name, $width, $height, $size, $top, $background) {
    $bitmap = [Drawing.Bitmap]::new($width, $height)
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $canvas.InterpolationMode = 'HighQualityBicubic'
    $canvas.PixelOffsetMode = 'HighQuality'
    $canvas.Clear($background)
    $canvas.DrawImage($mark, [int](($width - $size) / 2), $top, $size, $size)
    $canvas.Dispose()
    $bitmap.Save((Join-Path $images $name), [Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}
Save-Picture 'side.png' 492 942 256 300 ([Drawing.Color]::FromArgb(16, 16, 18))
Save-Picture 'corner.png' 159 159 159 0 ([Drawing.Color]::Transparent)
$mark.Dispose(); $icon.Dispose()

& $Compiler /Qp "/DAppVersion=$version" "/DNumericVersion=$numeric" "/DSource=$Source" "/DImages=$images" "/O$Output" (Join-Path $PSScriptRoot 'orbit.iss')
if ($LASTEXITCODE) { throw 'Building the setup program failed' }

# A signing step belongs here, before the hash is written.
$setup = Join-Path $Output 'orbit-windows-setup.exe'
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$setup.sha256", "$hash  orbit-windows-setup.exe`n")
"$setup  $version  $([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB  $hash"
