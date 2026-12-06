<# Normal-mode probe: does creating a local vault survive, without and with a theme preset? #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
foreach ($case in @(@{ N = 'noprefs'; P = $null }, @{ N = 'dark'; P = 'dark' }, @{ N = 'light'; P = 'light' })) {
    $DataDir = Join-Path $Out "data-$($case.N)"
    if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
    if ($case.P) { Prefs $DataDir @{ appearance = $case.P } }
    try {
        Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
        Invoke-NkStep "$($case.N): welcome" { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null }
        Invoke-NkStep "$($case.N): create local vault" {
            Invoke-NkElement -Id 'createLocalVault'
            Wait-NkElement -Id 'omnibox' -TimeoutSec 20 | Out-Null
            Start-Sleep 2; Shot "00-$($case.N)-hosts"
        }
    } finally {
        Stop-NkNormal; Stop-NetKitty; Clear-NkSecrets -DataDir $DataDir
    }
}
Get-NkResults | Set-Content -Encoding UTF8 (Join-Path $Out 'results.txt')
