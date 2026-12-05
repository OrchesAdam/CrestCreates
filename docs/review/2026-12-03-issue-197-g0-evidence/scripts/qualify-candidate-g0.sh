#!/usr/bin/env bash
# G0-2: independent package consumption qualification on net11 host.
# Package content assertions + JIT run + locked restore + native publish/run + ELF magic.
set -euo pipefail
source "$(dirname "$0")/env.sh"
LOG_DIR="$P0_DIR/g0-logs"
mkdir -p "$LOG_DIR"
cd "$P0_DIR/candidate-consumer-g0"

fail() { echo "QUALIFY_CANDIDATE_G0_FAILED: $*" >&2; exit 1; }
require_marker() { grep -Fxq "$2" "$1" || fail "missing marker '$2' in $(basename "$1")"; }
elf_ok() {
    file "$1" | grep -q 'ELF 64-bit' || fail "not ELF 64-bit: $1"
    [ "$(head -c4 "$1" | od -An -tx1 | tr -d ' \n')" = "7f454c46" ] || fail "bad ELF magic: $1"
}

sha256sum "$P0_DIR"/feed-g0/*.nupkg > "$LOG_DIR/candidate-g0-package-sha256.txt"
python "$P0_DIR/check-packages-g0.py" > "$LOG_DIR/candidate-g0-package-contents.log" 2>&1 \
    || fail "package content assertions"
cp "$LOG_DIR/candidate-g0-package-contents.log" "$LOG_DIR/candidate-g0-package-contents.verify.log"

dotnet build Consumer.csproj -c Release > "$LOG_DIR/candidate-g0-jit-build.log" 2>&1 || fail "JIT build exit"
dotnet bin/Release/net11.0/Consumer.dll > "$LOG_DIR/candidate-g0-jit.log" 2>&1 || fail "JIT run exit"
require_marker "$LOG_DIR/candidate-g0-jit.log" P0_PACKAGE_POSTGRESQL_OK

dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/candidate-consumer-g0-native" \
    > "$LOG_DIR/candidate-g0-native-publish.log" 2>&1 || fail "native publish exit"
dotnet restore Consumer.csproj -r linux-x64 -p:PublishAot=true -p:PublishTrimmed=true \
    --locked-mode > "$LOG_DIR/candidate-g0-locked-restore.log" 2>&1 || fail "locked restore"
dotnet msbuild Consumer.csproj -getItem:CompilerVisibleProperty \
    > "$LOG_DIR/candidate-g0-imported-build-items.log" 2>&1 || fail "msbuild getItem"
grep -q PalORMTargetDialects "$LOG_DIR/candidate-g0-imported-build-items.log" || fail "buildTransitive import missing"

elf_ok "$P0_DIR/candidate-consumer-g0-native/Consumer"
sha256sum "$P0_DIR/candidate-consumer-g0-native/Consumer" > "$LOG_DIR/candidate-g0-native-sha256.txt"
"$P0_DIR/candidate-consumer-g0-native/Consumer" > "$LOG_DIR/candidate-g0-native.log" 2>&1 || fail "native run exit"
require_marker "$LOG_DIR/candidate-g0-native.log" P0_PACKAGE_POSTGRESQL_OK

echo CANDIDATE_G0_OK
