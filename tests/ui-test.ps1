<#
.SYNOPSIS
  Uses the installed CaptureX Lite the way a person would: checks the three window looks, then
  records the screen in every format and checks the saved files. Needs a desktop session and a
  sound device that is also listed as a microphone (GitHub's machines get a virtual one).
#>
param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Native {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
}
"@
[Native]::SetProcessDPIAware() | Out-Null

$Element = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$Type = [System.Windows.Automation.ControlType]
$ffmpeg = Join-Path (Split-Path $App) "ffmpeg\ffmpeg.exe"
$failures = New-Object System.Collections.Generic.List[string]

function Check([bool]$ok, [string]$what) {
    Write-Host ("{0}  {1}" -f $(if ($ok) { "PASS" } else { "FAIL" }), $what)
    if (-not $ok) { $failures.Add($what) }
}

function Where-Property($property, $value) { New-Object System.Windows.Automation.PropertyCondition $property, $value }

# Finds a window of the app by title, including dialogs that belong to another window.
function Wait-Window([string]$title, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        foreach ($w in $Element::RootElement.FindAll($Scope::Children, (Where-Property $Element::ProcessIdProperty $script:process.Id))) {
            if ($w.Current.Name -match $title) { return $w }
            foreach ($child in $w.FindAll($Scope::Children, (Where-Property $Element::ControlTypeProperty $Type::Window))) {
                if ($child.Current.Name -match $title) { return $child }
            }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
}

function Get-Control($window, [string]$id) { $window.FindFirst($Scope::Descendants, (Where-Property $Element::AutomationIdProperty $id)) }
function Invoke-Button($button) { $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Select-Option($option) { $option.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }

# How much the colour varies along the empty strip at the bottom of the window.
function Get-ColourSpread($window, [string]$name) {
    $size = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Size
    $bitmap = New-Object System.Drawing.Bitmap $size.Width, $size.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen(0, 0, 0, 0, $size)
    $graphics.Dispose()
    $bitmap.Save("$Out\$name.png")
    $box = $window.Current.BoundingRectangle
    $reds = for ($x = $box.Left + 30; $x -lt $box.Right - 30; $x += 10) { $bitmap.GetPixel($x, $box.Bottom - 14).R }
    $bitmap.Dispose()
    $reds | Measure-Object -Maximum -Minimum | ForEach-Object { $_.Maximum - $_.Minimum }
}

function Start-App([int]$look, [int]$opacity, [bool]$dark) {
    $settings = "$env:APPDATA\CaptureX\settings.json"
    New-Item -ItemType Directory -Force (Split-Path $settings) | Out-Null
    @{ Glass = $look; Opacity = $opacity; DarkTheme = $dark; GlassChosen = $true } | ConvertTo-Json | Set-Content $settings
    $script:process = Start-Process $App -PassThru
    $window = Wait-Window "^CaptureX Lite . v" 30
    if (-not $window) { throw "The CaptureX window did not open." }
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    [Native]::SetWindowPos($handle, [IntPtr]::Zero, 200, 40, 560, 640, 0x40) | Out-Null
    [Native]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep 3
    return $window
}

function Stop-App { Stop-Process $script:process -Force; $script:process.WaitForExit() }

$desktop = Start-Process powershell -PassThru -WindowStyle Minimized -ArgumentList "-NoProfile", "-File", "`"$PSScriptRoot\test-desktop.ps1`""
try {
    Start-Sleep 6

    # --- Looks: do the stripes show through the window? ---
    $looks = @(
        @{ Name = "Solid";              Look = 0; Opacity = 60;  Dark = $true;  SeeThrough = $false }
        @{ Name = "Fade";               Look = 1; Opacity = 60;  Dark = $true;  SeeThrough = $true }
        @{ Name = "Frosted";            Look = 2; Opacity = 60;  Dark = $true;  SeeThrough = $true }
        @{ Name = "Frosted, clearest";  Look = 2; Opacity = 0;   Dark = $true;  SeeThrough = $true }
        @{ Name = "Frosted, light";     Look = 2; Opacity = 60;  Dark = $false; SeeThrough = $true }
    )
    foreach ($l in $looks) {
        $window = Start-App $l.Look $l.Opacity $l.Dark
        $spread = Get-ColourSpread $window ("look " + $l.Name)
        Check (($spread -gt 40) -eq $l.SeeThrough) "$($l.Name): desktop visible = $($l.SeeThrough) (colour spread $spread)"
        if ($l.Name -eq "Frosted") {
            $keys = 0x11, 0x10, 0x30 # Ctrl, Shift, 0
            foreach ($k in $keys) { [Native]::keybd_event($k, 0, 0, [UIntPtr]::Zero) }
            Start-Sleep -Milliseconds 150
            foreach ($k in 0x30, 0x10, 0x11) { [Native]::keybd_event($k, 0, 2, [UIntPtr]::Zero) }
            Start-Sleep 1
            $spread = Get-ColourSpread $window "look after Ctrl+Shift+0"
            Check ($spread -le 40) "Ctrl+Shift+0 makes the window solid (colour spread $spread)"
        }
        Stop-App
    }

    # --- Recordings ---
    $recordings = @(
        @{ Codec = "OptH264"; Sound = "OptSystemOnly"; Pause = $false }
        @{ Codec = "OptHevc"; Sound = "OptSystemOnly"; Pause = $false }
        @{ Codec = "OptAv1";  Sound = "OptSystemOnly"; Pause = $false }
        @{ Codec = "OptH264"; Sound = "OptSystemMic";  Pause = $true }
    )
    foreach ($r in $recordings) {
        $name = "$($r.Codec) $($r.Sound)"
        Get-ChildItem $env:TEMP\CaptureX_* | Remove-Item
        $window = Start-App 2 60 $true
        Select-Option (Get-Control $window "OptScreen")
        Select-Option (Get-Control $window $r.Sound)
        Select-Option (Get-Control $window $r.Codec)
        if ($r.Sound -eq "OptSystemMic") {
            $combo = Get-Control $window "MicCombo"
            $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep 1
            Select-Option ($combo.FindFirst($Scope::Descendants, (Where-Property $Element::ControlTypeProperty $Type::ListItem)))
        }
        Invoke-Button (Get-Control $window "StartButton")

        $pill = Wait-Window "^Recording" 30
        if (-not $pill -or $pill.Current.Name -ne "Recording") {
            $text = if ($pill) { ($pill.FindAll($Scope::Descendants, (Where-Property $Element::ControlTypeProperty $Type::Text)) | ForEach-Object { $_.Current.Name }) -join " " }
            Check $false "${name}: recording started. $text"
            Stop-App
            continue
        }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $started = [DateTime]::UtcNow.Ticks
        $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $box = $pill.Current.BoundingRectangle
        $visible = -not $pill.Current.IsOffscreen -and $box.Left -ge 0 -and $box.Top -ge 0 -and $box.Right -le $screen.Width -and $box.Bottom -le $screen.Height
        Check $visible "${name}: recording pill is on the screen ($box)"
        Start-Sleep 5
        $first = (Get-Control $pill "TimerText").Current.Name
        if ($r.Pause) {
            Invoke-Button (Get-Control $pill "PauseButton"); $clock.Stop()
            Start-Sleep 4
            Invoke-Button (Get-Control $pill "PauseButton"); $clock.Start()
        }
        $before = Get-Process | Select-Object Id, ProcessName, CPU
        Start-Sleep 7
        $busy = foreach ($q in Get-Process) { $b = $before | Where-Object Id -eq $q.Id; if ($b) { [pscustomobject]@{ N = $q.ProcessName; C = [Math]::Round(($q.CPU - $b.CPU) / 7, 2) } } }
        Write-Host "      processors used: $(($busy | Sort-Object C -Descending | Select-Object -First 6 | ForEach-Object { "$($_.N) $($_.C)" }) -join ', ')"
        $second = (Get-Control $pill "TimerText").Current.Name
        Check ([TimeSpan]$second -gt [TimeSpan]$first) "${name}: pill counts ($first, then $second)"

        Invoke-Button (Get-Control $pill "StopButton")
        $length = $clock.Elapsed.TotalSeconds
        Start-Sleep -Milliseconds 100
        $text = try { (Get-Control $pill "TimerText").Current.Name } catch { "(already gone)" }
        Check ($clock.Elapsed.TotalSeconds - $length -lt 1.5 -and $text -notmatch "^\d") ("{0}: pill reacts to Stop at once (shows '{1}' after {2:n1} s)" -f $name, $text, ($clock.Elapsed.TotalSeconds - $length))
        Check ([bool](Wait-Window "Save recording" 90)) "${name}: Stop button ends the recording and offers to save it"

        $moves = Get-Content "$env:TEMP\stripes.log" | ForEach-Object { [Math]::Round(([long]$_ - $started) / 1e7, 2) } | Where-Object { $_ -gt -2 }
        Write-Host "      ${name}: colours moved and tones played at $moves"

        # What is in the file?
        $file = (Get-ChildItem $env:TEMP\CaptureX_* | Select-Object -First 1).FullName
        $ErrorActionPreference = "Continue" # ffmpeg writes its report to stderr
        $report = & $ffmpeg -hide_banner -i $file -vf "select='gt(scene,0.1)',showinfo" -af "volumedetect,silencedetect=n=-50dB:d=0.004" -f null - 2>&1 | Out-String
        & $ffmpeg -v error -y -i $file -vf "fps=1,scale=480:-1,tile=4x4" -frames:v 1 "$Out\recording $name.png" 2>&1 | Out-Host
        $ErrorActionPreference = "Stop"
        $duration = if ($report -match "Duration: ([\d:.]+)") { ([TimeSpan]$Matches[1]).TotalSeconds } else { 0 }
        $volume = if ($report -match "max_volume: ([-\d.]+)") { [double]$Matches[1] } else { -99 }
        $changes = [regex]::Matches($report, "pts_time:([\d.]+)") | ForEach-Object { [double]$_.Groups[1].Value }
        $tones = [regex]::Matches($report, "silence_end: ([\d.]+)") | ForEach-Object { [double]$_.Groups[1].Value }
        Check ([Math]::Abs($duration - $length) -lt 1.5) ("{0}: recorded {1:n1} s, file is {2:n1} s" -f $name, $length, $duration)
        Check ($volume -gt -40) "${name}: sound was recorded (loudest $volume dB)"
        # The colours move every 2 seconds, so a longer wait means the picture stood still.
        $still = 0; $last = 0
        foreach ($t in @($changes) + $duration) { $still = [Math]::Max($still, $t - $last); $last = $t }
        Check ($still -lt 3) ("{0}: picture never stands still (longest wait {1:n1} s, changes at {2})" -f $name, $still, "$changes")
        # The pauses between tones are longer than this; many short ones mean crackling sound.
        $gaps = [regex]::Matches($report, "silence_duration: ([\d.]+)") | ForEach-Object { [double]$_.Groups[1].Value }
        Check (@($gaps | Where-Object { $_ -lt 0.25 }).Count -le 2) "${name}: sound is unbroken (silences of $gaps s; tones start at $tones)"
        Stop-App
    }
}
catch {
    Write-Host "$_`n$($_.ScriptStackTrace)"
    throw
}
finally {
    Stop-Process $desktop -Force -ErrorAction SilentlyContinue
    Get-Content "$env:LOCALAPPDATA\CaptureX\logs\crash.log" -ErrorAction SilentlyContinue | Select-Object -Last 40 | Out-Host
}
if ($failures.Count) { throw "$($failures.Count) check(s) failed:`n" + ($failures -join "`n") }
