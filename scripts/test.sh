#!/usr/bin/env bash
# Runs the logic and core tests on the Mac against the Mac build of the core.
# Run scripts/build-core.sh first (once, and after the core moves).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -f "$ROOT/Vendor/native/libnetkitty_ffi.dylib" ] || { echo "run scripts/build-core.sh first" >&2; exit 1; }
dotnet test "$ROOT/tests/NetKitty.Tests" "$@"
