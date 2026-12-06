#!/usr/bin/env bash
# Builds netkitty-ffi for this Mac, regenerates the C# bindings from it, and puts the dylib
# where the tests load it. The bindings are the same on every OS; the Windows DLL is built
# on Windows by scripts/build-core.ps1.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CORE="${NETKITTY_CORE_DIR:-$ROOT/../netkitty-core}"
BINDGEN="${UNIFFI_BINDGEN_CS:-uniffi-bindgen-cs}"
# Stripping on recent macOS leaves a dylib dyld refuses ("mis-aligned LINKEDIT"); the Mac
# build is only for tests, so keep the symbols.
(cd "$CORE" && CARGO_PROFILE_RELEASE_STRIP=false cargo build -p netkitty-ffi --release --lib)
LIB="$CORE/target/release/libnetkitty_ffi.dylib"
mkdir -p "$ROOT/Vendor/native"
cp "$LIB" "$ROOT/Vendor/native/"
(cd "$CORE" && "$BINDGEN" --library "$LIB" --config "$ROOT/uniffi.toml" --out-dir "$ROOT/src/NetKitty.Core/Ffi")
# uniffi-bindgen-cs 0.12.1 writes `= string.Empty` as a default parameter value, which C#
# refuses (not a compile-time constant).
sed -i.bak 's/ = string\.Empty$/ = ""/' "$ROOT/src/NetKitty.Core/Ffi/netkitty_ffi.cs" && rm "$ROOT/src/NetKitty.Core/Ffi/netkitty_ffi.cs.bak"
git -C "$CORE" rev-parse HEAD > "$ROOT/CORE_COMMIT"
echo "bindings and dylib match netkitty-core $(cut -c1-7 "$ROOT/CORE_COMMIT")"
