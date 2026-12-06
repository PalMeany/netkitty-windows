# Live runs on the Windows PC

The PC is the owner's gaming PC. A live run must never show a window, take focus or send
input there. These scripts make sure of that. Only main (the integrator) starts live runs,
so that two never run at the same time.

## Running

From the Mac:

    scripts/live/run-live.sh --check            # who is at the console, is the screen locked
    scripts/live/run-live.sh --probe            # what is in front now (hidden, launches nothing)
    scripts/live/run-live.sh scripts/live/smoke.ps1 smoke-1 -- '-Exe C:\nk\main\artifacts\publish\NetKitty.exe'

`run-live.sh <driver.ps1> [run-id] [-- driver args]` does the following:
1. Copies `scripts/live/*` and the driver to `C:\nk\live\scripts`.
2. Runs `run-interactive.ps1` over ssh.
3. Fetches `*.png`, `*.skipped.txt`, `log.txt` and `tree.txt` from `C:\nk\live\out\<run-id>`
   into `~/netkitty-shots/<run-id>/`.

Exit codes:

| Code | Meaning |
|---|---|
| 0 | The run passed. |
| 1 | The driver failed. |
| 3 | Nobody is logged on at the console. |
| 4 | A fullscreen app was in front, so the driver did not run. |
| 5 | The foreground went to one of our processes. This must never happen; report it. |
| 124 | The run timed out. |

The build must support `NETKITTY_LIVE_MINIMIZED=1`, the app's start without activation.
A build without it calls `Activate()`. NkLive minimizes the window again at once without
activating it, but the window may still show for a moment. Don't use such builds on the PC.

## How it stays invisible

- **Hidden runner.** `run-interactive.ps1` runs in the ssh session. The driver itself has to
  run in the owner's desktop session, so a one-shot scheduled task runs it there.
  - The task uses an Interactive logon, so no password is stored and it runs only in his
    existing session.
  - The task starts `wscript.exe //B`, which has no window. wscript runs a `.vbs` that starts
    `conhost.exe --headless powershell.exe -File task.ps1` with window style 0 and waits for
    it. No console window is created.
  - The task is unregistered afterwards.
- **Minimized, never activated.**
  - `Start-NetKitty` starts the app through `CreateProcess` with `STARTF_USESHOWWINDOW` and
    `SW_SHOWMINNOACTIVE`, and sets `NETKITTY_LIVE_MINIMIZED=1`.
  - If the window still comes up, it is minimized again with `SW_SHOWMINNOACTIVE`.
  - Nothing restores, activates, focuses or brings a window forward. No keys or clicks are
    sent anywhere.
  - Each run gets its own `NETKITTY_DATA_DIR`. `Clear-NkSecrets` removes the run's
    credentials afterwards.
- **UI Automation patterns only.** `Invoke-NkElement` uses Invoke, Toggle, SelectionItem or
  ExpandCollapse. `Set-NkValue` uses Value. Elements are found by AutomationId. The UIA tree
  of a minimized WinUI window is available: the content is all there, only the caption
  buttons are missing.
- **Screenshots.**
  - `Save-NkWindowPng` uses `PrintWindow(PW_RENDERFULLCONTENT)` on the minimized window.
  - Tested on the PC: for a minimized WinUI window this gives only the iconic caption stub
    and an empty frame, with no content. The shot is then written as `<name>.skipped.txt`
    with «нужен прогон без игры».
  - The window is never restored to capture it. Real screenshots need a run the owner agrees
    to.
- **Foreground guard.** `task.ps1` wraps every driver:
  - **Before:** it records the foreground process and whether its window covers the monitor
    (fullscreen, which means a game). If it is fullscreen, the driver does not run (exit 4).
    `-AllowFullscreen`, or `NK_ALLOW_FULLSCREEN=1` for run-live.sh, overrides this. Use it
    only with the owner's agreement.
  - **During:** it samples the foreground every 100 ms. If it ever becomes one of ours
    (NetKitty, powershell, conhost, wscript) and was not that before, the run fails with
    exit 5.
  - **After:** it logs the foreground process. If that changed, but not to one of ours, the
    log says so: it was the owner.
  - Only process names are logged, never window titles.

`tests/NetKitty.Tests/Platform/LiveScriptsTests.cs` keeps it that way. It fails on any
focus, activation, input, `Start-Process` or window-showing call in these scripts, and it
checks that the hidden, minimized start and the guard are still there.

## Writing a driver

A driver is a `.ps1` that takes `-Out <folder>` and imports the module next to it:

    param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe)
    Import-Module (Join-Path $PSScriptRoot 'NkLive.psm1') -Force
    $data = Join-Path $Out 'data'
    Start-NetKitty -Exe $Exe -DataDir $data -Fresh | Out-Null
    try {
        Invoke-NkElement -Id 'CreateLocalVaultButton'
        Wait-NkElement -Id 'HostsList' | Out-Null
        Get-NkTree -Path (Join-Path $Out 'tree.txt') | Out-Null
        Save-NkWindowPng -Path (Join-Path $Out '01-hosts.png') | Out-Null   # 'saved' or 'skipped'
    } finally {
        Stop-NetKitty
        Clear-NkSecrets -DataDir $data
    }

Check state through UIA (`Get-NkValue`, `Wait-NkElement`, the tree), not through
screenshots: on this PC the screenshots are skipped.

## Known problem (2026-12-06): the minimized start does not hold

The first real walk (`walk.ps1`, run `walk-1`) found three things:
- The window was minimized at the first check. A moment later `IsIconic` was false: WinUI
  itself restores the window on its first show. The app's code calls no `Activate()` in
  live mode.
- The foreground guard saw no focus change, but the window may have been visible.
- The UIA tree had none of the app's content (`createLocalVault` never appeared). The
  process ended with 0xC000027B at close.

Running the app from the ssh session (session 0) does not help: WinUI crashes there at start.

Until this is solved, don't run live walks on the PC while the owner uses it. They wait for
«прогон без игры».

What to try next, on a PC nobody is using:
- `AppWindow.Show(activateWindow: false)` followed by `OverlappedPresenter.Minimize(false)`;
- or a window placed off-screen and never activated;
- and check that the XAML content loads without `Activate()`.
