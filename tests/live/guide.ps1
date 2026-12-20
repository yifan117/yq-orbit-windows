# Checks the first-run guide in the running app, with settings in a temporary folder.
# It types, and on a computer someone is using that could reach another app, so it only runs in GitHub Actions.
param([Parameter(Mandatory)][string]$Exe, [string]$Screens)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test uses the keyboard, so it only runs in GitHub Actions.' }
. "$PSScriptRoot\ui.ps1"
if (Orbit-Open) { 'Orbit is already open. Nothing was run.'; exit 75 }
$Exe = (Resolve-Path $Exe).Path
$root = Join-Path ([IO.Path]::GetTempPath()) "orbit-guide-$PID"
$script:p = $null
$win = { Orbit-Window $script:p.Id }

function Open-Orbit($name, $settings, [string[]]$options) {
    $script:data = Join-Path $root $name
    $null = New-Item -ItemType Directory -Force $script:data
    if ($settings) { [IO.File]::WriteAllText("$script:data\settings.json", $settings) }
    $env:ORBIT_DATA_DIR = $script:data
    $script:p = if ($options) { Start-Process $Exe $options -PassThru } else { Start-Process $Exe -PassThru }
    $null = $script:p.Handle
    if (!(Until 20000 { (& $win) -and ((Find-Control (& $win) 'Open Orbit') -or (Find-Control (& $win) 'Close Orbit')) })) { throw 'Orbit did not open' }
}
function Close-Orbit {
    $asked = Until 3000 { Request-Quit }
    $null = $script:p.WaitForExit(8000)
    $asked -and $script:p.HasExited -and $script:p.ExitCode -eq 0
}
function Saved { try { Get-Content "$script:data\settings.json" -Raw -ErrorAction Stop | ConvertFrom-Json } catch { } }
function Step($number) {
    $title = @('Welcome to Orbit', 'Open it from anywhere', 'Turn on what you want')[$number - 1]
    Until 4000 { Find-Elements (& $win) "$title, step $number of 3" }
}
function Guide-Shown { $null -ne (Find-Control (& $win) 'Skip guide') }
function Tabs-Shown { $null -ne (Find-Control (& $win) 'Music') }
function Only-Tabs { Until 4000 { (Tabs-Shown) -and !(Guide-Shown) } }
function Pill-Shown { Until 4000 { Find-Control (& $win) 'Open Orbit' } }
function Screen($name) { if ($Screens) { Start-Sleep -Milliseconds 400; Save-Screen (& $win) (Join-Path $Screens "$name.png") } }
# Never types into another app. Orbit's global shortcuts work from anywhere.
function Type-Key($key) {
    if (!(Until 1500 { try { $A::FocusedElement.Current.ProcessId -eq $script:p.Id } catch { } })) { throw 'Another app has the keyboard, so the test stopped' }
    Send-Keys $key
}
$choices = 'Remember copied text', 'Check my ChatGPT allowance', 'Check my Claude allowance', 'Estimate token costs', 'Check for updates daily'
$o = 0x11, 0x12, 0x4F; $k = 0x11, 0x12, 0x4B; $enter = 0x0D; $tab = 0x09; $space = 0x20; $esc = 0x1B

try {
    if ($Screens) { $null = New-Item -ItemType Directory -Force $Screens; $Screens = (Resolve-Path $Screens).Path }

    Open-Orbit 'new'
    Check 'a new user sees the guide' (Step 1)
    Check 'the guide replaces the tabs' (!(Tabs-Shown))
    Check 'Next has the keyboard' (Until 3000 { (Focused) -eq 'Next' })
    Screen 'guide-1'
    Type-Key $enter
    Check 'Enter goes to step 2' (Step 2)
    Check 'shortcuts have full names' ((Find-Elements (& $win) 'Open or close Orbit: Ctrl+Alt+O') -and (Find-Elements (& $win) 'Search Tools: Ctrl+Alt+K'))
    Check 'the key pictures are not read out' (!(Find-Elements (& $win) 'Ctrl'))
    Screen 'guide-2'
    Send-Keys $o; Check 'Ctrl+Alt+O closes the guide' (Pill-Shown)
    Send-Keys $o; Check 'and returns to the same step' (Step 2)
    Send-Keys $k; Check 'Ctrl+Alt+K opens Tools partway through' (Until 4000 { (Find-Control (& $win) 'Math pad') -and (Tabs-Shown) })
    Send-Keys $o; $null = Pill-Shown
    Send-Keys $o; Check 'the guide is still there afterwards' (Step 2)
    Press $win 'Next'
    Check 'step 3 opens' (Step 3)
    Screen 'guide-3'
    foreach ($name in $choices) {
        $control = Find-Control (& $win) $name
        Check "off by default, with a description: $name" ($control -and !(Is-On $control) -and $control.Current.HelpText)
    }
    $order = foreach ($i in 1..10) { Type-Key $tab; Start-Sleep -Milliseconds 90; Focused }
    "Tab order: $($order -join ' > ')"
    Check 'Tab reaches every choice and button' (!(@($choices) + 'Skip guide', 'Back' | Where-Object { $order -notcontains $_ }))
    $null = Until 4000 { if ((Focused) -eq $choices[0]) { $true } else { Type-Key $tab; Start-Sleep -Milliseconds 90; $false } }
    Type-Key $space
    Check 'Space turns on one choice and saves it' (Until 3000 { ($s = Saved) -and $s.ClipboardHistory })
    $s = Saved
    Check 'the other choices stay off' ($s -and !$s.CheckChatGPT -and !$s.CheckClaude -and !$s.LocalUsageHistory -and !$s.CheckForUpdates)
    Press $win 'Check for updates daily'
    Check 'daily update checks can be turned on' (Until 3000 { ($s = Saved) -and $s.CheckForUpdates })
    Check 'without installing updates by itself' (!(Saved).InstallUpdatesOnQuit)
    Press $win 'Check for updates daily'
    Check 'and off again' (Until 3000 { ($s = Saved) -and !$s.CheckForUpdates })
    Press $win 'Back'; Check 'Back returns to step 2' (Step 2)
    Press $win 'Next'; $null = Step 3
    Check 'a choice is remembered' (Is-On (Find-Control (& $win) $choices[0]))
    Press $win 'Done'
    Check 'Done opens Orbit with its tabs' (Only-Tabs)
    Check 'the keyboard moves to the open tab' (Until 3000 { (Focused) -eq 'Tools' })
    Check 'the guide is marked as done' (Until 3000 { ($s = Saved) -and $s.ShowGuide -eq $false })
    Press $win 'Settings'; Press $win 'Show guide'
    Check 'Settings can show it again' (Step 1)
    Press $win 'Skip guide'; $null = Only-Tabs
    Check 'quits when setup asks' (Close-Orbit)
    Open-Orbit 'new'
    Check 'the guide does not come back' (Only-Tabs)
    $null = Close-Orbit

    Open-Orbit 'escape'; $null = Step 1; $null = Until 3000 { (Focused) -eq 'Next' }
    Type-Key $esc
    Check 'Esc skips the guide and closes Orbit' ((Pill-Shown) -and (Until 3000 { ($s = Saved) -and $s.ShowGuide -eq $false }))
    Press $win 'Open Orbit'; Check 'opening again shows the tabs' (Only-Tabs)
    $s = Saved
    Check 'skipping turns nothing on' ($s -and !$s.ClipboardHistory -and !$s.CheckChatGPT -and !$s.CheckClaude -and !$s.LocalUsageHistory -and !$s.CheckForUpdates)
    $null = Close-Orbit

    Open-Orbit 'partway'; $null = Step 1; Press $win 'Next'; $null = Step 2
    Check 'quits partway through' (Close-Orbit)
    Open-Orbit 'partway'
    Check 'the guide returns after quitting partway' (Step 1)
    $null = Close-Orbit

    Open-Orbit 'background' $null '--background'
    Check 'starting at sign-in stays out of the way' ((Pill-Shown) -and !(Guide-Shown))
    Press $win 'Open Orbit'; Check 'the guide waits for the first opening' (Step 1)
    $null = Close-Orbit

    Open-Orbit 'beta' '{ "FocusMinutes": 37, "Highlight": "Mint" }'
    Check 'someone with settings from the first beta is not interrupted' (Only-Tabs)
    $null = Close-Orbit
    $s = Saved
    Check 'and keeps their settings' ($s.FocusMinutes -eq 37 -and $s.Highlight -eq 'Mint')

    Open-Orbit 'damaged' '{ "FocusMinutes": '
    Check 'damaged settings do not bring up the guide' (Only-Tabs)
    $null = Close-Orbit
    Check 'no errors were logged' (!(Get-ChildItem $root -Recurse -Filter errors.log))
}
finally {
    if ($script:p -and !$script:p.HasExited) { if (!(Close-Orbit)) { Stop-Process -Id $script:p.Id; 'Orbit had to be stopped' } }
    Remove-Item $root -Recurse -Force -ErrorAction Ignore
}
"$script:Failures failed"
exit [int]($script:Failures -gt 0)
