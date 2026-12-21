# Installs, updates, repairs and removes Orbit for real, so it only runs on a throwaway GitHub Actions computer.
#   setup.ps1 -Setup NEW.exe -OldSetup OLDER.exe -Portable FOLDER [-Screens FOLDER]
# -Basic is the short version, which this script runs again as a standard user with an awkward name.
param([string]$Setup, [string]$OldSetup, [string]$Portable, [string]$Screens, [switch]$Basic)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This changes the computer it runs on. Run it in GitHub Actions.' }
. "$PSScriptRoot\ui.ps1"

$local = [Environment]::GetFolderPath('LocalApplicationData')
$roaming = [Environment]::GetFolderPath('ApplicationData')
if ($Basic) {
    # Windows starts a second user's program with the first user's variables.
    $env:USERPROFILE = [Environment]::GetFolderPath('UserProfile'); $env:LOCALAPPDATA = $local; $env:APPDATA = $roaming
    $env:TEMP = $env:TMP = "$local\Temp"; $null = New-Item -ItemType Directory -Force $env:TEMP
}
$app = "$local\Programs\Orbit"; $exe = "$app\Orbit.exe"
$data = "$roaming\YQ Software Solutions\Orbit"; $settings = "$data\settings.json"
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Orbit.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Orbit.lnk'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstall = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${OrbitName}_is1"
$marker = 'HKCU:\Software\YQ Software Solutions\Orbit'
$quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
$startup = "`"$exe`" --background"
$foreign = '"C:\Elsewhere\Orbit\Orbit.exe" --background'

function Value($path, $name) { try { (Get-ItemProperty -LiteralPath $path -ErrorAction Stop).$name } catch { } }
function Version($path) { if (Test-Path $path) { "$((Get-Item $path).VersionInfo.ProductVersion)".Split('+')[0].Trim() } }
# Start-Process -Wait would also wait for the Orbit that setup opens.
function Run-Quietly($file, [string[]]$options) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process $file $options -PassThru; $null = $process.Handle
    if (!$process.WaitForExit(180000)) { Stop-Process -Id $process.Id; throw "Timed out: $file" }
    $script:Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1)
    $process.ExitCode
}
function Remove-Orbit([string[]]$options) {
    $null = Run-Quietly "$app\unins000.exe" ($quiet + @($options | Where-Object { $_ }))
    # It finishes from a copy of itself in the temporary folder.
    Until 30000 { !(Test-Path $uninstall) -and !(Test-Path "$app\unins000.exe") -and !(Get-CimInstance Win32_Process -Filter "CommandLine LIKE '%SECONDPHASE%' AND Name <> 'powershell.exe'") }
}
function Running { @(Get-CimInstance Win32_Process -Filter "Name='Orbit.exe'") }
function Start-Orbit($path) {
    $process = Start-Process $path '--background' -PassThru; $null = $process.Handle
    if (!(Until 30000 { Find-Control (Orbit-Window $process.Id) 'Open Orbit' })) { throw "Orbit did not open: $path" }
    $process
}
function Reopened {
    Until 30000 { $r = @(Running); $r.Count -eq 1 -and $r[0].CommandLine -match '--background' -and $r[0].ExecutablePath -eq $exe -and (Find-Control (Orbit-Window ([int]$r[0].ProcessId)) 'Open Orbit') }
}
# Says why, because a failure here could be Orbit not starting, crashing, or hiding from a full-screen app.
function Explain-Orbit {
    $all = @(Running)
    "      Orbit programs: $($all.Count), name taken: $(Orbit-Open)"
    foreach ($r in $all) {
        $window = Orbit-Window ([int]$r.ProcessId)
        $names = if ($window) { @($window.FindAll($T::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }) -join ', ' }
        "      $($r.ProcessId) started $($r.CreationDate), command: $($r.CommandLine), window: $([bool]$window), contents: $names"
    }
    $state = 0; $null = [Shell]::SHQueryUserNotificationState([ref]$state); "      full-screen state: $state"
    Get-ChildItem "$local\YQ Software Solutions", (Split-Path $data) -Recurse -Filter errors.log -ErrorAction Ignore | ForEach-Object { Get-Content $_.FullName -Tail 20 }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-2) } -ErrorAction Ignore |
        Where-Object { $_.Message -match 'Orbit' } | Select-Object -First 3 | ForEach-Object { "      $($_.ProviderName): $($_.Message)" }
}
Add-Type 'using System.Runtime.InteropServices; public static class Shell { [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state); }'
function Stop-Orbit {
    $null = Until 5000 { Request-Quit }
    if (!(Until 10000 { !(Running) })) { throw 'Orbit did not quit' }
}
function Listing($path) { if (Test-Path -LiteralPath $path) { Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction Ignore | ForEach-Object FullName } }
# Everything setup could touch, including places it must not.
function State {
    "run: $(((Get-Item $run -ErrorAction Ignore).Property | Sort-Object | ForEach-Object { "$_=$(Value $run $_)" }) -join ';')"
    Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction Ignore | ForEach-Object Name
    Get-ChildItem 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' | ForEach-Object Name
    # The computer's own Firefox adds its key partway through.
    Get-ChildItem 'HKCU:\Software' | ForEach-Object Name | Where-Object { $_ -notmatch 'Mozilla$' }
    Get-ChildItem $env:ProgramFiles, ${env:ProgramFiles(x86)} | ForEach-Object FullName
    Listing "$local\Programs"; Listing "$local\YQ Software Solutions"; Listing "$roaming\YQ Software Solutions"
    Listing (Split-Path $menu); Listing (Split-Path $desktop)
}
function Same($before) {
    $changes = Compare-Object @($before) @(State)
    if ($changes) { $changes | Out-String | Write-Host }
    !$changes
}

$newVersion = Version $Setup
$oldVersion = Version $OldSetup
"Testing $oldVersion > $newVersion as $([Environment]::UserName)"
if (Test-Path $data) { throw 'This is not a clean computer' }
$before = @(State)

if ($Basic) {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Check 'this user is not an administrator' (!$admin)
    Check 'installs' ((Run-Quietly $OldSetup ($quiet + '/TASKS="startup,desktopicon"')) -eq 0 -and (Version $exe) -eq $oldVersion)
    Check "the startup entry is quoted: $(Value $run 'Orbit')" ((Value $run 'Orbit') -eq $startup)
    Start-Process $menu
    Check 'the Start menu shortcut opens Orbit' (Until 30000 { Request-Quit })
    $null = Until 10000 { !(Running) }
    $orbit = Start-Orbit $exe
    Check 'updates silently while open' ((Run-Quietly $Setup ($quiet + '/RELAUNCH')) -eq 0 -and (Version $exe) -eq $newVersion)
    Check 'the old Orbit quit by itself' ($orbit.HasExited -and $orbit.ExitCode -eq 0)
    $opened = Reopened
    Check 'and the new one opened' $opened
    if (!$opened) { Explain-Orbit }
    # Once it didn't, so repeat the whole update. Orbit unpacks part of .NET the first time a version opens, so clear that too.
    $missed = 0
    foreach ($try in 1..8) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try {
            if (!(Remove-Orbit)) { throw 'Orbit was not removed' }
            Remove-Item "$env:TEMP\.net" -Recurse -ErrorAction Ignore
            if ((Run-Quietly $OldSetup $quiet) -ne 0) { throw 'The older Orbit was not installed' }
            $orbit = Start-Orbit $exe
            $code = Run-Quietly $Setup ($quiet + '/RELAUNCH')
            if ($code -ne 0 -or (Version $exe) -ne $newVersion) { throw "The update failed (exit $code)" }
            if (!(Reopened)) { throw 'Orbit did not open again' }
        }
        catch { $missed++; "      try $try, $([int]$watch.Elapsed.TotalSeconds) s: $_"; Explain-Orbit }
    }
    Check "and opens again after each of 8 more updates ($missed missed)" ($missed -eq 0)
    Check 'uninstalls while open' ((Remove-Orbit '/REMOVESETTINGS') -and !(Running))
    Check 'leaves this user as it was' (Same $before)
    "$script:Failures failed"
    exit [int]($script:Failures -gt 0)
}

'--- Install'
Check 'installs silently' ((Run-Quietly $OldSetup $quiet) -eq 0)
"install time: $script:Seconds s"
Check 'the program, licence and notices are there' (!('Orbit.exe', 'LICENSE.txt', 'NOTICE.md', 'DOTNET-LICENSE.txt', 'DOTNET-NOTICES.txt' | Where-Object { !(Test-Path "$app\$_") }))
Check 'the right version' ((Version $exe) -eq $oldVersion)
Check 'the Start menu shortcut opens it' ((New-Object -ComObject WScript.Shell).CreateShortcut($menu).TargetPath -eq $exe)
Check 'Installed apps lists it' ((Value $uninstall 'DisplayName') -eq 'Orbit' -and (Value $uninstall 'DisplayVersion') -eq $oldVersion -and (Value $uninstall 'Publisher') -eq 'YQ Software Solutions')
Check 'it is marked as installed' ((Value $marker 'InstallDir') -eq $app)
Check 'no desktop shortcut or startup entry by default' (!(Test-Path $desktop) -and !(Value $run 'Orbit'))
Check 'Orbit was not opened' (!(Running))

'--- Update'
$null = New-Item -Force -ItemType Directory $data
[IO.File]::WriteAllText($settings, '{ "FocusMinutes": 37, "Highlight": "Mint", "PillX": 400, "PillY": 200, "Floating": true }')
$orbit = Start-Orbit $exe
Check 'updates silently while open' ((Run-Quietly $Setup ($quiet + '/RELAUNCH')) -eq 0 -and (Version $exe) -eq $newVersion)
"update time, including closing Orbit: $script:Seconds s"
Check 'the old Orbit quit by itself' ($orbit.HasExited -and $orbit.ExitCode -eq 0)
Check 'the new Orbit opened in the background' (Reopened)
$s = Get-Content $settings -Raw | ConvertFrom-Json
Check 'settings were kept' ($s.FocusMinutes -eq 37 -and $s.Highlight -eq 'Mint' -and $s.PillX -eq 400 -and $s.Floating)
Check 'an existing user is not shown the guide' ($s.ShowGuide -eq $false)
Check 'Installed apps has one entry with the new version' ((Value $uninstall 'DisplayVersion') -eq $newVersion -and @(Get-ChildItem (Split-Path $uninstall) | Where-Object Name -match 'Orbit').Count -eq 1)
Check 'updating added no extras' (!(Test-Path $desktop) -and !(Value $run 'Orbit'))
Check 'reopens an open Orbit without being told to' ((Run-Quietly $Setup $quiet) -eq 0 -and (Reopened))
Stop-Orbit
Check 'does not open a closed Orbit' ((Run-Quietly $Setup $quiet) -eq 0 -and !(Running))
Check 'opens it when told to' ((Run-Quietly $Setup ($quiet + '/RELAUNCH')) -eq 0 -and (Reopened))
Stop-Orbit

'--- Repair'
Remove-Item "$app\LICENSE.txt", $menu; [IO.File]::WriteAllText($exe, 'damaged')
Check 'running setup again repairs the program' ((Run-Quietly $Setup $quiet) -eq 0 -and (Version $exe) -eq $newVersion -and (Test-Path "$app\LICENSE.txt") -and (Test-Path $menu))

'--- Older versions'
# The last entry says whether this build, as a beta, should refuse to replace that version.
$core = $newVersion.Split('-')[0]
$cases = @(@($core, 1), @("$core-beta.10", 1), @("$core-rc.1", 1), @('99.0.0-beta.1', 1), @("$core-alpha.9", 0), @('0.0.9-beta.20', 0), @($newVersion, 0))
if ($newVersion -notmatch '-beta\.\d$') { throw 'Update these cases for a version that is not an early beta' }
foreach ($case in $cases) {
    Set-ItemProperty $uninstall DisplayVersion $case[0]
    $code = Run-Quietly $Setup $quiet
    Check "over $($case[0]), $newVersion is $(if ($case[1]) { 'refused' } else { 'installed' })" ($code -eq $case[1])
    if ($case[1]) { Check '  and nothing changed' ((Value $uninstall 'DisplayVersion') -eq $case[0]) }
}
Set-ItemProperty $uninstall DisplayVersion $newVersion
Check 'a real older build is refused' ((Run-Quietly $OldSetup $quiet) -ne 0 -and (Version $exe) -eq $newVersion)

'--- Failures'
$null = Remove-Orbit; $null = Run-Quietly $OldSetup $quiet
$orbit = Start-Orbit $exe
$lock = [IO.File]::Open("$app\NOTICE.md", 'Open', 'Read', 'None')
try { $code = Run-Quietly $Setup ($quiet + '/RELAUNCH') } finally { $lock.Dispose() }
Check "a locked file stops the update (exit $code)" ($code -ne 0)
Check 'the old program is intact' ((Version $exe) -eq $oldVersion)
Check 'and it was opened again' (Reopened)
Stop-Orbit
# The first beta has no quit request, so a program holding only Orbit's name stands in for it.
$beta = Start-Process powershell "-NoProfile -Command `$m = New-Object Threading.Mutex(`$true, '$OrbitName'); Start-Sleep 120" -PassThru -WindowStyle Hidden
$null = Until 20000 { Orbit-Open }
$code = Run-Quietly $Setup $quiet
Check "gives up when Orbit can't be closed (exit $code, $script:Seconds s)" ($code -ne 0 -and (Version $exe) -eq $oldVersion -and !$beta.HasExited)
Stop-Process -Id $beta.Id; $null = Until 5000 { !(Orbit-Open) }
$null = Run-Quietly $Setup $quiet; $null = Remove-Orbit; $null = Run-Quietly $OldSetup $quiet
# Orbit starts "install when I quit" as its last step, so its file is in use but its name is already free.
$busy = Start-Process powershell "-NoProfile -Command `$f = [IO.File]::Open('$exe', 'Open', 'Read', 'Read'); Start-Sleep 5" -PassThru -WindowStyle Hidden
$null = Until 10000 { try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'ReadWrite').Dispose(); $false } catch { $true } }
Check 'waits for an Orbit that is still quitting' ((Run-Quietly $Setup $quiet) -eq 0 -and (Version $exe) -eq $newVersion -and $script:Seconds -gt 3)
Check 'and does not bring it back' (!(Until 2000 { Running }))


'--- Two at once'
$turn = "$OrbitName.Setup"
function Turn-Taken { $mutex = $null; if ([Threading.Mutex]::TryOpenExisting($turn, [ref]$mutex)) { $mutex.Dispose(); $true } else { $false } }
# Takes setup's turn until the returned program is stopped.
function Take-Turn {
    $holder = Start-Process powershell "-NoProfile -Command `$m = New-Object Threading.Mutex(`$true, '$turn'); Start-Sleep 120" -PassThru -WindowStyle Hidden
    if (!(Until 20000 { Turn-Taken })) { throw 'The turn was not taken' }
    $holder
}
$first = Start-Process $Setup $quiet -PassThru; $null = $first.Handle
Check 'setup takes a turn' (Until 30000 { Turn-Taken })
$removed = Remove-Orbit
$null = $first.WaitForExit(60000)
Check "uninstalling during an update removes everything (update exit $($first.ExitCode))" ($removed -and !(Test-Path $app) -and !(Test-Path $menu) -and !(Test-Path $marker))
$null = Run-Quietly $Setup $quiet
$holder = Take-Turn
$update = Start-Process $Setup ($quiet + '/RELAUNCH') -PassThru; $null = $update.Handle
Start-Sleep 6
Check 'an update waits for its turn' (!$update.HasExited)
Rename-Item $uninstall "${OrbitName}_test"
Stop-Process -Id $holder.Id
$null = $update.WaitForExit(60000)
Rename-Item (Join-Path (Split-Path $uninstall) "${OrbitName}_test") (Split-Path $uninstall -Leaf)
Check "an update does not bring back an Orbit removed while it waited (exit $($update.ExitCode))" ($update.ExitCode -eq 7)
$null = Until 5000 { Running }; if (Running) { Stop-Orbit }
$holder = Take-Turn
$code = Run-Quietly $Setup ($quiet + '/RELAUNCH')
Check "an update that never gets a turn changes nothing (exit $code, $script:Seconds s)" ($code -eq 7 -and !(Until 2000 { Running }))
Stop-Process -Id $holder.Id; $null = Until 5000 { !(Turn-Taken) }
Check 'and works afterwards' ((Run-Quietly $Setup $quiet) -eq 0 -and (Version $exe) -eq $newVersion)
if (!(Test-Path $run)) { $null = New-Item $run }
Set-ItemProperty $run Orbit $startup
$busy = Start-Process powershell "-NoProfile -Command `$f = [IO.File]::Open('$exe', 'Open', 'Read', 'Read'); Start-Sleep 60" -PassThru -WindowStyle Hidden
$null = Until 10000 { try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'ReadWrite').Dispose(); $false } catch { $true } }
$code = Run-Quietly "$app\unins000.exe" ($quiet + '/REMOVESETTINGS')
$null = Until 10000 { !(Get-CimInstance Win32_Process -Filter "CommandLine LIKE '%SECONDPHASE%' AND Name <> 'powershell.exe'") }
Check "uninstalling gives up if Orbit stays open (exit $code)" ($code -ne 0)
Check 'and removes nothing' ((Version $exe) -eq $newVersion -and (Test-Path $uninstall) -and (Test-Path $menu) -and (Value $run 'Orbit') -eq $startup -and (Test-Path $settings))
Stop-Process -Id $busy.Id; Remove-ItemProperty $run Orbit

'--- Another copy of Orbit'
if (!(Test-Path $run)) { $null = New-Item $run }
Set-ItemProperty $run Orbit $foreign
$copy = Start-Orbit (Join-Path $Portable 'Orbit.exe')
Check 'uninstalling leaves a running portable copy open' ((Remove-Orbit) -and !$copy.HasExited)
Check 'its startup entry is kept' ((Value $run 'Orbit') -eq $foreign)
Check 'its settings are kept' ((Get-Content $settings -Raw | ConvertFrom-Json).FocusMinutes -eq 37)
Check 'installing closes a running portable copy, then opens the installed one' ((Run-Quietly $Setup ($quiet + '/RELAUNCH')) -eq 0 -and $copy.HasExited -and $copy.ExitCode -eq 0 -and (Reopened))
Check 'and leaves its startup entry alone' ((Value $run 'Orbit') -eq $foreign)
Stop-Orbit; $null = Remove-Orbit
$copy = Start-Orbit (Join-Path $Portable 'Orbit.exe')
Check 'the portable copy still runs' (!$copy.HasExited)
Stop-Orbit
Check 'choosing startup takes the entry over' ((Run-Quietly $Setup ($quiet + '/TASKS="startup,desktopicon"')) -eq 0 -and (Value $run 'Orbit') -eq $startup -and (Test-Path $desktop))
Remove-ItemProperty $run Orbit; Remove-Item $desktop
Check 'an update does not bring back extras the person removed' ((Run-Quietly $Setup $quiet) -eq 0 -and !(Value $run 'Orbit') -and !(Test-Path $desktop))
Set-ItemProperty $run Orbit $startup

'--- Uninstall'
[IO.File]::WriteAllText("$app\my notes.txt", 'mine')
$orbit = Start-Orbit $exe
Check 'uninstalls while open' (Remove-Orbit)
Check 'Orbit quit by itself' ($orbit.HasExited -and $orbit.ExitCode -eq 0)
Check "a file setup didn't add is kept" ((@(Listing $app) -join '|') -eq "$app\my notes.txt")
Check 'the shortcuts and its startup entry are gone' (!(Test-Path $menu) -and !(Test-Path $desktop) -and !(Value $run 'Orbit'))
Check 'the installed mark is gone' (!(Test-Path $marker))
Check 'settings are kept by default' ((Get-Content $settings -Raw | ConvertFrom-Json).FocusMinutes -eq 37)
Remove-Item $app -Recurse
$null = Run-Quietly $Setup $quiet
[IO.File]::WriteAllText("$data\my notes.txt", 'mine')
foreach ($name in 'settings.json.tmp', 'settings.damaged.json', 'settings.damaged-2.json', 'settings.damaged-3.json', 'settings.damaged-4.json', 'settings.damaged-5.json', 'note.txt', 'note.txt.tmp', 'note.txt.new', 'note.kept.txt', 'note.kept-2.txt', 'note.kept-3.txt', 'note.kept-4.txt', 'note.kept-5.txt', 'updates.json', 'updates.json.tmp', 'errors.log') { [IO.File]::WriteAllText("$data\$name", '') }
$updates = "$local\YQ Software Solutions\Orbit\Updates"
$download = "$updates\$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory $download, "$updates\mine"
[IO.File]::WriteAllText("$download\orbit-windows-setup.exe", ''); [IO.File]::WriteAllText("$updates\mine\orbit-windows-setup.exe", 'mine')
Check 'uninstalls with settings' (Remove-Orbit '/REMOVESETTINGS')
"left in the settings folder: $(@(Listing $data) -join ' | ')"
Check "removing settings keeps a file Orbit didn't write" ((@(Listing $data) -join '|') -eq "$data\my notes.txt")
Check 'downloaded updates are removed, and nothing else beside them' ((@(Listing $updates) -join '|') -eq "$updates\mine|$updates\mine\orbit-windows-setup.exe")
Remove-Item (Split-Path $data), "$local\YQ Software Solutions" -Recurse
# Someone moved Orbit's folders to another place and left links behind.
$null = Run-Quietly $Setup $quiet
$moved = Join-Path $env:TEMP 'orbit-moved'
$download = "local\Orbit\Updates\$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory -Force "$moved\$download", "$moved\roaming", (Split-Path $data)
foreach ($file in "$download\orbit-windows-setup.exe", 'roaming\settings.json', 'roaming\my notes.txt') { [IO.File]::WriteAllText("$moved\$file", 'mine') }
$null = New-Item -ItemType Junction "$local\YQ Software Solutions" -Target "$moved\local"
$null = New-Item -ItemType Junction $data -Target "$moved\roaming"
Check 'uninstalls with linked folders' (Remove-Orbit '/REMOVESETTINGS')
Check 'both links are kept' ((Get-Item "$local\YQ Software Solutions").LinkType -eq 'Junction' -and (Get-Item $data).LinkType -eq 'Junction')
Check 'nothing is deleted through the downloads link, or beside the settings' ((Test-Path "$moved\$download\orbit-windows-setup.exe") -and (Test-Path "$moved\roaming\my notes.txt"))
[IO.Directory]::Delete("$local\YQ Software Solutions"); [IO.Directory]::Delete($data)
Remove-Item (Split-Path $data), $moved -Recurse
Check 'the computer is as it was' (Same $before)

'--- A standard user with an awkward name'
$name = "Zo$([char]0xEB) O'Neil & Co"
$shared = 'C:\OrbitTest'; $null = New-Item -ItemType Directory -Force "$shared\live", "$shared\log"
Copy-Item $Setup "$shared\new.exe"; Copy-Item $OldSetup "$shared\old.exe"; Copy-Item "$PSScriptRoot\*.ps1" "$shared\live"
$null = icacls "$shared\log" /grant '*S-1-5-32-545:(OI)(CI)M'
$password = ConvertTo-SecureString ('Aa1!' + [guid]::NewGuid().ToString('N')) -AsPlainText -Force
$null = New-LocalUser $name -Password $password
Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name
$second = Start-Process "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -Credential (New-Object PSCredential($name, $password)) -LoadUserProfile -WorkingDirectory $shared -PassThru -ArgumentList `
    "-NoProfile -ExecutionPolicy Bypass -Command `"`$env:GITHUB_ACTIONS = 'true'; & '$shared\live\setup.ps1' -Basic -Setup '$shared\new.exe' -OldSetup '$shared\old.exe' *> '$shared\log\log.txt'; exit `$LASTEXITCODE`""
$null = $second.Handle
$finished = $second.WaitForExit(600000)
Get-Content "$shared\log\log.txt" -ErrorAction Ignore | ForEach-Object { "    $_" }
Check "works for $name" ($finished -and $second.ExitCode -eq 0)
Check 'this user is as it was' (Same $before)

'--- The wizard'
if ($Screens) { $null = New-Item -ItemType Directory -Force $Screens; $Screens = (Resolve-Path $Screens).Path }
$wizard = { $A::RootElement.FindFirst($T::Children, (Condition $A::NameProperty 'Orbit Setup')) }
$removal = { $A::RootElement.FindFirst($T::Children, (Condition $A::NameProperty 'Orbit Uninstall')) }
function Shot($window, $name) { if ($Screens) { Start-Sleep -Milliseconds 500; Save-Screen (& $window) (Join-Path $Screens "$name.png") } }
# The list of extras speaks to screen readers through the older accessibility interface.
Add-Type -ReferencedAssemblies Accessibility @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using Accessibility;
public static class ListReader {
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, uint part, ref Guid type, [MarshalAs(UnmanagedType.Interface)] out IAccessible found);
    public static string[] Read(IntPtr window) {
        var type = typeof(IAccessible).GUID; IAccessible list; var items = new List<string>();
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(window, 0xFFFFFFFC, ref type, out list));
        for (var i = 1; i <= list.accChildCount; i++) items.Add(list.get_accName(i) + ": " + (((int)list.get_accState(i) & 0x10) != 0 ? "on" : "off"));
        return items.ToArray();
    }
}
'@
# Setup's buttons don't offer screen reader actions on every version of Windows, so send them a click.
function Find-Button($window, $name) { Find-Elements $window $name | Where-Object { $_.Current.NativeWindowHandle -and $_.Current.ClassName -match 'Button' } | Select-Object -First 1 }
function Push($window, $name) {
    if (!(Until 10000 { Find-Button (& $window) $name })) { Texts $window; throw "Missing button: $name" }
    [Keyboard]::PostMessage([IntPtr](Find-Button (& $window) $name).Current.NativeWindowHandle, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
}
function Texts($window) {
    try { (& $window).FindAll($T::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { "$($_.Current.ControlType.ProgrammaticName) $($_.Current.ClassName): $($_.Current.Name)" } } catch { }
}
$process = Start-Process $Setup -PassThru; $null = $process.Handle
Check 'the wizard opens' (Until 30000 { Find-Button (& $wizard) 'Next' })
Shot $wizard 'setup-1-welcome'
Check 'it says what it installs' ((Texts $wizard) -match 'administrator rights')
Push $wizard 'Next'
$null = Until 5000 { (Texts $wizard) -match 'desktop shortcut' }
Shot $wizard 'setup-2-extras'
Texts $wizard
$list = (& $wizard).FindFirst($T::Descendants, (Condition $A::ClassNameProperty 'TNewCheckListBox'))
$extras = [ListReader]::Read([IntPtr]$list.Current.NativeWindowHandle)
$extras
Check 'a screen reader sees two extras, both off' (($extras -join '|') -eq 'Open Orbit when I sign in to Windows: off|Add a desktop shortcut: off')
Push $wizard 'Next'; $null = Until 5000 { Find-Button (& $wizard) 'Install' }
Shot $wizard 'setup-3-ready'
Push $wizard 'Install'
Check 'it finishes' (Until 120000 { Find-Button (& $wizard) 'Finish' })
Shot $wizard 'setup-4-finished'
Push $wizard 'Finish'
Check 'it exits cleanly' ($process.WaitForExit(20000) -and $process.ExitCode -eq 0)
Check 'Orbit opens on the guide' (Until 30000 { $r = @(Running); $r -and (Find-Control (Orbit-Window ([int]$r[0].ProcessId)) 'Skip guide') })
Check 'nothing extra was added' (!(Test-Path $desktop) -and !(Value $run 'Orbit'))
Start-Process "$app\unins000.exe"
$null = Until 20000 { Find-Button (& $removal) 'Yes' }; Shot $removal 'uninstall-1-confirm'; Push $removal 'Yes'
# The question appears in front of the progress window, so look through every window.
$asks = { $A::RootElement.FindAll($T::Children, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -match 'Orbit' -and (Find-Button $_ 'No') } | Select-Object -First 1 }
$null = Until 20000 { (Texts $asks) -match 'settings too' }
Check 'it asks about settings' ((Texts $asks) -match 'settings too')
Shot $asks 'uninstall-2-settings'
Push $asks 'No'
$done = { $A::RootElement.FindAll($T::Children, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -match 'Orbit' -and (Find-Button $_ 'OK') } | Select-Object -First 1 }
$null = Until 60000 { & $done }; Push $done 'OK'
Check 'it uninstalls' ((Until 20000 { !(Test-Path $uninstall) -and !(Test-Path $app) }) -and !(Running))
Check 'choosing No keeps settings' (Test-Path $settings)
Remove-Item (Split-Path $data) -Recurse


'--- An uninstaller left open'
$null = Run-Quietly $OldSetup ($quiet + '/TASKS=desktopicon')
$orbit = Start-Orbit $exe
$open = Start-Process "$app\unins000.exe" -PassThru; $null = $open.Handle
Check 'the uninstaller asks first' (Until 20000 { Find-Button (& $removal) 'No' })
$code = Run-Quietly $Setup $quiet
Check "setup stops while that question is open (exit $code)" ($code -eq 7 -and (Version $exe) -eq $oldVersion)
Check 'without closing Orbit or adding a second uninstaller' (!$orbit.HasExited -and !(Test-Path "$app\unins001.*"))
Push $removal 'No'
Check 'answering No closes the uninstaller' ($open.WaitForExit(20000))
Check 'then the update works' ((Run-Quietly $Setup $quiet) -eq 0 -and (Version $exe) -eq $newVersion -and (Reopened) -and !(Test-Path "$app\unins001.*"))
# This time it opens while setup is waiting for Orbit, whose program file is still in use.
Stop-Orbit
$busy = Start-Process powershell "-NoProfile -Command `$f = [IO.File]::Open('$exe', 'Open', 'Read', 'Read'); Start-Sleep 10" -PassThru -WindowStyle Hidden
$null = Until 10000 { try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'ReadWrite').Dispose(); $false } catch { $true } }
$update = Start-Process $Setup $quiet -PassThru; $null = $update.Handle
$null = Until 30000 { Turn-Taken }; Start-Sleep 1
$open = Start-Process "$app\unins000.exe" -PassThru; $null = $open.Handle
$null = Until 20000 { Find-Button (& $removal) 'No' }
Check 'setup notices an uninstaller opened while it waits for Orbit' ($update.WaitForExit(60000) -and $update.ExitCode -eq 7 -and !(Test-Path "$app\unins001.*"))
Push $removal 'No'; $null = $open.WaitForExit(20000)
Check 'uninstalling afterwards leaves nothing' ((Remove-Orbit '/REMOVESETTINGS') -and !(Test-Path $app) -and !(Test-Path $desktop) -and (Same $before))

"$script:Failures failed"
exit [int]($script:Failures -gt 0)
