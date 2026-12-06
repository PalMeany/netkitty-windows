# NetKitty for Windows: plan and conventions

The goal is parity with the macOS app (`../netkitty-macos`): P0, then P1, then P2, as listed in
`../docs/redesign-termius.md` §6 and §12. The UX is the Mac app's, 1:1. Termius is the reference
(`local reference notes`). Port behaviour from the Swift sources and don't
reinvent it: `NetKittyLogic/<Area>` becomes `src/NetKitty.Logic/<Area>`, and `NetKitty/<Area>`
becomes `src/NetKitty.App/<Area>`.

## Stack

| Part | Choice |
|---|---|
| UI | WinUI 3 (Windows App SDK 2.x), C# on .NET 10. Unpackaged and self-contained, so the build output runs as a portable folder. |
| Core | `netkitty-core` through UniFFI. `uniffi-bindgen-cs` 0.12.1 matches uniffi 0.32.2 and generates `src/NetKitty.Core/Ffi/netkitty_ffi.cs` (async → `Task`, foreign traits → C# interfaces). The DLL is built natively on Windows for `x86_64-pc-windows-msvc`. |
| MVVM | CommunityToolkit.Mvvm (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`). |
| Tokens | `Themes/Tokens.xaml` comes from `netkitty-core/design/generated`, the same source as Swift and CSS. `scripts/sync-design.sh` copies it and derives `Themes/Brushes.xaml` (`NkBgApp` → `NkBgAppBrush`, per theme). Use only `{ThemeResource Nk…Brush}` and `{StaticResource Nk…}` for colours, spacing, radii and font sizes. No hard-coded colours. |
| Fonts | Inter (variable, OFL) for the UI and Source Code Pro (OFL) for code, both in `Assets/Fonts`. |
| Icons | Segoe Fluent Icons through `FontIcon`, as the Mac uses SF Symbols; the brand icon is ours. No Material. |
| Theme | Follows the system theme, with Light/Dark/System in Settings. Accent is the teal from the tokens (`NkAccent…`), never the Windows accent colour. |
| Terminal | WebView2 with xterm.js 5.5 (WebGL renderer, fit, search, unicode11), bundled in `Assets/Terminal`. See "Terminal" below. |
| Secrets | Windows Credential Manager (`CredWrite`/`CredRead`, generic credentials `NetKitty/<key>`) for values up to 2560 bytes; larger values go to DPAPI-encrypted files (`CurrentUser` scope) in the data folder. Replaces the macOS Keychain. |
| Data | `%LOCALAPPDATA%\NetKitty`, or `NETKITTY_DATA_DIR` for tests and live runs. |

### Terminal: why WebView2 + xterm.js

- **Speed and correctness.** xterm.js is the most complete xterm-compatible renderer outside a
  native terminal: VS Code and many others ship it. That covers mouse modes, bracketed paste,
  alternate screen, true colour, wide characters, ligature-free shaping and selection. Its WebGL
  renderer draws on the GPU and keeps up with `cat` of large files.
- **WebView2 is part of Windows 11** (Evergreen runtime) and the Windows App SDK includes the
  control, so there is nothing extra to install.
- **The alternatives are weaker.** Windows Terminal's control (`Microsoft.Terminal.Control`) is
  not shipped as a supported WinUI 3 package and is tied to ConPTY. A home-made renderer would
  take months to reach xterm.js's level of compatibility.
- **Cost.** About 30–60 MB of memory per WebView2 process group. All terminal views share one
  `CoreWebView2Environment`, and so one browser process.
- **Bridge.** Bytes from the core go to the page as base64 batches, at most one post per frame.
  Keys and paste come back as UTF-8 strings. Resize goes both ways through the fit addon.

## Layout and owners

Each area has one owner (one agent). Owners edit only their own folders. Shared stubs from the
scaffold say `STUB` and who owns them. The owner replaces a stub but keeps the members other
areas already use.

| Area | Owner | Folders |
|---|---|---|
| Shell | shell | `Logic/App`, `Logic/Shell`, `Logic/Settings`, `Logic/Teams`, `App/Shell`, `App/Settings`, `App/Teams`, `App/Themes/Styles.xaml`, `App/App.xaml(.cs)` |
| Vaults | vault | `Logic/Vault`, `Logic/Import`, `Logic/Cloud`, `Logic/Forwards`, `App/Vaults` |
| Terminal | terminal | `Logic/Terminal`, `Logic/Workspace`, `Logic/AI`, `App/Terminal`, `App/Workspace`, `App/Assets/Terminal` |
| SFTP | sftp | `Logic/Sftp`, `App/Sftp` |
| Platform | platform | `Core/Platform`, `scripts/*.ps1`, `scripts/live/*`, `packaging/`, Windows changes in `netkitty-core` (on a branch) |

Each area adds its own properties to `AppModel` in `Logic/App/AppModel.<Area>.cs` (a partial
class). It wires them up from a partial method or a static hook, never by editing
`AppModel.cs`. Tests go in `tests/NetKitty.Tests/<Area>/`.

## Rules

- **Commits.** One feature per commit, with tests, on the area's branch. No push, no deploy.
- **Tests.** Logic lives in `NetKitty.Logic` and is tested on the Mac with `scripts/test.sh`,
  against the Mac build of the core (`scripts/build-core.sh`). Views stay thin.
- **Building on Windows.** The WinUI project builds only on Windows. When the PC is reachable,
  build it there (see `docs/windows-pc.md`).
- **Not applicable on Windows.** Mark it in code and in the report, for example Touch ID or
  Secure Enclave. The Windows equivalents are Windows Hello and TPM, and they are not in scope.
- **Shortcuts.** Ctrl where the Mac uses ⌘: Ctrl+T, Ctrl+W, Ctrl+1…9, Ctrl+K, Ctrl+J, Ctrl+F,
  Ctrl+Shift+C/V in the terminal, Ctrl+S to save a workspace.
