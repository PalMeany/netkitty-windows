<#
.SYNOPSIS
  Live run of the connecting screen, minimized and never activated: a fresh vault, a host
  (-Address, user -User, no key), the host-key card, the sign-in card, Cancel. The pictures
  come from the app itself (NETKITTY_LIVE_CAPTURE), laid out at several window sizes, and
  the UIA bounds of the column go to bounds.txt so the centring can be checked in numbers.
#>
param(
    [Parameter(Mandatory = $true)] [string]$Out,
    [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe',
    [Parameter(Mandatory = $true)] [string]$Address,
    [string]$User = 'nk-live',
    [int]$IdleWaitMin = 8
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
$DataDir = Join-Path $Out 'data'
$env:NETKITTY_LIVE_CAPTURE = $Out

function Find-NkAll([string]$Id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return @((Get-NkWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}
$script:Seq = 0
<# One file command to the app (LiveMode.CaptureFolder): no UI Automation input reaches it,
   so Windows never lets it take the foreground. Waits for the answer. #>
function Send-NkCommand([string]$Command, [string]$Name) {
    $script:Seq++
    if (-not $Name) { $Name = 'cmd{0:D2}' -f $script:Seq }
    Set-Content -Path (Join-Path $Out "$Name.req") -Value $Command -Encoding ASCII
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path (Join-Path $Out "$Name.done")) { Write-NkLog "app: $Command"; return }
        $err = Join-Path $Out "$Name.error.txt"
        if (Test-Path $err) { Start-Sleep -Milliseconds 100; throw "app: $Command failed: $(Get-Content $err -Raw)" }
        Start-Sleep -Milliseconds 150
    }
    throw "app: $Command timed out"
}
function Capture([string]$Name, [string]$Size = '1264x746') { Send-NkCommand "capture $Size" $Name }
<# Bounds of the column's parts relative to the connecting screen (UIA, physical px). #>
function Bounds([string]$Label) {
    $screen = (Find-NkAll 'connectionScreen' | Select-Object -First 1)
    if (-not $screen) { Add-Content (Join-Path $Out 'bounds.txt') "${Label}: no connectionScreen"; return }
    $s = $screen.Current.BoundingRectangle
    $lines = @("== $Label screen x=$([int]$s.X) w=$([int]$s.Width) h=$([int]$s.Height) centre=$([int]($s.X + $s.Width / 2))")
    foreach ($id in 'BadgeText', 'connectionHost', 'showLogs', 'stepConnect', 'stepHostKey', 'stepSignIn', 'stepOpen', 'connectionClose', 'connectionPrompt') {
        $e = Find-NkAll $id | Select-Object -First 1
        if (-not $e) { continue }
        $r = $e.Current.BoundingRectangle
        $lines += ('{0,-18} left={1,5} right={2,5} top={3,5} bottom={4,5}' -f $id, [int]($r.Left - $s.Left), [int]($r.Right - $s.Left), [int]($r.Top - $s.Top), [int]($r.Bottom - $s.Top))
    }
    Add-Content (Join-Path $Out 'bounds.txt') ($lines -join "`r`n")
}

# Only while nobody uses the PC: no input for two minutes (the time of the last input only).
Add-Type -Namespace NkConn -Name Idle -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
[DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
public static uint Ms() { var i = new LASTINPUTINFO(); i.cbSize = 8; GetLastInputInfo(ref i); return (uint)System.Environment.TickCount - i.dwTime; }
'@
$wait = (Get-Date).AddMinutes($IdleWaitMin)
while ([NkConn.Idle]::Ms() -lt 120000) {
    if ((Get-Date) -gt $wait) { throw "the PC was in use for $IdleWaitMin min; not starting" }
    Start-Sleep -Seconds 5
}
Write-NkLog "idle $([NkConn.Idle]::Ms()) ms; starting"
Start-NetKitty -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
try {
    Wait-NkElement -Id 'createLocalVault' -TimeoutSec 40 | Out-Null
    Send-NkCommand 'vault'
    Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null
    Send-NkCommand "quick $User@$Address"
    Start-Sleep -Milliseconds 700
    Capture '00-connecting' '1264x746'
    Wait-NkElement -Id 'trustHostKey' -TimeoutSec 30 | Out-Null
    Start-Sleep -Milliseconds 900
    Bounds 'host key'
    Capture '01-host-key' '1264x746'
    Capture '02-host-key-wide' '1920x1000'
    Capture '03-host-key-narrow' '760x620'
    Get-NkTree -Path (Join-Path $Out 'tree-host-key.txt') | Out-Null

    Send-NkCommand 'invoke trustHostKey'
    Wait-NkElement -Id 'authField0' -TimeoutSec 30 | Out-Null
    Start-Sleep -Milliseconds 900
    Bounds 'sign in'
    Capture '04-sign-in' '1264x746'

    # The screen under the card: the card goes once the question is cancelled.
    Send-NkCommand 'invoke authCancel'
    Start-Sleep -Milliseconds 1500
    Bounds 'after cancel'
    Capture '05-after-cancel' '1264x746'
    Capture '06-after-cancel-narrow' '640x560'
    Get-NkTree -Path (Join-Path $Out 'tree-end.txt') | Out-Null

    # A port nobody listens on: the screen stays with the failure, the log and Start over.
    Send-NkCommand "quick $User@${Address}:1"
    Wait-NkElement -Id 'startOver' -TimeoutSec 40 | Out-Null
    Start-Sleep -Milliseconds 1200
    Bounds 'failed'
    Capture '07-failed' '1264x746'
    Capture '08-failed-wide' '1920x1000'
    Capture '09-failed-narrow' '640x560'
} finally {
    Stop-NetKitty
    Clear-NkSecrets -DataDir $DataDir
}
