# Shared by the live tests. Reads and drives windows the way a screen reader does.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Keyboard { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra); }
'@
$A = [Windows.Automation.AutomationElement]
$T = [Windows.Automation.TreeScope]
$script:Failures = 0

function Check($name, $ok) {
    if ($ok) { "PASS  $name" } else { $script:Failures++; "FAIL  $name" }
}

function Until($milliseconds, [scriptblock]$condition) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do { if (& $condition) { return $true }; Start-Sleep -Milliseconds 40 } while ($watch.ElapsedMilliseconds -lt $milliseconds)
    $false
}

function Condition($property, $value) { New-Object Windows.Automation.PropertyCondition($property, $value) }

function Find-Elements($window, $name) {
    if ($window) { try { $window.FindAll($T::Descendants, (Condition $A::NameProperty $name)) } catch { } }
}

# Tooltips share a button's name, so only accept something that can be pressed.
function Find-Control($window, $name) {
    Find-Elements $window $name | Where-Object { $_.Current.ControlType.ProgrammaticName -match 'Button|CheckBox|RadioButton' } | Select-Object -First 1
}

function Press($window, $name) {
    $null = Until 5000 { Find-Control (& $window) $name }
    $control = Find-Control (& $window) $name
    if (!$control) { throw "Missing control: $name" }
    $pattern = $null
    if ($control.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
    elseif ($control.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $pattern.Select() }
    elseif ($control.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) { $pattern.Toggle() }
    else { throw "Can't press: $name" }
}

function Is-On($control) { $control.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On' }

function Send-Keys([byte[]]$keys) {
    foreach ($key in $keys) { [Keyboard]::keybd_event($key, 0, 0, [UIntPtr]::Zero) }
    [array]::Reverse($keys)
    foreach ($key in $keys) { [Keyboard]::keybd_event($key, 0, 2, [UIntPtr]::Zero) }
}

function Focused { try { $A::FocusedElement.Current.Name } catch { } }

function Save-Screen($window, $path) {
    $r = $window.Current.BoundingRectangle
    $bitmap = New-Object Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $canvas.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bitmap.Size)
    $canvas.Dispose(); $bitmap.Save($path); $bitmap.Dispose()
}

$OrbitName = 'YQSoftwareSolutions.Orbit.Windows'
function Orbit-Window($id) { $A::RootElement.FindFirst($T::Children, (Condition $A::ProcessIdProperty $id)) }
function Orbit-Open {
    $mutex = $null
    if ([Threading.Mutex]::TryOpenExisting($OrbitName, [ref]$mutex)) { $mutex.Dispose(); $true } else { $false }
}
function Request-Quit {
    $event = $null
    if (![Threading.EventWaitHandle]::TryOpenExisting("$OrbitName.Quit", [ref]$event)) { return $false }
    $null = $event.Set(); $event.Dispose(); $true
}
