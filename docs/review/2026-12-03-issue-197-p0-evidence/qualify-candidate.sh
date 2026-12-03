#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/env.sh"
if [[ "${1:-}" != "--reuse-packages" ]]; then
    cd "$P0_DIR/candidate"
    for part in Core PostgreSql SourceGen; do
        dotnet pack "src/PalORM.$part" -c Release -o "$P0_DIR/candidate-feed" \
            -p:PackageVersion=7.1.0-p0.6360a997 > "$P0_DIR/logs/candidate-pack-$part.log" 2>&1
    done
fi
cd "$P0_DIR/candidate-consumer"
sha256sum "$P0_DIR"/candidate-feed/*.nupkg > "$P0_DIR/logs/candidate-package-sha256.txt"
python "$P0_DIR/check-packages.py" > "$P0_DIR/logs/candidate-package-contents.log"
dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/candidate-native" \
    > "$P0_DIR/logs/candidate-native-publish.log" 2>&1
dotnet restore Consumer.csproj -r linux-x64 -p:PublishAot=true -p:PublishTrimmed=true \
    --locked-mode > "$P0_DIR/logs/candidate-locked-restore.log" 2>&1
dotnet msbuild Consumer.csproj -getItem:CompilerVisibleProperty > "$P0_DIR/logs/candidate-imported-build-items.log"
grep -q PalORMTargetDialects "$P0_DIR/logs/candidate-imported-build-items.log"
file "$P0_DIR/candidate-native/Consumer" > "$P0_DIR/logs/candidate-native-file.log"
grep -q 'ELF 64-bit' "$P0_DIR/logs/candidate-native-file.log"
[[ "$(head -c4 "$P0_DIR/candidate-native/Consumer" | od -An -tx1 | tr -d ' \n')" == "7f454c46" ]]
"$P0_DIR/candidate-native/Consumer" > "$P0_DIR/logs/candidate-native.log" 2>&1
grep -Fxq P0_PACKAGE_POSTGRESQL_OK "$P0_DIR/logs/candidate-native.log"
