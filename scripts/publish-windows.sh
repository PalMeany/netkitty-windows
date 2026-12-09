#!/usr/bin/env bash
# Publishes a NetKitty for Windows release: builds it on the Windows PC, signs the update feed
# here on the Mac, and uploads the static files to netkitty.dev/download/windows/.
#
#   scripts/publish-windows.sh 1.0.1
#
# 1. Checks: a major.minor.patch version, a clean tree at HEAD, the signing key (mode 600)
#    whose public half is the one pinned in UpdateChannel.cs, enough disk on the server, and
#    the server's current feed, which must verify against the pinned key and must not
#    already contain this version (a published version is never published again).
# 2. The PC: a git bundle of HEAD, then scripts\package.ps1 -Version there, with the current
#    feed and the latest full package beside it so that vpk makes a delta.
# 3. Here: fetches Setup, Portable, the new packages and the merged feed; checks that the
#    old entries are unchanged and that every new package matches its hash; signs
#    releases.win.json (ed25519, openssl pkeyutl -rawin) and SHA256SUMS; writes index.html.
# 4. The server: uploads to a staging folder, then renames into place, packages first and the
#    feed and its signature last. Then checks the result over HTTPS.
#
# Outputs stay in artifacts/windows-<version>/ (NetKitty-Setup.exe, NetKitty-Portable.exe).
# Re-running after a failed run is safe: nothing counts as published until the signed feed
# names the version.
#
# Environment: NETKITTY_UPDATE_KEY (default: .update-key in the repo root), NETKITTY_PC
# (ssh target, default user@windows-pc, key ~/.ssh/netkitty_pc), NETKITTY_SERVER (default
# root@download-server, key ~/.ssh/netkitty_deploy), ALLOW_DIRTY=1 to build HEAD of a dirty
# tree anyway. See docs/updates.md.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${1:-}"
KEY="${NETKITTY_UPDATE_KEY:-$ROOT/.update-key}"
PC="${NETKITTY_PC:-user@windows-pc}"
PC_KEY="${NETKITTY_PC_KEY:-$HOME/.ssh/netkitty_pc}"
SERVER="${NETKITTY_SERVER:-root@download-server}"
SERVER_KEY="${NETKITTY_SERVER_KEY:-$HOME/.ssh/netkitty_deploy}"
REMOTE_DIR=/var/www/netkitty-download/windows
BASE_URL=https://netkitty.dev/download/windows
PC_WORK='C:\nk\ota'
PACK_ID=NetKitty.App
MIN_FREE_GIB=15

say() { printf '[publish] %s\n' "$*"; }
fail() { printf '[publish] %s\n' "$*" >&2; exit 1; }
pc() { ssh -i "$PC_KEY" -o IdentitiesOnly=yes -o BatchMode=yes "$PC" "$@"; }
pc_scp() { scp -q -i "$PC_KEY" -o IdentitiesOnly=yes -o BatchMode=yes "$@"; }
srv() { ssh -i "$SERVER_KEY" -o IdentitiesOnly=yes -o BatchMode=yes "$SERVER" "$@"; }
srv_scp() { scp -q -i "$SERVER_KEY" -o IdentitiesOnly=yes -o BatchMode=yes "$@"; }

# --- 1. Checks -----------------------------------------------------------------------------
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail "usage: $0 <major.minor.patch>"

OPENSSL=""
for candidate in /opt/homebrew/opt/openssl@3/bin/openssl /opt/homebrew/bin/openssl /usr/local/opt/openssl@3/bin/openssl openssl; do
    if command -v "$candidate" >/dev/null 2>&1 && "$candidate" version 2>/dev/null | grep -Eq '^OpenSSL [3-9]'; then
        OPENSSL="$candidate"; break
    fi
done
[ -n "$OPENSSL" ] || fail "OpenSSL 3 or newer is needed for ed25519 (brew install openssl@3)"

[ -f "$KEY" ] || fail "no signing key at $KEY (docs/updates.md, 'The key')"
mode=$(stat -f '%Lp' "$KEY" 2>/dev/null || stat -c '%a' "$KEY")
[ "$mode" = "600" ] || [ "$mode" = "400" ] || fail "$KEY must be mode 600 (it is $mode)"
PUBKEY=$("$OPENSSL" pkey -in "$KEY" -pubout -outform DER | tail -c 32 | base64)
PINNED=$(grep -Eo '"[A-Za-z0-9+/]{43}="' "$ROOT/src/NetKitty.Logic/Updates/UpdateChannel.cs" | tr -d '"')
grep -qxF "$PUBKEY" <<<"$PINNED" || fail "the key at $KEY is not one UpdateChannel.cs pins"

cd "$ROOT"
if [ -n "$(git status --porcelain --untracked-files=no)" ] && [ "${ALLOW_DIRTY:-}" != "1" ]; then
    fail "the tree has uncommitted changes; commit them (the PC builds HEAD), or ALLOW_DIRTY=1"
fi
COMMIT=$(git rev-parse HEAD)

OUT="$ROOT/artifacts/windows-$VERSION"
WORK="$OUT/work"
rm -rf "$WORK"
mkdir -p "$WORK/prev" "$WORK/pc"

# The pinned key as a PEM, for openssl.
{
    echo '-----BEGIN PUBLIC KEY-----'
    { printf '\x30\x2a\x30\x05\x06\x03\x2b\x65\x70\x03\x21\x00'; printf '%s' "$PUBKEY" | base64 -d; } | base64
    echo '-----END PUBLIC KEY-----'
} > "$WORK/pinned.pem"

verify() { # verify <file> <base64 signature file>
    base64 -d < "$2" > "$WORK/sig.bin" 2>/dev/null || return 1
    "$OPENSSL" pkeyutl -verify -pubin -inkey "$WORK/pinned.pem" -rawin -in "$1" -sigfile "$WORK/sig.bin" >/dev/null 2>&1
}

free=$(srv "df -BG --output=avail $REMOTE_DIR | tail -1 | tr -dc 0-9")
[ "${free:-0}" -ge "$MIN_FREE_GIB" ] || fail "only ${free}G free on the server; netkitty-diskguard stops the service below 10G"
say "server: ${free}G free"

srv "test -d $REMOTE_DIR" || fail "$REMOTE_DIR is missing on the server (docs/updates.md, 'Server')"
if srv "test -f $REMOTE_DIR/releases.win.json"; then
    srv_scp "$SERVER:$REMOTE_DIR/releases.win.json" "$WORK/prev/releases.win.json"
    srv_scp "$SERVER:$REMOTE_DIR/releases.win.json.sig" "$WORK/prev/releases.win.json.sig" \
        || fail "the server's feed has no signature: fix the server before publishing"
    verify "$WORK/prev/releases.win.json" "$WORK/prev/releases.win.json.sig" \
        || fail "the server's feed does not verify against the pinned key: stop and look at the server"
fi

# What the published feed says: whether this version is in it, the newest version, and the
# newest full package (name and SHA-256) for the delta.
read -r PUBLISHED LATEST LATEST_FILE LATEST_SHA < <(python3 -I - "$WORK/prev/releases.win.json" "$VERSION" "$PACK_ID" <<'PY'
import json, sys, os
path, version, pack = sys.argv[1:4]
assets = json.load(open(path)).get("Assets", []) if os.path.exists(path) else []
def key(v): return tuple(int(x) for x in v.split("-")[0].split("."))
full = [a for a in assets if a.get("Type") == "Full" and a.get("PackageId") == pack]
published = any(a.get("Version") == version for a in assets)
newest = max(full, key=lambda a: key(a["Version"]), default=None)
print("yes" if published else "no",
      newest["Version"] if newest else "-",
      newest["FileName"] if newest else "-",
      newest["SHA256"] if newest else "-")
PY
)
[ "$PUBLISHED" = "yes" ] || [ "$PUBLISHED" = "no" ] || fail "can't read the server's feed"
[ "$PUBLISHED" = "no" ] || fail "$VERSION is already published; a version is never published twice"
if [ "$LATEST" != "-" ]; then
    python3 -I -c 'import sys; a,b=(tuple(map(int,v.split("."))) for v in sys.argv[1:]); sys.exit(0 if a>b else 1)' "$VERSION" "$LATEST" \
        || fail "$VERSION is not newer than the published $LATEST"
    say "published: $LATEST; fetching $LATEST_FILE for the delta"
    curl -fsS --retry 2 -o "$WORK/prev/$LATEST_FILE" "$BASE_URL/$LATEST_FILE"
    got=$(shasum -a 256 "$WORK/prev/$LATEST_FILE" | cut -d' ' -f1)
    [ "$(tr 'a-f' 'A-F' <<<"$got")" = "$(tr 'a-f' 'A-F' <<<"$LATEST_SHA")" ] || fail "$LATEST_FILE on the server does not match its feed"
else
    say "nothing published yet: $VERSION is the first release"
fi

# --- 2. Build on the PC --------------------------------------------------------------------
say "PC: building $COMMIT as $VERSION"
git bundle create "$WORK/src.bundle" HEAD >/dev/null 2>&1
cat > "$WORK/release.ps1" <<'PS1'
param([string]$Work, [string]$Commit, [string]$Version)
# Continue: under Stop, Windows PowerShell turns a native tool's stderr into a terminating error.
$ErrorActionPreference = 'Continue'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$src = Join-Path $Work 'build'
$bundle = Join-Path $Work 'src.bundle'
$out = Join-Path $Work "out\$Version"
# Not named Git: PowerShell names are case-insensitive, and it would call itself.
function Invoke-Git { & git.exe @args 2>&1 | Out-Null; if ($LASTEXITCODE -ne 0) { throw "git $args failed" } }
if (-not (Test-Path (Join-Path $src '.git'))) { Invoke-Git clone -q --no-checkout $bundle $src }
Set-Location $src
Invoke-Git fetch -q $bundle "+HEAD:refs/remotes/bundle/HEAD"
Invoke-Git checkout -q --force --detach $Commit
Invoke-Git clean -q -ffdx -e Vendor/
New-Item -ItemType Directory -Force Vendor\native | Out-Null
Copy-Item 'C:\nk\platform\Vendor\native\netkitty_ffi.dll' Vendor\native\ -Force
# Only this version's output is kept on the PC.
Get-ChildItem (Join-Path $Work 'out') -Directory -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
New-Item -ItemType Directory -Force "$out\releases" | Out-Null
Get-ChildItem (Join-Path $Work 'prev') -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'releases.win.json.sig' } |
    Copy-Item -Destination "$out\releases"
& powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package.ps1 -Version $Version -ReleasesDir "$out\releases" 2>&1 |
    ForEach-Object { "$_" } | Where-Object { $_ -match '^\[package\]|INF\]|WRN\]|ERR\]|error' }
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item artifacts\NetKitty-Setup.exe, artifacts\NetKitty-Portable.exe $out
'PC-OK'
PS1
pc "New-Item -ItemType Directory -Force '$PC_WORK\\prev' | Out-Null; Remove-Item '$PC_WORK\\prev\\*' -Force -ErrorAction SilentlyContinue" >/dev/null
pc_scp "$WORK/src.bundle" "$WORK/release.ps1" "$PC:${PC_WORK//\\//}/"
for f in "$WORK"/prev/*; do [ -e "$f" ] && pc_scp "$f" "$PC:${PC_WORK//\\//}/prev/"; done
pc "powershell -NoProfile -ExecutionPolicy Bypass -File '$PC_WORK\\release.ps1' -Work '$PC_WORK' -Commit $COMMIT -Version $VERSION" | tee "$WORK/pc.log" | sed 's/^/[pc] /'
grep -q '^PC-OK' "$WORK/pc.log" || fail "the PC build failed (see $WORK/pc.log)"

# --- 3. Fetch, check, sign -----------------------------------------------------------------
PCOUT="${PC_WORK//\\//}/out/$VERSION"
pc_scp "$PC:$PCOUT/NetKitty-Setup.exe" "$PC:$PCOUT/NetKitty-Portable.exe" "$PC:$PCOUT/releases/releases.win.json" "$WORK/pc/"
NEW_FILES=$(python3 -I - "$WORK/pc/releases.win.json" "$WORK/prev/releases.win.json" "$VERSION" <<'PY'
import json, sys, os
new_path, old_path, version = sys.argv[1:4]
new = json.load(open(new_path))["Assets"]
old = json.load(open(old_path))["Assets"] if os.path.exists(old_path) else []
key = lambda a: (a["FileName"])
newmap = {key(a): a for a in new}
for a in old:
    # vpk lists only what is in its folder (the latest full package): older entries it does
    # not know are kept as published, below. One it lists must be unchanged.
    if key(a) in newmap and newmap[key(a)] != a:
        sys.exit(f"vpk changed the published entry {a['FileName']}")
added = [a for a in new if key(a) not in {key(o) for o in old}]
if not added or any(a["Version"] != version for a in added):
    sys.exit(f"the new feed entries are not all {version}: {[a['FileName'] for a in added]}")
if not any(a["Type"] == "Full" for a in added):
    sys.exit("no full package for the new version")
# The merged feed: everything published before, as it was, then the new version.
feed = json.load(open(new_path))
feed["Assets"] = old + added
json.dump(feed, open(new_path, "w"), indent=2)
print(" ".join(a["FileName"] for a in added))
PY
) || fail "the feed vpk made is not what was expected"
for f in $NEW_FILES; do
    pc_scp "$PC:$PCOUT/releases/$f" "$WORK/pc/"
    want=$(python3 -I -c 'import json,sys; print(next(a["SHA256"] for a in json.load(open(sys.argv[1]))["Assets"] if a["FileName"]==sys.argv[2]))' "$WORK/pc/releases.win.json" "$f")
    got=$(shasum -a 256 "$WORK/pc/$f" | cut -d' ' -f1)
    [ "$(tr 'a-f' 'A-F' <<<"$got")" = "$(tr 'a-f' 'A-F' <<<"$want")" ] || fail "$f does not match its feed entry"
    say "package: $f ($(du -h "$WORK/pc/$f" | cut -f1))"
done

STAGE="$OUT/upload"
rm -rf "$STAGE"; mkdir -p "$STAGE"
for f in $NEW_FILES; do mv "$WORK/pc/$f" "$STAGE/"; done
cp "$WORK/pc/NetKitty-Setup.exe" "$WORK/pc/NetKitty-Portable.exe" "$STAGE/"
cp "$WORK/pc/releases.win.json" "$STAGE/"

sign() { # sign <file>: writes <file>.sig, one line of base64
    "$OPENSSL" pkeyutl -sign -inkey "$KEY" -rawin -in "$1" -out "$WORK/sig.raw"
    base64 < "$WORK/sig.raw" | tr -d '\n' > "$1.sig"; echo >> "$1.sig"
    rm -f "$WORK/sig.raw"
    verify "$1" "$1.sig" || fail "the signature just made for $(basename "$1") does not verify"
}
(cd "$STAGE" && shasum -a 256 NetKitty-Setup.exe NetKitty-Portable.exe > SHA256SUMS)
sign "$STAGE/releases.win.json"
sign "$STAGE/SHA256SUMS"
setup_mb=$(du -m "$STAGE/NetKitty-Setup.exe" | cut -f1)
portable_mb=$(du -m "$STAGE/NetKitty-Portable.exe" | cut -f1)
cat > "$STAGE/index.html" <<HTML
<!doctype html>
<html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>NetKitty для Windows</title>
<style>body{font:16px/1.5 system-ui,sans-serif;max-width:40rem;margin:3rem auto;padding:0 1rem}a{color:#0f8a7e}code{font-size:.9em}</style>
</head><body>
<h1>NetKitty $VERSION для Windows</h1>
<ul>
<li><a href="NetKitty-Setup.exe">NetKitty-Setup.exe</a> (${setup_mb} МБ): установка без прав администратора, обновляется сама.</li>
<li><a href="NetKitty-Portable.exe">NetKitty-Portable.exe</a> (${portable_mb} МБ): один файл, без установки; данные в папке NetKitty-Data рядом.</li>
</ul>
<p>Windows 10 2004+ или Windows 11, x64. Сборка не подписана сертификатом издателя: если SmartScreen
покажет «Система Windows защитила ваш компьютер», нажмите «Подробнее» → «Выполнить в любом случае».</p>
<p>Как установить, где данные, как удалить: <a href="README-windows.txt">README-windows.txt</a>.</p>
<p>Контрольные суммы: <a href="SHA256SUMS">SHA256SUMS</a> (подпись ed25519: <a href="SHA256SUMS.sig">SHA256SUMS.sig</a>).</p>
</body></html>
HTML
# CRLF, so that every Notepad shows it right.
perl -pe 's/\r?\n/\r\n/' "$ROOT/packaging/README-windows.txt" > "$STAGE/README-windows.txt"
cp "$STAGE/NetKitty-Setup.exe" "$STAGE/NetKitty-Portable.exe" "$OUT/"

# --- 4. Upload -----------------------------------------------------------------------------
INCOMING="$REMOTE_DIR/.incoming-$VERSION"
say "uploading to $SERVER:$INCOMING"
srv "rm -rf '$INCOMING' && install -d -m 755 '$INCOMING'"
rsync -rt -e "ssh -i $SERVER_KEY -o IdentitiesOnly=yes -o BatchMode=yes" "$STAGE/" "$SERVER:$INCOMING/"
# Packages first, then the installers and the index, then the signature and the feed.
srv "set -e; cd '$INCOMING'
chown root:root ./* && chmod 644 ./*
sha256sum -c --quiet SHA256SUMS
for f in $NEW_FILES; do mv -f \"\$f\" '$REMOTE_DIR/'; done
for f in NetKitty-Setup.exe NetKitty-Portable.exe SHA256SUMS SHA256SUMS.sig README-windows.txt index.html; do mv -f \"\$f\" '$REMOTE_DIR/'; done
mv -f releases.win.json.sig '$REMOTE_DIR/' && mv -f releases.win.json '$REMOTE_DIR/'
cd / && rmdir '$INCOMING'"

# --- 5. Check over HTTPS -------------------------------------------------------------------
curl -fsS "$BASE_URL/releases.win.json" -o "$WORK/served.json"
curl -fsS "$BASE_URL/releases.win.json.sig" -o "$WORK/served.sig"
cmp -s "$WORK/served.json" "$STAGE/releases.win.json" || fail "the served feed is not the one just signed"
verify "$WORK/served.json" "$WORK/served.sig" || fail "the served feed does not verify"
for f in NetKitty-Setup.exe NetKitty-Portable.exe $NEW_FILES; do
    code=$(curl -sS -o /dev/null -w '%{http_code}' -I "$BASE_URL/$f")
    [ "$code" = "200" ] || fail "$BASE_URL/$f answers $code"
done
# The copies that went up are no longer needed here; the installers stay in $OUT.
rm -rf "$STAGE" "$WORK/pc" "$WORK/prev" "$WORK/src.bundle"
say "published NetKitty $VERSION ($COMMIT)"
say "  $BASE_URL/NetKitty-Setup.exe"
say "  $BASE_URL/NetKitty-Portable.exe"
say "  local copies: $OUT"
