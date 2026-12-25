#!/bin/bash
# Build the host compiler with a stable executable name for content hashing.
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
KIND=${1:-simulator}
if (( $# )); then shift; fi
MANAGED=$ROOT/build/ios/$KIND/GameData/Data/Managed
if [[ $# -gt 0 && $1 != --* ]]; then
  MANAGED=$1
  shift
fi
case "$KIND" in
 simulator) SDK=iphonesimulator; TARGET=arm64-apple-ios15.0-simulator ;;
 device) SDK=iphoneos; TARGET=arm64-apple-ios15.0 ;;
 *) echo 'usage: build-aot.sh [simulator|device] [Managed directory] [--aot-mod|--no-aot-mod]' >&2; exit 2 ;;
esac
MANAGED=$(cd "$MANAGED" && pwd)
HOST_MONO=$ROOT/build/mono-host-aot-arm64
[ -f "$HOST_MONO/lib/libmonoboehm-2.0.a" ] || { echo 'Run bash runtime/mono/build.sh host-aot first' >&2; exit 1; }
mkdir -p "$ROOT/build/tools"
TMP=$(mktemp -d "$ROOT/build/tools/host.XXXXXX")
trap 'rm -rf "$TMP"' EXIT
COMPILER=$TMP/mono-aot
xcrun --sdk macosx clang -target arm64-apple-macos11.0 -isysroot "$(xcrun --sdk macosx --show-sdk-path)" \
  "$ROOT/runtime/mono/aot-host/main.c" \
  -Wl,-force_load,"$HOST_MONO/lib/libmonoboehm-2.0.a" \
  -framework CoreFoundation -framework Foundation -framework Security -framework GSS \
  -lz -liconv -lc++ -lobjc -Wl,-export_dynamic -o "$COMPILER"
python3 "$ROOT/tools/mono_aot.py" "$KIND" "$MANAGED" "$COMPILER" "$SDK" "$TARGET" "$@"
