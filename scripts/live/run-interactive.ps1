<#
.SYNOPSIS
  Runs a live driver on the PC's interactive desktop, from an ssh session, without any
  window appearing or taking focus there.

.DESCRIPTION
  The PC is the owner's gaming PC. An ssh session has no desktop, so the driver has to run
  in his session, and it must stay invisible there:
    1. checks who is logged on at the console (and whether the screen is locked), and stops
       if nobody is;
    2. registers a one-shot scheduled task for that user with an Interactive logon (no
       password stored; it runs only in the existing session);
    3. the task runs wscript.exe (no window) on a .vbs that starts
       `conhost.exe --headless powershell.exe ... -File task.ps1` with window style 0 and
       waits: no console window is created at all;
    4. task.ps1 records the foreground process before the driver, watches it every 100 ms
       while the driver runs, and checks it after. If the foreground ever became one of
       ours (NetKitty, powershell, conhost, wscript), the run fails with exit code 5.
       -RefuseIfFullscreen skips the driver when a fullscreen app (a game) is in front;
       by default the run goes on, minimized.
    5. waits for the task, prints its log, and unregisters it.
  The driver writes everything (log.txt, tree.txt, PNGs or *.skipped.txt) to
  C:\nk\live\out\<RunId>. -ProbeForeground runs only the guard, with no driver, to see
  what is in front. Nothing else on the PC is changed. Windows PowerShell 5.1.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File run-interactive.ps1 -Driver C:\nk\live\scripts\smoke.ps1 -RunId smoke-1 -DriverArgs '-Exe C:\nk\platform\artifacts\publish\NetKitty.exe'
#>
[CmdletBinding()]
param(
    [string]$Driver,
    [string]$RunId = ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss')),
    [string]$DriverArgs = '',
    [string]$OutRoot = 'C:\nk\live\out',
    [int]$TimeoutSec = 600,
    [switch]$CheckOnly,
    [switch]$ProbeForeground,
    [switch]$RefuseIfFullscreen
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

if (-not $ProbeForeground) {
    if (-not $Driver) { throw 'give -Driver, or -ProbeForeground' }
    if (-not (Test-Path $Driver)) { throw "no driver script at $Driver" }
}
$out = Join-Path $OutRoot $RunId
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
$log = Join-Path $out 'log.txt'
$done = Join-Path $out 'exit.txt'
$moduleDir = Split-Path -Parent $PSCommandPath
$module = Join-Path $moduleDir 'NkLive.psm1'

# What runs in the owner's session: the guard around the driver, with a transcript.
$wrapper = Join-Path $out 'task.ps1'
$runDriver = if ($ProbeForeground) { 'Start-Sleep -Seconds 2' } else { "& '$Driver' -Out '$out' $DriverArgs" }
$refuse = if ($RefuseIfFullscreen) { '$true' } else { '$false' }
@"
`$ErrorActionPreference = 'Stop'
`$env:NKLIVE_MODULE = '$module'
Start-Transcript -Path '$log' -Force | Out-Null
`$code = 0
try {
    Import-Module '$module' -Force
    `$before = Get-NkForeground
    `$beforePid = [NkLive.Guard]::ForegroundPid()
    Write-NkLog "guard: foreground before: `$before"
    if ($refuse -and `$before -match ' fullscreen$') {
        Write-NkLog 'guard: a fullscreen app is in front and -RefuseIfFullscreen is set; the driver does not run'
        `$code = 4
    } else {
        Start-NkForegroundWatch 100
        try {
            $runDriver
            if (`$LASTEXITCODE) { `$code = `$LASTEXITCODE }
        } finally {
            `$during = @(Stop-NkForegroundWatch)
        }
        `$after = Get-NkForeground
        Write-NkLog "guard: foreground during: `$(`$during -join ' | ')"
        Write-NkLog "guard: foreground after: `$after"
        `$ours = @(`$during | Where-Object {
            `$_ -match ' (NetKitty|powershell|conhost|wscript) pid (\d+)' -and [uint32]`$Matches[2] -ne `$beforePid })
        if (`$ours.Count -gt 0) {
            Write-NkLog "guard: FAIL: the foreground went to one of ours: `$(`$ours -join ' | ')"
            `$code = 5
        } elseif ([NkLive.Guard]::ForegroundPid() -ne `$beforePid) {
            Write-NkLog 'guard: the foreground changed, but never to ours (the owner switched?)'
        } else {
            Write-NkLog 'guard: OK, the foreground process is unchanged'
        }
    }
} catch {
    Write-Host ('[live] driver failed: ' + `$_.Exception.Message)
    Write-Host `$_.ScriptStackTrace
    if (`$code -eq 0) { `$code = 1 }
} finally {
    Stop-Transcript | Out-Null
    Set-Content -Path '$done' -Value `$code -Encoding ASCII
}
"@ | Set-Content -Path $wrapper -Encoding UTF8

# wscript has no window; it starts conhost --headless (no console window) hidden, and waits.
$vbs = Join-Path $out 'task.vbs'
$conhost = Join-Path $env:WINDIR 'System32\conhost.exe'
$powershell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$command = """$conhost"" --headless ""$powershell"" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""$wrapper"""
@(
    'Set shell = CreateObject("WScript.Shell")',
    ('WScript.Quit shell.Run("' + $command.Replace('"', '""') + '", 0, True)')
) | Set-Content -Path $vbs -Encoding ASCII

$taskName = "NetKitty-live-$RunId"
$action = New-ScheduledTaskAction -Execute (Join-Path $env:WINDIR 'System32\wscript.exe') `
    -Argument "//B //NoLogo `"$vbs`""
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
Get-ChildItem $out -Filter *.skipped.txt | ForEach-Object { Say "  $($_.Name) (shot skipped)" }
Say "exit $code"
exit $code
