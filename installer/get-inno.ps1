# Downloads the pinned Inno Setup compiler and unpacks it in dist/inno without registering it in Windows.
# To update it, change the version and the hash together. GitHub lists the hash beside each release file.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = '6.7.4'
$sha256 = 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c'

$dist = Join-Path (Split-Path $PSScriptRoot) 'dist'
$inno = Join-Path $dist 'inno'
$download = Join-Path $dist "innosetup-$version.exe"
New-Item -ItemType Directory -Force $dist | Out-Null
Invoke-WebRequest "https://github.com/jrsoftware/issrc/releases/download/is-$($version.Replace('.', '_'))/innosetup-$version.exe" -OutFile $download -UseBasicParsing
$actual = (Get-FileHash $download -Algorithm SHA256).Hash
if ($actual -ne $sha256) { Remove-Item $download; throw "Inno Setup $version has the wrong hash: $actual" }

$setup = Start-Process $download -ArgumentList '/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$inno`"" -Wait -PassThru
if ($setup.ExitCode) { throw "Inno Setup could not be unpacked ($($setup.ExitCode))" }
Remove-Item $download
Join-Path $inno 'ISCC.exe'
