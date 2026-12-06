<# Normal-mode probe: which of our own actions registers as input (GetLastInputInfo)? #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
function Idle([string]$What) { Write-NkLog ("idle {0,7} ms  {1}" -f [NkLive.Normal]::IdleMs(), $What) }
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
    Idle 'right after the start (launch + foreground request)'
    Start-Sleep 3; Idle '3 s later, nothing done'
    Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null; Idle 'after a UIA FindFirst'
    Start-Sleep 2; Idle '2 s later'
    $w = Get-NkWindow; $null = $w.Current.BoundingRectangle; Idle 'after reading a UIA property'
    Start-Sleep 2
    Save-NkWindowPng -Path (Join-Path $Out 'p1.png') | Out-Null; Idle 'after PrintWindow'
    Start-Sleep 2
    Invoke-NkElement -Id 'createLocalVault'; Idle 'right after UIA Invoke (create vault)'
    Start-Sleep -Milliseconds 300; Idle '+0.3 s'
    Start-Sleep 2; Idle '+2.3 s'
    Wait-NkElement -Id 'omnibox' -TimeoutSec 20 | Out-Null; Idle 'vault screen up'
    Start-Sleep 3; Idle '3 s later, nothing done'
    Invoke-NkElement -Id 'sidebarKeychain'; Start-Sleep -Milliseconds 300; Idle '+0.3 s after UIA Invoke (Keychain)'
    Start-Sleep 3; Idle '3 s later'
    [void](Request-NkForeground); Idle 'after another foreground request'
} catch { Write-NkLog "probe stopped: $($_.Exception.Message)" }
finally { Stop-NkNormal; Stop-NetKitty; Clear-NkSecrets -DataDir $DataDir }
