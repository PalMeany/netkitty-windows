# netkitty-windows

## NetKitty repositories

NetKitty is a free SSH client and terminal with an end-to-end encrypted vault and sync: SSH, SFTP,
port forwarding, Telnet, serial and Mosh, with every feature free.

| Repository | What it is |
| --- | --- |
| [netkitty-core](https://github.com/PalMeany/netkitty-core) | Shared Rust core: crypto, vault, sync, SSH/SFTP; UniFFI and WASM bindings |
| [netkitty-macos](https://github.com/PalMeany/netkitty-macos) | Native macOS app (SwiftUI + AppKit) |
| [netkitty-windows](https://github.com/PalMeany/netkitty-windows) | Native Windows app (WinUI 3, .NET 10) |

The clients build the core from source. Clone the repositories side by side:

```sh
git clone https://github.com/PalMeany/netkitty-core
git clone https://github.com/PalMeany/netkitty-macos     # or netkitty-windows
```

Each client pins the core commit it was built and tested against in `CORE_COMMIT`;
check that commit out in `netkitty-core` (`git -C netkitty-core checkout $(cat netkitty-macos/CORE_COMMIT)`).

## Building on Windows

Requirements (Windows 10 19041+ / Windows 11, x64):

- .NET 10 SDK
- Visual Studio 2022 or its Build Tools with the C++ workload and a Windows 11 SDK
  (the Windows App SDK 2.x itself comes from NuGet)
- Rust via rustup with the MSVC host; the exact toolchain is pinned by netkitty-core
- CMake, NASM (for aws-lc-sys) and Git

`scripts\setup-pc.ps1` installs all of these with winget (run it from an elevated PowerShell).
Then, with `netkitty-core` cloned next to this repository:

```powershell
git -C ..\netkitty-core checkout (Get-Content CORE_COMMIT)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-core.ps1   # Vendor\native\netkitty_ffi.dll
dotnet build src\NetKitty.App -c Release -p:Platform=x64                    # the app
dotnet test tests\NetKitty.Tests                                           # optional
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package.ps1 -Version 1.0.1
# -> artifacts\NetKitty-Setup.exe, NetKitty-Portable.exe
```

Your own builds are unsigned; the official signed update feed key is not part of this repository.


The native NetKitty app for Windows: WinUI 3 and C# (.NET 10) on top of netkitty-core through
UniFFI. The plan, stack and area owners are in [docs/PLAN.md](docs/PLAN.md).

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

## License

MIT with the [Commons Clause](https://commonsclause.com/): free to use, change and share, but not to sell. See [LICENSE](LICENSE). Bundled fonts keep their own license (SIL OFL 1.1).
