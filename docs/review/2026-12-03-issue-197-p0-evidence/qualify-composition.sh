#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/env.sh"
export PALORM_PG_CONNECTION="${PALORM_PG_CONNECTION/Database=palorm;/Database=palorm_composition;}"
cd "$P0_DIR/crest-contracts"
crest_dotnet=/home/orches/.dotnet/dotnet
"$crest_dotnet" build src/Core/CrestCreates.Core.Abstractions -c Release > "$P0_DIR/logs/crest-core-net10.log" 2>&1
"$crest_dotnet" build src/Tooling/CrestCreates.CodeGenerator -c Release > "$P0_DIR/logs/crest-generator.log" 2>&1
cd "$P0_DIR/composition"
dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=false -p:PublishTrimmed=true -o "$P0_DIR/composition-trim" \
    > "$P0_DIR/logs/composition-trim-publish.log" 2>&1
"$P0_DIR/composition-trim/Consumer" > "$P0_DIR/logs/composition-trim.log" 2>&1
grep -Fxq P0_CREST_NET10_CONTRACT_AND_GENERATOR_OK "$P0_DIR/logs/composition-trim.log"
grep -Fxq P0_PACKAGE_POSTGRESQL_OK "$P0_DIR/logs/composition-trim.log"
dotnet publish Consumer.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/composition-native" \
    > "$P0_DIR/logs/composition-native-publish.log" 2>&1
file "$P0_DIR/composition-native/Consumer" > "$P0_DIR/logs/composition-native-file.log"
grep -q 'ELF 64-bit' "$P0_DIR/logs/composition-native-file.log"
[[ "$(head -c4 "$P0_DIR/composition-native/Consumer" | od -An -tx1 | tr -d ' \n')" == "7f454c46" ]]
"$P0_DIR/composition-native/Consumer" > "$P0_DIR/logs/composition-native.log" 2>&1
grep -Fxq P0_CREST_NET10_CONTRACT_AND_GENERATOR_OK "$P0_DIR/logs/composition-native.log"
grep -Fxq P0_PACKAGE_POSTGRESQL_OK "$P0_DIR/logs/composition-native.log"
