# netkitty-windows

The native NetKitty app for Windows: WinUI 3 and C# (.NET 10) on top of netkitty-core through
UniFFI. The plan, stack and area owners are in [docs/PLAN.md](docs/PLAN.md); the PC used for
builds is described in [docs/windows-pc.md](docs/windows-pc.md).

## Layout

| Folder | What it is |
|---|---|
| `src/NetKitty.Core` | The generated C# bindings (`Ffi/netkitty_ffi.cs`) and the Windows secret store (Credential Manager plus DPAPI) |
| `src/NetKitty.Logic` | Models and view models with no WinUI. It builds and tests on any OS |
| `src/NetKitty.App` | The WinUI 3 app. It builds on Windows only |
| `src/NetKitty.Portable` | The launcher of `NetKitty-Portable.exe` (Native AOT, Windows only) |
| `tests/NetKitty.Tests` | xUnit tests, run against the real core |

## Build

On a Mac, the logic and core tests:

    scripts/build-core.sh    # Mac dylib + regenerated bindings (needs uniffi-bindgen-cs 0.12.1)
    scripts/test.sh

On Windows (after `scripts/setup-pc.ps1`):

    scripts\build-core.ps1   # netkitty_ffi.dll for x86_64-pc-windows-msvc
    dotnet test tests\NetKitty.Tests
    scripts\package.ps1      # artifacts\NetKitty-Setup.exe, NetKitty-Portable.exe, update packages

`scripts/sync-design.sh` copies the design tokens from netkitty-core.

## Releases

Users get `NetKitty-Setup.exe`, which installs without admin rights and updates itself, or
`NetKitty-Portable.exe`, a single exe. Both are at <https://netkitty.dev/download/windows/>.
Updates are Velopack packages behind a feed signed with our ed25519 key; the app refuses
anything that doesn't verify. To publish a version, from the Mac:

    scripts/publish-windows.sh 1.0.1

This builds on the PC, signs the feed with `.update-key` (never committed), and uploads. How it
works, the key, rotation and the security model are in [docs/updates.md](docs/updates.md).
The builds have no Authenticode signature, so SmartScreen warns on first start: «Подробнее» →
«Выполнить в любом случае». Russian instructions for users: `packaging/README-windows.txt`.
