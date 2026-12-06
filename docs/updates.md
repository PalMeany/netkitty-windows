# Installer, portable exe and OTA updates (Windows)

NetKitty for Windows ships in two forms, both at <https://netkitty.dev/download/windows/>:

| File | What it is | Updates |
|---|---|---|
| `NetKitty-Setup.exe` | Installs per user, without admin rights, to `%LOCALAPPDATA%\NetKitty.App`. Adds Start menu and desktop shortcuts and an entry in Settings → Apps («Установленные приложения»), from which it uninstalls. | Over the air: checks at start and every 6 hours, downloads in the background, installs on restart. |
| `NetKitty-Portable.exe` | One exe, nothing to install. Data in `NetKitty-Data` next to the exe. | None. It only says when a newer version is out. |

The app's data stays in `%LOCALAPPDATA%\NetKitty` for the installed app, as before. Installing,
updating and uninstalling never touch it.

## Why Velopack

| Option | Verdict |
|---|---|
| **Velopack** (chosen) | Builds `Setup.exe` and full and delta update packages from a plain folder, so it works with an unpackaged, self-contained WinUI app as is. Installs per user without admin rights, makes shortcuts and an uninstall entry. The update client is a managed library (`Velopack` on NuGet, MIT) with a pluggable `IUpdateSource`, which is where the signature check goes. Maintained; it is Squirrel's successor by the same people. |
| Squirrel.Windows | Deprecated, and replaced by Velopack. |
| MSIX (+ App Installer updates) | Windows refuses an MSIX that is not signed by a certificate the PC trusts. Without a paid code-signing certificate every user would have to import ours into Trusted People as admin first. `scripts/package.ps1 -Msix` still builds one for testing. |
| Inno Setup, WiX/MSI | Fine installers, but no updates: we would write and maintain the updater ourselves. |
| ClickOnce | Not meant for unpackaged WinUI 3 with the Windows App SDK self-contained; dated update model. |

Velopack needs its hooks to run first thing in `Main`, before any window. WinUI writes its own
`Main`, so the app defines `DISABLE_XAML_GENERATED_MAIN` and has `src/NetKitty.App/Program.cs`:
`VelopackApp.Build().Run()`, then the XAML compiler's `XamlGeneratedProgram.XamlGeneratedMain()`,
which is exactly what the generated `Main` did (LiveMode and everything else are unchanged).
`vpk pack` checks that this call is there.

### The install

- `%LOCALAPPDATA%\NetKitty.App\Update.exe`: Velopack's updater and uninstaller.
- `%LOCALAPPDATA%\NetKitty.App\current\`: the app. Each update replaces this folder.
- `%LOCALAPPDATA%\NetKitty.App\packages\`: the installed and downloaded packages.

The package id is `NetKitty.App` and not `NetKitty` on purpose. Velopack's install folder is
`%LOCALAPPDATA%\<package id>`, which Setup and the uninstaller own outright. Named `NetKitty`,
that folder would be the data folder, and uninstalling would delete the vault.

## The portable exe

`NetKitty-Portable.exe` is a 2 MB Native AOT launcher (`src/NetKitty.Portable`) with the
whole app appended as a zip and a 64-byte trailer (`src/NetKitty.Logic/Portable/PortablePayload.cs`):

    [launcher exe][zip of the app folder]["NKPORTv1" | zip length | SHA-256 of the zip | version]

When it starts it:

1. Checks the zip's SHA-256 against the trailer, so a damaged download never runs.
2. Extracts the app once per version into `%LOCALAPPDATA%\NetKitty-Portable\app-<version>-<hash>`.
   The second start skips this step.
3. Removes the folders of older versions.
4. Starts `NetKitty.exe` from there with `NETKITTY_DATA_DIR` and `NETKITTY_PORTABLE=1` set.

Windows ignores bytes after the end of a PE image, so the exe runs as is.

**Where the data is.** It goes in `NetKitty-Data` next to the exe, which is what "portable" is
for: a USB stick or a folder of tools. If that folder can't be written, for example under
Program Files, it goes in `%LOCALAPPDATA%\NetKitty-Portable\Data` instead. It is never the
installed app's `%LOCALAPPDATA%\NetKitty`, so the two never open one vault at once. A data
folder other than the default one gets its own namespace in Credential Manager
(`WindowsSecretStores`), so portable secrets never mix with the installed app's.

Secrets themselves don't travel: the vault key is in this PC's Credential Manager. On another
PC, or if the drive letter changes, the portable copy sees its vault without the key. Sign in
again, or use the recovery key.

**Why not a single-file publish.** We tried it. Windows App SDK 2.6 can publish an unpackaged
app as a single file, but only with `EnableMsixTooling=true`, for an embedded `resources.pri`.
On this app that gives a 269 MB exe. We didn't use it:

- The terminal's xterm.js page and the fonts must be real files for WebView2. That needs
  `IncludeAllContentForSelfExtract`, which unpacks everything to `%TEMP%\.net`, a folder that
  Storage Sense and cleaners empty.
- It is uncompressed: 269 MB against 104 MB.
- The data folder next to the exe would need code in the app before anything else starts.

The launcher does all three and is ours to test.

## OTA updates

```
netkitty.dev/download/windows/
  releases.win.json        Velopack's feed: every package, with its size, SHA-1 and SHA-256
  releases.win.json.sig    ed25519 signature of releases.win.json, one line of base64
  NetKitty.App-<v>-full.nupkg, NetKitty.App-<v>-delta.nupkg
  NetKitty-Setup.exe, NetKitty-Portable.exe, SHA256SUMS, SHA256SUMS.sig, index.html
```

In the app:

- **Updates card.** Settings → About has it, built with the settings page's own `SettingsCards`.
  - "Check for updates automatically" is on by default (preference `checkForUpdates`).
  - "Check Now".
  - The status line, and the version on the card above.
- **When it checks.** A silent check runs at start, then every 6 hours. Offline, it says so
  quietly and tries again later.
- **Download and install.** A newer release downloads in the background. The card then offers
  "Restart to Update". Restarting closes the main window the usual way, so open sessions are
  asked about first. The updater then installs and starts NetKitty again. If the user doesn't
  restart, the update installs the next time NetKitty starts: `VelopackApp.Run()` applies a
  downloaded update before the app opens.
- **Portable copies.** A portable copy, or any copy Setup did not install, reads the same signed
  feed. It only says "NetKitty X is out", with the download address.

The code is in `src/NetKitty.Logic/Updates`:

- `SignedFeedSource` is Velopack's `IUpdateSource`, and the only way packages reach the app.
- `VelopackUpdater` and `FeedOnlyUpdater` implement the installed and the portable behaviour.
- `UpdatesModel` is the card.
- `UpdateChannel` holds the URL, the package id and the pinned keys.

Tests are in `tests/NetKitty.Tests/Updates`.

## Security model

What is trusted is one ed25519 public key, pinned in the app (`UpdateChannel.PublicKeys`). The
server and HTTPS are transport and are not trusted. The chain:

1. **The feed is checked first.** `SignedFeedSource` fetches `releases.win.json` and its `.sig`,
   and checks the signature over the feed's exact bytes against the pinned keys before parsing
   it. A missing, damaged or wrong signature, or a changed feed, is refused. Velopack never
   sees such a feed, and the card says "The update was refused: …".
2. **Packages come only from the verified feed.** A package is downloaded only if the verified
   feed names it. Its SHA-256 must be the feed's: `SignedFeedSource` checks this while it
   downloads, and deletes the file if it differs. Velopack checks it again before it installs.
   Names with folders or `..` are refused.
3. **Downgrades are not offered.** Velopack only offers versions newer than the installed one.
   An old, validly signed feed can at worst hide a newer release, which is a freeze, not a
   downgrade.

What this does not cover:

- **Freezing.** Whoever controls the server can withhold updates, but can't push one.
- **The first download.** `NetKitty-Setup.exe` and `NetKitty-Portable.exe` are trusted on their
  first download through HTTPS. To check one by hand:

      curl -sO https://netkitty.dev/download/windows/SHA256SUMS
      curl -sO https://netkitty.dev/download/windows/SHA256SUMS.sig
      # the pinned key as PEM: see "The key" below
      base64 -d < SHA256SUMS.sig > sig.bin
      openssl pkeyutl -verify -pubin -inkey netkitty-update.pem -rawin -in SHA256SUMS -sigfile sig.bin
      shasum -a 256 -c SHA256SUMS

- **No Authenticode signature.** We have no code-signing certificate, so Windows SmartScreen
  warns on the first start of `NetKitty-Setup.exe` and `NetKitty-Portable.exe`: «Система
  Windows защитила ваш компьютер». Click «Подробнее» (More info), then «Выполнить в любом
  случае» (Run anyway). After that it doesn't ask again for that file. Updates installed by
  Velopack don't trigger it. To skip it, unblock the downloaded file first: right-click →
  Properties → tick «Разблокировать» (Unblock) → OK. A certificate (an OV or EV code-signing
  certificate, or Azure Trusted Signing) would remove the warning. `vpk pack` takes
  `--signParams` or `--azureTrustedSignFile` when there is one.

**Ed25519 in .NET.** .NET 10 has no Ed25519 in `System.Security.Cryptography`; it has ML-DSA,
but no EdDSA type. So:

- We use **BouncyCastle.Cryptography 2.6.2** (MIT, pure managed, no native code), pinned, in
  `NetKitty.Logic` only, for `Ed25519Signer` verification.
- NSec was rejected: it wraps native libsodium, one more native DLL per runtime, and awkward
  in the portable exe.
- Writing our own Ed25519 was ruled out: we don't hand-roll crypto.

Signing happens on the Mac with OpenSSL 3 (`pkeyutl -sign -rawin`, pure Ed25519, RFC 8032).
A test checks that an openssl-made signature (a throwaway key) verifies in C#.

## The key

- **The private key.** `netkitty-windows/.update-key`, on the Mac only: PEM PKCS#8, mode 600.
  - It is in `.gitignore`, and in `.git/info/exclude` for every worktree. Never commit it, and
    never print or copy it into a chat or log.
  - Keep an offline backup, for example in a password manager. If it is lost, no installed
    copy can be updated again until users reinstall a release that pins a new key.
- **The public key.** `UpdateChannel.PublicKeys` holds it as raw 32 bytes in base64. To get it
  from the private key:

      openssl pkey -in .update-key -pubout -outform DER | tail -c 32 | base64

  As a PEM, for `openssl -verify`:

      openssl pkey -in .update-key -pubout > netkitty-update.pem

- **Creating it.** This was done once, 2026-12-06:

      (umask 077; openssl genpkey -algorithm ed25519 -out .update-key)

## Publishing a release

    scripts/publish-windows.sh 1.0.1

It needs:

- a clean tree, because the PC builds `HEAD`;
- the key: `.update-key` in the repo root, or `NETKITTY_UPDATE_KEY=/path/to/.update-key`;
- OpenSSL 3 (`brew install openssl@3`);
- ssh to the PC (`netkitty_pc`) and to the server (`netkitty_deploy`).

What it does:

1. **Checks.**
   - The version is `major.minor.patch` and newer than the published one.
   - The key has mode 600, and its public half is pinned in `UpdateChannel.cs`.
   - The server has at least 15 GB free. `netkitty-diskguard` stops the service below 10 GB.
   - The server's current feed verifies against the pinned key and doesn't already list this
     version: a version is never published twice.
2. **Builds on the PC.**
   - It sends a git bundle of `HEAD` to `C:\nk\ota\build` (clean checkout).
   - It runs `scripts\package.ps1 -Version <v>` there. Before that, the current feed and the
     latest full package (checked against its hash) are put in the releases folder, so `vpk`
     makes a delta and merges the feed.
   - `vpk` is pinned as a local dotnet tool in `.config/dotnet-tools.json`, at the same version
     as the `Velopack` library.
3. **Checks and signs on the Mac.**
   - It fetches the results and checks that the published entries are unchanged and that every
     new package matches its hash.
   - It signs `releases.win.json` and `SHA256SUMS`, and writes `index.html`.
4. **Uploads.**
   - Everything goes to `.incoming-<v>` on the server first.
   - Then it is renamed into place: packages, installers, the signature, and the feed last.
     A check that falls between the last two renames fails once and is retried.
   - Then it checks the served feed over HTTPS.

The installers stay in `artifacts/windows-<v>/`. Re-running after a failure is safe, because
nothing counts as published until the signed feed names the version.

The version comes from the command line (`-p:Version`), and About shows it. Keep `<Version>` in
`src/NetKitty.App/NetKitty.App.csproj` at the last released version.

## Rotating the key

1. Make a new key, for example `.update-key.next`, as above.
2. Add its public key to `UpdateChannel.PublicKeys`, after the current one, and release that
   version signed with the **old** key. Installed copies now accept both keys.
3. Once most installs have updated, switch: move the old key away, rename the new one to
   `.update-key`, and put the new public key first in `PublicKeys` (the script checks that the
   key it signs with is pinned). Publish.
4. In a later release, remove the old public key.

**If the key leaked**, do 1–3 at once, and publish quickly. The leaked key can sign feeds
until installs have a release that no longer pins it. A copy that has not updated since
before step 2 never learns the new key. Such users have to reinstall from
`NetKitty-Setup.exe`.

## Server

On `download-server`, the `netkitty.dev` server block in `/etc/nginx/sites-available/netkitty.conf`
has one more location. It serves static files only, from `/var/www/netkitty-download/windows`:

- `location ^~ /download/windows/` with `alias`.
- `GET` and `HEAD` only, and no directory listing (`index.html` is the page).
- Its own MIME types: `.json` `application/json`, `.sig` `text/plain`, `.nupkg`
  `application/octet-stream`, `.exe` `application/vnd.microsoft.portable-executable`.
- Caching, through the `map $netkitty_download_cache`:
  - `*.nupkg`: `public, max-age=31536000, immutable`, because a version never changes;
  - everything else (the feed, its signature, the installers, the index): `no-cache`, so they
    are revalidated each time.

The config before this change is at `/root/nginx-backups/netkitty.conf.<date>`. To
undo it, copy that back, run `nginx -t`, then `systemctl reload nginx`. Never restart nginx.
Removing `/var/www/netkitty-download` removes the files.

Each release adds about 115 MB for its full package, plus a small delta. The installers are
replaced. To reclaim space, old full packages can be removed from the server once no install
is that old.
