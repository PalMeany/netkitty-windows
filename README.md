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
| `tests/NetKitty.Tests` | xUnit tests, run against the real core |

## Build

On a Mac, the logic and core tests:

    scripts/build-core.sh    # Mac dylib + regenerated bindings (needs uniffi-bindgen-cs 0.12.1)
    scripts/test.sh

On Windows (after `scripts/setup-pc.ps1`):

    scripts\build-core.ps1   # netkitty_ffi.dll for x86_64-pc-windows-msvc
    dotnet test tests\NetKitty.Tests
    scripts\package.ps1      # artifacts\NetKitty-windows.zip, a portable self-contained build

`scripts/sync-design.sh` copies the design tokens from netkitty-core.
