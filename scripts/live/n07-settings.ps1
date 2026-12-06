<# Normal-mode walk 7: sign-in sheets (render and validate only), settings pages, light/dark/system. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = 'dark' }
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
    Invoke-NkStep 'welcome' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null }
    foreach ($sheet in 'signIn', 'createAccount', 'recoverAccount') {
        Invoke-NkStep "sheet $sheet renders" {
            Invoke-NkElement -Id $sheet; Start-Sleep 1
            Tree "sheet-$sheet"; Shot "40-$sheet-dark"
        }
        Invoke-NkStep "sheet $sheet closes with Esc" {
            Request-NkForeground | Out-Null; Send-NkChord 'Esc'; Start-Sleep 1
            Wait-NkElement -Id 'createLocalVault' | Out-Null
            Expect (-not (Find-NkElement -Id 'sheet' -TimeoutSec 0 -Optional)) 'sheet still open'
        }
    }
    Invoke-NkStep 'create local vault' { Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null }
    Invoke-NkStep 'settings window opens' {
        Invoke-NkElement -Id 'openSettings'; Start-Sleep 2
        Select-NkTopWindow 'NetKitty Settings' -TimeoutSec 10 | Out-Null
    }
    foreach ($page in 'Account', 'Teams', 'Security', 'Terminal', 'AI', 'Shortcuts', 'About') {
        Invoke-NkStep "settings $page" { Invoke-NkElement -Id "settings$page"; Start-Sleep 1; Tree "settings-$page"; Shot "41-settings-$($page.ToLower())-dark" }
    }
    foreach ($t in 'Light', 'Dark', 'System') {
        Invoke-NkStep "appearance $t" {
            Invoke-NkElement -Id 'settingsAccount'; Start-Sleep -Milliseconds 500
            Select-NkOption 'appearancePicker' $t; Start-Sleep 1
            Shot "42-settings-$($t.ToLower())"
            Select-NkTopWindow -Main | Out-Null
            Shot "43-main-$($t.ToLower())"
            Select-NkTopWindow 'NetKitty Settings' | Out-Null
        }
    }
    Invoke-NkStep 'light: every settings page' {
        Select-NkOption 'appearancePicker' 'Light'; Start-Sleep 1
        foreach ($page in 'Account', 'Security', 'Terminal', 'AI', 'Shortcuts', 'About') {
            Invoke-NkElement -Id "settings$page"; Start-Sleep 1; Shot "44-settings-$($page.ToLower())-light"
        }
    }
} finally { try { Select-NkTopWindow -Main | Out-Null } catch { }; Finish $DataDir }
