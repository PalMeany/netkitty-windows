<#
.SYNOPSIS
  Live smoke run: start NetKitty on a fresh data folder, list its UI tree, capture the
  window, close it. Run through run-interactive.ps1 (or scripts/live/run-live.sh on the Mac).
#>
param(
    [Parameter(Mandatory = $true)] [string]$Out,
    [string]$Exe = 'C:\nk\main\artifacts\publish\NetKitty.exe',
    [string]$DataDir
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
if (-not $DataDir) { $DataDir = Join-Path $Out 'data' }
Start-NetKitty -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
try {
    Start-Sleep -Seconds 2
    Get-NkTree -Path (Join-Path $Out 'tree.txt') | Out-Null
    Save-NkWindowPng -Path (Join-Path $Out '01-start.png')
} finally {
    Stop-NetKitty
    Clear-NkSecrets -DataDir $DataDir
}
