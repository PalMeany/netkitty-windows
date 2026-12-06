<# Normal-mode walk 1: start, welcome, local vault, lock and unlock. Needs -Normal. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe')
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'NkLiveNormal.psm1') -Force
$DataDir = Join-Path $Out 'data'
function Shot([string]$n) { Save-NkWindowPng -Path (Join-Path $Out "$n.png") | Out-Null }
function Tree([string]$n) { Get-NkTree -Path (Join-Path $Out "tree-$n.txt") | Out-Null }
Start-NetKittyNormal -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
try {
    Invoke-NkStep 'foreground is ours' { if (-not (Request-NkForeground)) { throw 'not in front' } }
    Invoke-NkStep 'welcome' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null }
    Tree 'welcome'; Shot '01-welcome'
    Invoke-NkStep 'create local vault' { Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'createLocalVault' -Gone -TimeoutSec 30 }
    Start-Sleep 2
    Tree 'vaults'; Shot '02-vaults'
    Invoke-NkStep 'lock' { Invoke-NkElement -Id 'lockApp'; Wait-NkElement -Id 'unlock' -TimeoutSec 10 | Out-Null }
    Tree 'locked'; Shot '03-locked'
    Invoke-NkStep 'unlock' { Invoke-NkElement -Id 'unlock'; Wait-NkElement -Id 'unlock' -Gone -TimeoutSec 20 }
    Invoke-NkStep 'Ctrl+K palette' { Request-NkForeground | Out-Null; Send-NkChord 'Ctrl+K'; Wait-NkElement -Id 'paletteField' -TimeoutSec 5 | Out-Null }
    Shot '04-palette'
    Invoke-NkStep 'Esc closes palette' { Send-NkChord 'Esc'; Wait-NkElement -Id 'paletteField' -Gone -TimeoutSec 5 }
} finally {
    Get-NkResults | Set-Content -Encoding UTF8 (Join-Path $Out 'results.txt')
    Stop-NkNormal
    Stop-NetKitty
    Clear-NkSecrets -DataDir $DataDir
}
