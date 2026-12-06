<# Shared helpers for the normal-mode walks (dot-source it). #>
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'NkLiveNormal.psm1') -Force
$script:ShotN = 0
function Shot([string]$n) {
    $before = [NkLive.Normal]::IdleMs()
    Save-NkWindowPng -Path (Join-Path $Out "$n.png") | Out-Null
    Write-NkLog "idle $before ms before the shot, $([NkLive.Normal]::IdleMs()) ms after"
}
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
                { $_ -like 'Invoke*' } { Use-NkUia { $p.Invoke() } } { $_ -like 'SelectionItem*' } { Use-NkUia { $p.Select() } }
                { $_ -like 'Toggle*' } { Use-NkUia { $p.Toggle() } } { $_ -like 'ExpandCollapse*' } { Use-NkUia { $p.Expand() } }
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
    if ($e.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { Use-NkUia { $p.Expand() }; Start-Sleep -Milliseconds 400 }
    elseif ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { Use-NkUia { $p.Invoke() }; Start-Sleep -Milliseconds 400 }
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
    Get-NkResults | Set-Content -Encoding UTF8 (Join-Path $Out 'results.txt')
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
    Set-NkValue -Id 'keyLabel' -Value 'client_ed25519'
    Start-Sleep 2; Invoke-NkElement -Id 'saveKey'; Start-Sleep 2
    Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
    Invoke-NkElement -Id 'addHost'; Wait-NkElement -Id 'hostAddress' | Out-Null
    Set-NkValue -Id 'hostAddress' -Value '127.0.0.1'
    Set-NkValue -Id 'hostLabel' -Value $Label
    Set-NkValue -Id 'hostPort' -Value '2222'
    Set-NkValue -Id 'hostUsername' -Value 'user'
    Start-Sleep 1
    Select-NkOption 'hostKey' 'client_ed25519'
    Invoke-NkElement -Id 'closeInspector'; Start-Sleep 1
    Expect ((Names 'hostCard') -contains $Label) "no host card ${Label}: $((Names 'hostCard') -join ',')"
}

<# Invokes a card (opens it: a host connects) by its name. #>
function Open-NkCard([string]$Id, [string]$Name) {
    $c = Find-NkAll $Id | Where-Object { $_.Current.Name -eq $Name } | Select-Object -First 1
    Expect ($null -ne $c) "no $Id '$Name'"
    $p = $null; Expect ($c.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) "$Id has no Invoke"
    Use-NkUia { $p.Invoke() }; Write-NkLog "open $Id '$Name'"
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

<# The crumb names of an SFTP pane's path bar, top first. #>
function Get-NkCrumbs([string]$PaneId) {
    $pane = Find-NkElement -Id $PaneId
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'sftpPathBar')
    $bar = $pane.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $bar) { return @() }
    return @($bar.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $_.Current.AutomationId -like 'sftpCrumb*' } | ForEach-Object { $_.Current.Name })
}
<# An element by AutomationId or name inside a pane. #>
function Find-NkIn([string]$PaneId, [string]$Id, [string]$Name, [int]$TimeoutSec = 10) {
    $pane = Find-NkElement -Id $PaneId
    $prop = if ($Id) { [System.Windows.Automation.AutomationElement]::AutomationIdProperty } else { [System.Windows.Automation.AutomationElement]::NameProperty }
    $cond = New-Object System.Windows.Automation.PropertyCondition($prop, $(if ($Id) { $Id } else { $Name }))
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $e = $pane.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($e) { return $e }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "no '$Id$Name' in $PaneId"
}
<# Selects a row by name in a pane's table (no keys). #>
function Select-NkRow([string]$PaneId, [string]$Name) {
    $row = Find-NkIn $PaneId -Name $Name
    $p = $null
    if (-not $row.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) {
        $row = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($row)
        if (-not $row.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { throw "row '$Name' is not selectable" }
    }
    Use-NkUia { $p.Select() }; Start-Sleep -Milliseconds 300
    return $row
}
<# Opens a folder row: select it, focus the table, Enter. #>
function Open-NkRow([string]$PaneId, [string]$TableId, [string]$Name) {
    [void](Select-NkRow $PaneId $Name)
    Request-NkForeground | Out-Null
    Set-NkFocus $TableId
    Send-NkChord 'Enter'; Start-Sleep 1
}
<# Opens an item in a pane's Actions menu by the item's AutomationId. #>
function Invoke-NkAction([string]$ActionsId, [string]$ItemId) {
    $b = Find-NkElement -Id $ActionsId; $p = $null
    [void]$b.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p); Use-NkUia { $p.Expand() }
    Start-Sleep -Milliseconds 500
    Invoke-NkElement -Id $ItemId; Start-Sleep -Milliseconds 500
}

<# Answers the system Open dialog of our process with a full path, without looking at what it
   shows (it may start in the owner's folders: no shot, no tree). #>
function Complete-NkOpenDialog([string]$Path) {
    # The common file dialog, by its window class: its title is in the PC's language.
    Select-NkTopWindow '#32770' -TimeoutSec 15 | Out-Null
    try {
        $cond = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, '1148')),
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
        $edit = (Get-NkWindow).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if (-not $edit) { throw 'no file name box in the Open dialog' }
        Use-NkUia { $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Path) }
        Invoke-NkElement -Id '1'
        Write-NkLog "open dialog <- $Path"
    } finally { Start-Sleep 1; Select-NkTopWindow -Main | Out-Null }
}
<# Invokes the first element whose name starts with this text. #>
function Invoke-NkNameLike([string]$Prefix, [int]$TimeoutSec = 8, [switch]$Any) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $all = (Get-NkWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($e in $all) {
            $types = if ($Any) { @([System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::MenuItem) } else { @([System.Windows.Automation.ControlType]::Button) }
            if ($e.Current.Name -like "$Prefix*" -and $types -contains $e.Current.ControlType) {
                Use-NkUia { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }; Write-NkLog "invoke '$($e.Current.Name)'"; return
            }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    throw "no button '$Prefix...'"
}
