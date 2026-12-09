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
| 6 | Normal mode: a game started; NetKitty was minimized and the run stopped. |
| 7 | Normal mode: the owner used the PC; NetKitty was minimized and the run stopped. |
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

## Normal mode: a visible run, with the owner's permission

    NK_LIVE_NORMAL=1 scripts/live/run-live.sh scripts/live/n01-start.ps1 n01

`run-interactive.ps1 -Normal` sets `NK_LIVE_NORMAL=1` for the driver, which then imports
`NkLiveNormal.psm1` after `NkLive.psm1`. The module refuses to load without it.
- `Start-NetKittyNormal` waits until the PC has had no input for 3.5 minutes
  (`GetLastInputInfo`, the time only; Windows refuses the foreground until its 200 s
  foreground lock has passed), starts NetKitty without `NETKITTY_LIVE_MINIMIZED`,
  and brings it to the front (`SetForegroundWindow`, our own window only).
- `Send-NkChord 'Ctrl+Shift+T'` and `Send-NkText` use `SendInput`, and only while a
  NetKitty window has the foreground; that is checked right before each send.
- A watch runs every 250 ms. A game or anti-cheat process, or a fullscreen window that is
  not ours, minimizes NetKitty's windows and stops the run (exit 6). So does input from
  the owner (exit 7): when he comes back, his keys go back where he meant them.
- `Invoke-NkStep` checks for both before every step and writes PASS/FAIL to `results.txt`.
- `Select-NkTopWindow 'Settings'` drives another window of ours; `-Main` goes back.

The first visible run (2026-12-06) showed why the owner guard is needed: the owner was
typing in another app, the new window took the foreground, and two of his keys landed in
the omnibox. Never start a visible run while the PC is in use.

What the visible runs taught (2026-12-06):
- A UI Automation Invoke registers as input with Windows (`GetLastInputInfo` went from
  220 s to 16 ms). Every pattern call goes through `Use-NkUia`, and the owner watch leaves
  out input during one and for 1.5 s after.
- Windows often refuses `SetForegroundWindow` even after minutes of idle, while a
  background process of the owner's (a tablet or LCD helper) holds the foreground. The run
  goes on with UI Automation; key steps are recorded as SKIP «нужен прогон без владельца».
- UIA `FindFirst` missed elements next to a WebView2 being created (the host-key prompt);
  `Find-NkElement` falls back to walking the control view.
- The file dialog's title is in the PC's language: find it by its class, `#32770`.
- The SFTP remote pane opens in the user's home, which on this PC is the owner's: take no
  shot or tree until both panes are inside `C:\nk\live`, and check the path before any
  rename or delete. The test sshd ignores `ChrootDirectory` and `sftp-server -d`.
- A multi-line TextBox shows a pasted private key: no shot of the key import.

`LiveScriptsTests` keeps `NkLiveNormal.psm1` to these rules: the `NK_LIVE_NORMAL` gate, one
`SendInput` call behind the foreground, game and owner checks, `SetForegroundWindow` only on
a window of ours, `ShowWindow` only to minimize ours, no hooks and no mouse input.

## Driving the app without input (2026-12-09)

A UI Automation Invoke counts as input to NetKitty, and Windows then lets it take the
foreground. That happened in a minimized run: every Invoke whose handler moved focus took
the foreground from the owner's browser for a moment. `conn-screen.ps1` drives the app
another way.
- The driver sets `NETKITTY_LIVE_CAPTURE=<out>` and drops `<name>.req` files there:
  `vault`, `quick user@host:port`, `invoke <AutomationId>` (clicks the button from inside
  the app) and `capture [WxH]`.
- The app answers each one with `<name>.done` or `<name>.error.txt`.
- `capture` renders the window's content itself (RenderTargetBitmap), laid out at WxH, into
  `<name>.png`. That works on a minimized window that is never shown, so the shots are real.
- UIA is used only to read: waiting for elements, the tree, and the bounds in `bounds.txt`.
- The driver waits until the PC has had no input for 2 minutes before it starts.

The guard matches processes by name. An instance of NetKitty that someone else is running
also counts as "ours".
