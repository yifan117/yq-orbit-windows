# Checks Capture, Copy text and Eyedropper in the running app, with settings in a temporary folder.
# It reads the whole screen and presses keys, so it only runs in GitHub Actions.
param([Parameter(Mandatory)][string]$Exe, [string]$Screens)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test reads the screen and presses keys, so it only runs in GitHub Actions.' }
. "$PSScriptRoot\ui.ps1"
if (Orbit-Open) { 'Orbit is already open. Nothing was run.'; exit 75 }
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Display {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string name, int mode, byte[] settings);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(byte[] settings, uint flags);
  [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsW")] static extern int Reset(IntPtr none, uint flags);
  // Switches to the first mode of another size. The size is at bytes 172 and 176 of a 220-byte DEVMODEW.
  public static bool Change(int width) {
    for (var mode = 0; mode < 500; mode++) {
      var s = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(s, 68);
      if (!EnumDisplaySettingsW(null, mode, s)) return false;
      if (BitConverter.ToInt32(s, 172) != width && ChangeDisplaySettingsW(s, 0) == 0) return true;
    }
    return false;
  }
  public static void Restore() { Reset(IntPtr.Zero, 0); }
}
'@
$Exe = (Resolve-Path $Exe).Path
$root = Join-Path ([IO.Path]::GetTempPath()) "orbit-capture-$PID"
$script:p = $null
$enter = 0x0D; $esc = 0x1B

function Named($pattern) {
    foreach ($w in $A::RootElement.FindAll($T::Children, (Condition $A::ProcessIdProperty $script:p.Id))) { try { if ($w.Current.Name -match $pattern) { return $w } } catch { } }
}
$win = { Named '^Orbit$' }
function Picker { Named '^Orbit\. ' }
function Text($part) {
    foreach ($text in (& $win).FindAll($T::Descendants, (Condition $A::ControlTypeProperty ([Windows.Automation.ControlType]::Text)))) {
        if ($text.Current.Name -like "*$part*") { return $text.Current.Name }
    }
}
function Says($part, $wait = 10000) { Until $wait { try { Text $part } catch { } } }
function Start-Pick($button) {
    Press $win $button
    if (!(Until 8000 { ($w = Picker) -and $w.Current.ProcessId -eq $A::FocusedElement.Current.ProcessId })) { throw "No picker after $button" }
    Start-Sleep -Milliseconds 150
}
function Gone { Until 3000 { !(Picker) } }
function Screen($name, $window) { if ($Screens) { Start-Sleep -Milliseconds 400; Save-Screen $window (Join-Path $Screens "$name.png") } }
function Memory { $script:p.Refresh(); [int]($script:p.PrivateMemorySize64 / 1MB) }

try {
    if ($Screens) { $null = New-Item -ItemType Directory -Force $Screens; $Screens = (Resolve-Path $Screens).Path }
    $null = New-Item -ItemType Directory -Force "$root\data", "$root\saved"
    [IO.File]::WriteAllText("$root\data\settings.json", (@{ CaptureFolder = "$root\saved"; Tabs = 'page:tools', 'tool:capture', 'tool:copy-text', 'tool:eyedropper' } | ConvertTo-Json))
    $env:ORBIT_DATA_DIR = "$root\data"
    $script:p = Start-Process $Exe '--background' -PassThru
    $null = $script:p.Handle
    $size = [Windows.Forms.Screen]::PrimaryScreen.Bounds.Size

    Press $win 'Open Orbit'; Press $win 'Capture'
    Check 'nothing is captured until asked' (Says 'Nothing is saved or copied until you choose')
    "Private memory with the tool open: $(Memory) MB"
    Start-Pick 'Area'
    Screen 'capture-1' (Picker)
    Send-Keys $esc
    Check 'Esc closes the picker' (Gone)
    Check 'and brings Orbit back' (Until 5000 { Find-Control (& $win) 'Display' })

    Start-Pick 'Display'; Send-Keys $enter
    Check 'captures the display at its real size' (Says "$($size.Width) $([char]0xD7) $($size.Height)")
    Check 'without saving it' (!(Get-ChildItem "$root\saved"))
    Press $win 'Save'
    Check 'saves when asked' (Says 'Saved Orbit ')
    $picture = [Drawing.Image]::FromFile((Get-ChildItem "$root\saved\*.png").FullName)
    Check 'as a picture of the same size' ($picture.Size -eq $size); $picture.Dispose()
    Screen 'capture-2' (& $win)

    $sizes = foreach ($i in 1..8) { Start-Pick 'Display'; Send-Keys $enter; $null = Says 'Not saved yet.'; Start-Sleep -Milliseconds 500; Memory }
    "Private memory after each of eight captures: $($sizes -join ', ') MB"
    Check 'memory stops growing' (($sizes[-1] - $sizes[2]) -lt 40)

    Press $win 'Eyedropper'; Start-Pick 'Pick a colour'
    Screen 'capture-3' (Picker)
    Send-Keys $enter
    Check 'copies a colour' ((Says ' copied.') -and [Windows.Forms.Clipboard]::GetText() -match '^#[0-9A-F]{6}$')
    Screen 'capture-4' (& $win)
    Press $win 'Copy text'
    Check 'says which language it reads, or that there is none' ((Says 'Reads ' 3000) -or (Says 'no language installed' 3000))
    Screen 'capture-5' (& $win)

    Press $win 'Capture'; Start-Pick 'Area'
    if ([Display]::Change($size.Width)) {
        Check 'the picker closes when the display changes' (Gone)
        [Display]::Restore(); Start-Sleep -Seconds 1
    }
    else { 'The display could not be changed here.'; Send-Keys $esc; $null = Gone }

    if (!(Until 1000 { Find-Control (& $win) 'Area' })) { Press $win 'Open Orbit' }
    Start-Pick 'Area'
    Check 'Orbit can quit with the picker open' ((Request-Quit) -and $script:p.WaitForExit(10000) -and $script:p.ExitCode -eq 0)
    Check 'which saved nothing else' (@(Get-ChildItem "$root\saved").Count -eq 1)
    Check 'no errors were logged' (!(Test-Path "$root\data\errors.log"))
    if (Test-Path "$root\data\errors.log") { Get-Content "$root\data\errors.log" }
}
finally {
    [Display]::Restore()
    if ($script:p -and !$script:p.HasExited) { Stop-Process -Id $script:p.Id; 'Orbit had to be stopped' }
    Remove-Item $root -Recurse -Force -ErrorAction Ignore
}
"$script:Failures failed"
exit [int]($script:Failures -gt 0)
