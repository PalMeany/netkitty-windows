<#
  Live walk on the minimized window: welcome → local vault → Vaults → SFTP → new tab palette.
  UIA patterns only; never activates the window.
#>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\main\artifacts\publish\NetKitty.exe')
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
$DataDir = Join-Path $Out 'data'
$results = @()
function Step([string]$Name, [scriptblock]$Body) {
    try { & $Body; $script:results += "PASS $Name" } catch { $script:results += "FAIL $Name :: $($_.Exception.Message)" }
}
Start-NetKitty -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
try {
    Step 'welcome shows Create local vault' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null }
    Get-NkTree -Path (Join-Path $Out 'tree-1-welcome.txt') | Out-Null
    Save-NkWindowPng -Path (Join-Path $Out '01-welcome.png') | Out-Null
    Step 'create local vault' { Invoke-NkElement -Id 'createLocalVault' | Out-Null; Wait-NkElement -Id 'createLocalVault' -Gone -TimeoutSec 30 | Out-Null }
    Step 'tabs: Vaults and SFTP' { Find-NkElement -Id 'tabVaults' | Out-Null; Find-NkElement -Id 'tabSFTP' | Out-Null }
    Start-Sleep -Seconds 2
    Get-NkTree -Path (Join-Path $Out 'tree-2-vaults.txt') | Out-Null
    Step 'open SFTP tab' { Invoke-NkElement -Id 'tabSFTP' | Out-Null; Wait-NkElement -Id 'sftpLeftPane' -TimeoutSec 15 | Out-Null }
    Get-NkTree -Path (Join-Path $Out 'tree-3-sftp.txt') | Out-Null
    Step 'back to Vaults' { Invoke-NkElement -Id 'tabVaults' | Out-Null }
    Step 'new tab opens the palette' { Invoke-NkElement -Id 'newTab' | Out-Null; Wait-NkElement -Id 'paletteField' -TimeoutSec 10 | Out-Null }
    Get-NkTree -Path (Join-Path $Out 'tree-4-palette.txt') | Out-Null
    Step 'lock' { Invoke-NkElement -Id 'lockApp' | Out-Null; Wait-NkElement -Id 'unlock' -TimeoutSec 10 | Out-Null }
    Step 'unlock' { Invoke-NkElement -Id 'unlock' | Out-Null; Wait-NkElement -Id 'unlock' -Gone -TimeoutSec 20 | Out-Null }
    Get-NkTree -Path (Join-Path $Out 'tree-5-unlocked.txt') | Out-Null
} finally {
    $results | Set-Content (Join-Path $Out 'results.txt')
    Stop-NetKitty
    Clear-NkSecrets -DataDir $DataDir
}
