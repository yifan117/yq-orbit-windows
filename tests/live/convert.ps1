# Checks Convert & zip in the running app, with sample files and settings in a temporary folder.
# It sends no keys or clicks, but opening Orbit takes the keyboard from other apps, so it only runs in GitHub Actions.
param([Parameter(Mandatory)][string]$Exe, [string]$Screens)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test takes the keyboard, so it only runs in GitHub Actions.' }
. "$PSScriptRoot\ui.ps1"
if (Orbit-Open) { 'Orbit is already open. Nothing was run.'; exit 75 }
$Exe = (Resolve-Path $Exe).Path
$root = Join-Path ([IO.Path]::GetTempPath()) "orbit-convert-$PID"
$script:p = $null
$win = { Orbit-Window $script:p.Id }

function Text($part) {
    foreach ($text in (& $win).FindAll($T::Descendants, (Condition $A::ControlTypeProperty ([Windows.Automation.ControlType]::Text)))) {
        if ($text.Current.Name -like "*$part*") { return $text.Current.Name }
    }
}
function Says($part, $wait = 15000) { Until $wait { try { Text $part } catch { } } }
function Unfinished { @(Get-ChildItem $root -Filter '*.tmp').Count -gt 0 }
function Memory { $script:p.Refresh(); [int]($script:p.PrivateMemorySize64 / 1MB) }
function Screen($name) { if ($Screens) { Start-Sleep -Milliseconds 400; Save-Screen (& $win) (Join-Path $Screens "$name.png") } }
# The longest the window takes to answer, which is how long it would look frozen.
function Longest-Wait($milliseconds) {
    $handle = [IntPtr](& $win).Current.NativeWindowHandle; $longest = 0; $answer = [IntPtr]::Zero
    $all = [Diagnostics.Stopwatch]::StartNew()
    while ($all.ElapsedMilliseconds -lt $milliseconds) {
        $one = [Diagnostics.Stopwatch]::StartNew()
        $null = [Answer]::SendMessageTimeout($handle, 0, [IntPtr]::Zero, [IntPtr]::Zero, 0, 5000, [ref]$answer)
        $longest = [Math]::Max($longest, $one.ElapsedMilliseconds); Start-Sleep -Milliseconds 5
    }
    $longest
}
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Answer { [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint wait, out IntPtr answer); }
'@

try {
    if ($Screens) { $null = New-Item -ItemType Directory -Force $Screens; $Screens = (Resolve-Path $Screens).Path }
    $null = New-Item -ItemType Directory -Force "$root\data", "$root\Trip\inner", "$root\Big"
    [IO.File]::WriteAllText("$root\Trip\inner\note.txt", 'hello')
    [IO.File]::WriteAllBytes("$root\Broken.png", [byte[]](1, 2, 3))
    $picture = New-Object Drawing.Bitmap(4000, 3000)
    $canvas = [Drawing.Graphics]::FromImage($picture)
    $canvas.FillRectangle((New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Rectangle(0, 0, 4000, 3000)), [Drawing.Color]::Coral, [Drawing.Color]::SteelBlue, 60)), 0, 0, 4000, 3000)
    $canvas.Dispose(); $picture.Save("$root\Beach_day.jpg", [Drawing.Imaging.ImageFormat]::Jpeg); $picture.Dispose()
    $block = New-Object byte[] (8MB); (New-Object Random(1)).NextBytes($block)
    foreach ($n in 1..2) { $file = [IO.File]::Create("$root\Big\$n.bin"); foreach ($i in 1..60) { $file.Write($block, 0, $block.Length) }; $file.Close() }
    $before = (Get-FileHash "$root\Beach_day.jpg").Hash

    $shelf = 'Beach_day.jpg', 'Broken.png', 'Trip', 'Big' | ForEach-Object { Join-Path $root $_ }
    $settings = @{ Shelf = $shelf } | ConvertTo-Json
    [IO.File]::WriteAllText("$root\data\settings.json", $settings)
    $env:ORBIT_DATA_DIR = "$root\data"
    $script:p = Start-Process $Exe '--background' -PassThru
    $null = $script:p.Handle

    Press $win 'Open Orbit'; Press $win 'Shelf'; Press $win 'Convert & zip'
    Check 'opens from the Shelf' (Says 'Your originals stay as they are' 5000)
    Check 'every file has a named switch, and all start on' (!('Beach_day.jpg', 'Broken.png', 'Trip', 'Big' | Where-Object { $c = Find-Control (& $win) "Include $_"; !$c -or !(Is-On $c) }))
    Screen 'convert-1'
    Press $win 'Include Big'
    "Private memory with the tool open: $(Memory) MB"

    Press $win 'Create ZIP'
    Check 'makes a ZIP' (Says 'Saved Archive.zip.')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead("$root\Archive.zip"); $names = $zip.Entries.FullName; $zip.Dispose()
    Check 'with only the chosen items in it' (($names -join '|') -eq 'Beach_day.jpg|Broken.png|Trip/|Trip/inner/|Trip/inner/note.txt')
    Check 'which joins the Shelf, left out of the next job' (Until 4000 { ($c = Find-Control (& $win) 'Include Archive.zip') -and !(Is-On $c) })
    Check 'and can be shown in File Explorer' (Find-Control (& $win) 'Show in File Explorer')

    foreach ($pair in ('JPEG', 'Beach_day (2).jpg'), ('PNG', 'Beach_day.png'), ('TIFF', 'Beach_day.tiff'), ('PDF', 'Beach_day.pdf')) {
        Press $win "Save as $($pair[0])"; Press $win 'Convert 2 images'
        Check "$($pair[0]): saves the good image and explains the damaged one" ((Says "Saved $($pair[1]). 1 failed. Broken.png is damaged" 30000) -and (Test-Path "$root\$($pair[1])"))
    }
    Screen 'convert-2'
    "HEIC offered: $($null -ne (Find-Control (& $win) 'Save as HEIC'))"
    Check 'the original is untouched' ((Get-FileHash "$root\Beach_day.jpg").Hash -eq $before)
    Press $win 'Include Broken.png'; Press $win 'Save as PNG'
    $sizes = foreach ($i in 1..8) { Press $win 'Convert 1 image'; $null = Says "Saved Beach_day ($($i + 1)).png"; Memory }
    "Private memory after each of eight conversions: $($sizes -join ', ') MB"
    Check 'memory stops growing' (($sizes[-1] - $sizes[2]) -lt 40)
    Check 'nothing unfinished is left' (!(Unfinished))

    Press $win 'Save as ZIP'; Press $win 'Include Beach_day.jpg'; Press $win 'Include Trip'; Press $win 'Include Big'
    Press $win 'Create ZIP'
    Check 'a big ZIP starts' (Until 8000 { Unfinished })
    $wait = Longest-Wait 3000
    Check "Orbit keeps answering while it works (longest wait $wait ms)" ($wait -lt 300)
    Check 'and shows progress' (Says 'Packed 1 of 2 files' 90000)
    "Private memory while zipping: $(Memory) MB"
    Screen 'convert-3'
    Press $win 'Cancel'
    Check 'Cancel stops it' (Says 'Stopped. Nothing was saved.' 5000)
    Check 'and removes what it had written' (!(Unfinished) -and !(Test-Path "$root\Big.zip"))

    Press $win 'Create ZIP'; $null = Until 8000 { Unfinished }
    Press $win 'Close Orbit'; $null = Until 4000 { Find-Control (& $win) 'Open Orbit' }
    Check 'it carries on while Orbit is closed up' (Unfinished)
    Check 'Orbit can quit partway' ((Request-Quit) -and $script:p.WaitForExit(10000) -and $script:p.ExitCode -eq 0)
    Check 'and still removes what it had written' (!(Unfinished) -and !(Test-Path "$root\Big.zip"))

    # Orbit is killed without warning, as in a crash.
    [IO.File]::WriteAllText("$root\data\settings.json", $settings)
    $script:p = Start-Process $Exe '--background' -PassThru
    $null = $script:p.Handle
    Press $win 'Open Orbit'; Press $win 'Shelf'; Press $win 'Convert & zip'; Press $win 'Create ZIP'
    $null = Until 20000 { @(Get-ChildItem $root -Filter '*.tmp' | Where-Object Length -gt 10MB).Count -gt 0 }
    Check 'a ZIP is partly written' (Unfinished)
    $script:p.Kill(); $null = $script:p.WaitForExit(5000)
    Check 'a crash leaves nothing behind' (Until 3000 { !(Unfinished) })
    Check 'and no ZIP' (!(Test-Path "$root\Archive (2).zip"))
    Check 'no errors were logged' (!(Test-Path "$root\data\errors.log"))
}
finally {
    if ($script:p -and !$script:p.HasExited) { Stop-Process -Id $script:p.Id; 'Orbit had to be stopped' }
    Remove-Item $root -Recurse -Force -ErrorAction Ignore
}
"$script:Failures failed"
exit [int]($script:Failures -gt 0)
