#!/usr/bin/env bash
# Runs a live driver on the Windows PC's desktop and fetches its screenshots to this Mac.
#
#   scripts/live/run-live.sh <driver.ps1> [run-id] [-- driver args...]
#   scripts/live/run-live.sh --check          # who is at the console, is it locked
#   scripts/live/run-live.sh --probe          # also what is in front (a hidden guard-only task)
#
# Copies scripts/live/* and the driver to C:\nk\live\scripts, runs run-interactive.ps1 over
# ssh (which runs the driver hidden on the interactive desktop through a one-shot scheduled
# task, wscript and conhost --headless; NetKitty starts minimized and never activated), then
# copies C:\nk\live\out\<run-id>\{*.png,*.skipped.txt,log.txt,tree.txt} to
# ~/netkitty-shots/<run-id>/. Nothing is sent to this Mac's screen.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HOST="${PC_HOST:-$(/tmp/nkwin/pc.sh || true)}"
[ -n "$HOST" ] || { echo "the PC does not answer ssh" >&2; exit 2; }
KEY="${PC_KEY:-$HOME/.ssh/netkitty_pc}"
SSH=(ssh -i "$KEY" -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=30 "${PC_USER:-user}@$HOST")
SCP=(scp -q -i "$KEY" -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=10)
SHOTS="${NK_SHOTS:-$HOME/netkitty-shots}"

"${SSH[@]}" 'New-Item -ItemType Directory -Force C:\nk\live\scripts, C:\nk\live\out | Out-Null' >/dev/null
"${SCP[@]}" "$HERE"/*.psm1 "$HERE"/*.ps1 "${PC_USER:-user}@$HOST:C:/nk/live/scripts/"

if [ "${1:-}" = "--check" ]; then
  exec "${SSH[@]}" 'powershell -NoProfile -ExecutionPolicy Bypass -File C:\nk\live\scripts\run-interactive.ps1 -CheckOnly'
fi
if [ "${1:-}" = "--probe" ]; then
  exec "${SSH[@]}" "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\nk\\live\\scripts\\run-interactive.ps1 -ProbeForeground -RunId probe-$(date +%H%M%S)"
fi

DRIVER="${1:?usage: run-live.sh <driver.ps1> [run-id] [-- driver args]}"; shift
RUN="${1:-$(basename "$DRIVER" .ps1)-$(date +%Y%m%d-%H%M%S)}"; [ $# -gt 0 ] && shift
[ "${1:-}" = "--" ] && shift
ARGS="$*"
case "$RUN" in *[!A-Za-z0-9._-]*) echo "run id: letters, digits, . _ - only" >&2; exit 2;; esac
"${SCP[@]}" "$DRIVER" "${PC_USER:-user}@$HOST:C:/nk/live/scripts/"
NAME="$(basename "$DRIVER")"

set +e
# An empty -DriverArgs '' reaches PowerShell as a missing argument; leave it out then.
EXTRA=""; [ -n "$ARGS" ] && EXTRA="-DriverArgs '$ARGS'"
# The driver does not run while a fullscreen app (a game) is in front. NK_ALLOW_FULLSCREEN=1
# runs it anyway, still minimized and unfocused; only when the owner has agreed.
[ "${NK_ALLOW_FULLSCREEN:-}" = 1 ] && EXTRA="$EXTRA -AllowFullscreen"
# NK_LIVE_NORMAL=1: a visible run (NetKitty maximized, in front, keys sent to it), only with
# the owner's permission. A game stops it: exit 6.
[ "${NK_LIVE_NORMAL:-}" = 1 ] && EXTRA="$EXTRA -Normal"
"${SSH[@]}" "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\nk\\live\\scripts\\run-interactive.ps1 -Driver C:\\nk\\live\\scripts\\$NAME -RunId $RUN $EXTRA"
CODE=$?
set -e

mkdir -p "$SHOTS/$RUN"
for pattern in '*.png' '*.skipped.txt' log.txt 'tree*.txt' results.txt; do
  "${SCP[@]}" "${PC_USER:-user}@$HOST:C:/nk/live/out/$RUN/$pattern" "$SHOTS/$RUN/" 2>/dev/null || true
done
echo "fetched to $SHOTS/$RUN:"; ls -1 "$SHOTS/$RUN" | sed 's/^/  /'
exit $CODE
