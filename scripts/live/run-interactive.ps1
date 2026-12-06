<#
.SYNOPSIS
  Runs a live driver script on the PC's interactive desktop, from an ssh session.

.DESCRIPTION
  An ssh session has no desktop: a window started there is invisible, and UI Automation and
  PrintWindow cannot reach the user's desktop from it. So this script:
    1. checks who is logged on at the console (and whether the screen is locked), and stops
       if nobody is;
    2. registers a one-shot scheduled task for that user with an Interactive logon (no
       password stored, it runs only in their existing session);
    3. runs it: powershell -File <Driver> -Out <run folder> [driver args], hidden;
    4. waits for it, prints its log, and unregisters the task.
  The driver writes everything (log.txt, tree.txt, PNGs) to C:\nk\live\out\<RunId>.
  Nothing else on the PC is changed. Windows PowerShell 5.1.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File run-interactive.ps1 -Driver C:\nk\live\scripts\smoke.ps1 -RunId smoke-1 -DriverArgs '-Exe C:\nk\main\artifacts\publish\NetKitty.exe'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$Driver,
    [string]$RunId = ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss')),
    [string]$DriverArgs = '',
    [string]$OutRoot = 'C:\nk\live\out',
    [int]$TimeoutSec = 600,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'

function Say($m) { Write-Host "[live] $m" }

# --- Who is at the console? -------------------------------------------------------------
$console = (Get-CimInstance Win32_ComputerSystem).UserName
$quser = $null
$quserExe = Join-Path $env:WINDIR 'System32\quser.exe'
if (Test-Path $quserExe) { $quser = (& $quserExe 2>$null) -join "`n" }
$locked = [bool](Get-Process LogonUI -ErrorAction SilentlyContinue)
Say "console user: $(if ($console) { $console } else { '(none)' })"
if ($quser) { Say "quser:`n$quser" }
Say "screen locked: $locked"
if (-not $console) {
    Write-Host '[live] nobody is logged on at the console; a live run needs an interactive session' -ForegroundColor Red
    exit 3
}
$me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
if ($console -ne $me) { Say "note: the console user ($console) is not this ssh user ($me)" }
if ($CheckOnly) { exit 0 }

if (-not (Test-Path $Driver)) { throw "no driver script at $Driver" }
$out = Join-Path $OutRoot $RunId
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
$log = Join-Path $out 'log.txt'
$done = Join-Path $out 'exit.txt'

# The task runs a small wrapper that keeps a transcript and records the exit code.
$wrapper = Join-Path $out 'task.ps1'
$moduleDir = Split-Path -Parent $PSCommandPath
@"
`$ErrorActionPreference = 'Stop'
`$env:NKLIVE_MODULE = '$moduleDir\NkLive.psm1'
Start-Transcript -Path '$log' -Force | Out-Null
`$code = 0
try {
    & '$Driver' -Out '$out' $DriverArgs
    if (`$LASTEXITCODE) { `$code = `$LASTEXITCODE }
} catch {
    Write-Host ('[live] driver failed: ' + `$_.Exception.Message)
    Write-Host `$_.ScriptStackTrace
    `$code = 1
} finally {
    Stop-Transcript | Out-Null
    Set-Content -Path '$done' -Value `$code -Encoding ASCII
}
"@ | Set-Content -Path $wrapper -Encoding UTF8

$taskName = "NetKitty-live-$RunId"
$action = New-ScheduledTaskAction -Execute 'powershell.exe' `
    -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$wrapper`""
$principal = New-ScheduledTaskPrincipal -UserId $console -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Seconds ($TimeoutSec + 60)) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null
try {
    Say "task $taskName registered; running"
    Start-ScheduledTask -TaskName $taskName
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while (-not (Test-Path $done) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
    if (-not (Test-Path $done)) {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        Write-Host "[live] timed out after $TimeoutSec s" -ForegroundColor Red
        $code = 124
    } else {
        $code = [int]((Get-Content $done -Raw).Trim())
    }
} finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
}
if (Test-Path $log) { Get-Content $log | Where-Object { $_ -notmatch '^\*{10,}$|^(Start|End) time|^Username|^RunAs|^Configuration|^Machine|^Host Application|^Process ID|^PS(Version|Edition|Compatible|Remoting)|^BuildVersion|^CLRVersion|^WSManStackVersion|^SerializationVersion|^Windows PowerShell transcript' } }
Say "out: $out"
Get-ChildItem $out -Filter *.png | ForEach-Object { Say "  $($_.Name) $([math]::Round($_.Length / 1KB)) KB" }
Say "exit $code"
exit $code
