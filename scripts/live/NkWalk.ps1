<# Shared helpers for the normal-mode walks (dot-source it). #>
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'NkLiveNormal.psm1') -Force
$script:ShotN = 0
function Shot([string]$n) { Save-NkWindowPng -Path (Join-Path $Out "$n.png") | Out-Null }
function Tree([string]$n) { Get-NkTree -Path (Join-Path $Out "tree-$n.txt") | Out-Null }
function Prefs([string]$DataDir, [hashtable]$Values) {
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    ($Values | ConvertTo-Json) | Set-Content -Path (Join-Path $DataDir 'preferences.json') -Encoding UTF8
}
<# Invokes the first element with this UIA name (Invoke, Toggle, SelectionItem or Expand). #>
function Invoke-NkName([string]$Name, [int]$TimeoutSec = 8) {
    $e = Find-NkElementByName -Name $Name -TimeoutSec $TimeoutSec
    foreach ($pat in [System.Windows.Automation.InvokePattern]::Pattern, [System.Windows.Automation.SelectionItemPattern]::Pattern,
                     [System.Windows.Automation.TogglePattern]::Pattern, [System.Windows.Automation.ExpandCollapsePattern]::Pattern) {
        $p = $null
        if ($e.TryGetCurrentPattern($pat, [ref]$p)) {
            switch ($pat.ProgrammaticName) {
                { $_ -like 'Invoke*' } { $p.Invoke() } { $_ -like 'SelectionItem*' } { $p.Select() }
                { $_ -like 'Toggle*' } { $p.Toggle() } { $_ -like 'ExpandCollapse*' } { $p.Expand() }
            }
            Write-NkLog "name '$Name' -> $($pat.ProgrammaticName)"; return
        }
    }
    throw "'$Name' has no usable pattern"
}
<# Opens a combo box by id and picks the item with this name. #>
function Select-NkOption([string]$Id, [string]$Option) {
    $e = Find-NkElement -Id $Id
    $p = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { $p.Expand(); Start-Sleep -Milliseconds 400 }
    Invoke-NkName $Option
    Start-Sleep -Milliseconds 300
}
<# Elements by AutomationId (all of them). #>
function Find-NkAll([string]$Id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return @((Get-NkWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}
function Names([string]$Id) { return @(Find-NkAll $Id | ForEach-Object { $_.Current.Name }) }
function Expect([bool]$Cond, [string]$What) { if (-not $Cond) { throw $What } }
function Finish([string]$DataDir) {
    Get-NkResults | Set-Content (Join-Path $Out 'results.txt')
    Stop-NkNormal
    Stop-NetKitty
    Clear-NkSecrets -DataDir $DataDir
}

<# A fresh local vault with the test key imported and the test host (127.0.0.1:2222) saved. #>
function Initialize-NkTestHost([string]$Label = 'testsshd') {
    Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null
    Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null
    Invoke-NkElement -Id 'sidebarKeychain'; Start-Sleep 1
    Invoke-NkElement -Id 'emptyImportKey'; Wait-NkElement -Id 'keyText' | Out-Null
    Set-NkValue -Id 'keyText' -Value (Get-Content 'C:\nk\testsshd\client_ed25519' -Raw) -Secret
    Start-Sleep 1; Invoke-NkElement -Id 'saveKey'; Start-Sleep 2
    Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
    Invoke-NkElement -Id 'addHost'; Wait-NkElement -Id 'hostAddress' | Out-Null
    Set-NkValue -Id 'hostAddress' -Value '127.0.0.1'
    Set-NkValue -Id 'hostLabel' -Value $Label
    Set-NkValue -Id 'hostPort' -Value '2222'
    Set-NkValue -Id 'hostUsername' -Value 'user'
    Start-Sleep 1
    Select-NkOption 'hostKey' 'client_ed25519'
    Invoke-NkElement -Id 'closeInspector'; Start-Sleep 1
    Expect ((Names 'hostCard') -contains $Label) "no host card $Label: $((Names 'hostCard') -join ',')"
}

<# Invokes a card (opens it: a host connects) by its name. #>
function Open-NkCard([string]$Id, [string]$Name) {
    $c = Find-NkAll $Id | Where-Object { $_.Current.Name -eq $Name } | Select-Object -First 1
    Expect ($null -ne $c) "no $Id '$Name'"
    $p = $null; Expect ($c.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) "$Id has no Invoke"
    $p.Invoke(); Write-NkLog "open $Id '$Name'"
}

<# Waits for a file the remote shell writes, and returns its text. #>
function Wait-NkFile([string]$Path, [int]$TimeoutSec = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $Path) { Start-Sleep -Milliseconds 300; return (Get-Content $Path -Raw) }
        Start-Sleep -Milliseconds 300
    }
    throw "no $Path after $TimeoutSec s"
}
