#!/usr/bin/env bash
# G0-2: composition re-run on net11 Crest contracts + frozen crest.1 packages.
# Assertions: exit code + per-run sentinel in this run's log + ELF magic for native.
set -euo pipefail
source "$(dirname "$0")/env.sh"
export PALORM_PG_CONNECTION="${PALORM_PG_CONNECTION/Database=palorm;/Database=palorm_composition;}"
LOG_DIR="$P0_DIR/g0-logs"
mkdir -p "$LOG_DIR"
cd "$P0_DIR/composition-g0"

fail() { echo "QUALIFY_COMPOSITION_G0_FAILED: $*" >&2; exit 1; }
require_marker() { # file marker
    grep -Fxq "$2" "$1" || fail "missing marker '$2' in $(basename "$1")"
}
elf_ok() {
    file "$1" | grep -q 'ELF 64-bit' || fail "not ELF 64-bit: $1"
    [ "$(head -c4 "$1" | od -An -tx1 | tr -d ' \n')" = "7f454c46" ] || fail "bad ELF magic: $1"
}

dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=false -p:PublishTrimmed=true -o "$P0_DIR/composition-g0-trim" \
    > "$LOG_DIR/composition-g0-trim-publish.log" 2>&1 || fail "trim publish exit"
"$P0_DIR/composition-g0-trim/Consumer" > "$LOG_DIR/composition-g0-trim.log" 2>&1 || fail "trim run exit"
require_marker "$LOG_DIR/composition-g0-trim.log" P0_CREST_NET11_CONTRACT_AND_GENERATOR_OK
require_marker "$LOG_DIR/composition-g0-trim.log" P0_PACKAGE_POSTGRESQL_OK

dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/composition-g0-native" \
    > "$LOG_DIR/composition-g0-native-publish.log" 2>&1 || fail "native publish exit"
elf_ok "$P0_DIR/composition-g0-native/Consumer"
"$P0_DIR/composition-g0-native/Consumer" > "$LOG_DIR/composition-g0-native.log" 2>&1 || fail "native run exit"
require_marker "$LOG_DIR/composition-g0-native.log" P0_CREST_NET11_CONTRACT_AND_GENERATOR_OK
require_marker "$LOG_DIR/composition-g0-native.log" P0_PACKAGE_POSTGRESQL_OK

echo COMPOSITION_G0_OK
