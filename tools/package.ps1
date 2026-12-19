# Builds dist/orbit-windows-x64.zip: Orbit as one program, with .NET included, so it runs on a PC without .NET installed.
# The program itself is left uncompressed: compressing it doubled memory use and barely changed the size of the ZIP.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dist = Join-Path $root 'dist'
$app = Join-Path $dist 'Orbit'
$zip = Join-Path $dist 'orbit-windows-x64.zip'

Remove-Item $app, $zip, "$zip.sha256" -Recurse -Force -ErrorAction Ignore
dotnet publish (Join-Path $root 'src\Orbit.Windows') -c Release -r win-x64 --self-contained true -o $app `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE) { throw 'Publishing failed' }

Copy-Item (Join-Path $root 'LICENSE') (Join-Path $app 'LICENSE.txt')
Copy-Item (Join-Path $root 'NOTICE.md') $app

# .NET is redistributed here, so its own licence and notices go with it.
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item (Join-Path $dotnet 'LICENSE.txt') (Join-Path $app 'DOTNET-LICENSE.txt')
Copy-Item (Join-Path $dotnet 'ThirdPartyNotices.txt') (Join-Path $app 'DOTNET-NOTICES.txt')

# A signing step belongs here, before the files are zipped.
Compress-Archive $app $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $(Split-Path $zip -Leaf)`n")
Get-ChildItem $app | Format-Table Name, Length
"$zip  $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB  $hash"
