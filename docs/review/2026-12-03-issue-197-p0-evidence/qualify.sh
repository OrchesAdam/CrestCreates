#!/usr/bin/env bash
set -uo pipefail
source "$(dirname "$0")/env.sh"
[[ -f "$P0_DIR/sdk/.ready" ]] || exit 3
cd "$P0_DIR/fork" || exit 1
run() {
    local name=$1
    shift
    "$@" > "$P0_DIR/logs/$name.log" 2>&1
    local status=$?
    printf '%s %s\n' "$name" "$status" | tee -a "$P0_DIR/logs/status.tsv"
    return "$status"
}
run sdk dotnet --info || exit 1
run compiler dotnet "$P0_DIR/sdk/sdk/11.0.100/Roslyn/bincore/csc.dll" -version
(cd "$P0_DIR/inherited" && run inherited-build dotnet build PalORM.ci.slnf -c Release -m:4) &
inherit=$!
for part in Core PostgreSql SourceGen; do
    run "pack-$part" dotnet pack "src/PalORM.$part" -c Release \
        -o "$P0_DIR/feed" -p:PackageVersion=7.1.0-p0.6360a997 || break
done
if [[ -f "$P0_DIR/feed/PalORM.SourceGen.7.1.0-p0.6360a997.nupkg" ]]; then
    cd "$P0_DIR/consumer" || exit 1
    sha256sum "$P0_DIR"/feed/*.nupkg > "$P0_DIR/logs/package-sha256.txt"
    run consumer-net10-runtime-red dotnet restore Consumer.csproj -p:TargetFramework=net10.0 \
        -p:NuGetLockFilePath="$P0_DIR/logs/net10.packages.lock.json"
    if run consumer-build dotnet build Consumer.csproj -c Release; then
        python - <<'PY' > "$P0_DIR/logs/consumer-package-graph.log"
import json
assets = json.load(open("obj/project.assets.json"))
for key, record in sorted(assets["libraries"].items()):
    print(record["type"], key, record.get("sha512", "-"))
    assert record["type"] == "package"
    assert not key.lower().startswith(("microsoft.entityframeworkcore", "freesql", "sqlsugar"))
for key in ("PalORM.Core", "PalORM.PostgreSql", "PalORM.SourceGen"):
    record=assets["libraries"][key+"/7.1.0-p0.6360a997"]
    assert record["type"] == "package"
PY
        run consumer-jit dotnet bin/Release/net11.0/Consumer.dll
        for case in external-connection same-session-rollback expired-transaction; do
            run "probe-$case" dotnet bin/Release/net11.0/Consumer.dll "$case"
        done
    fi
    if run consumer-native-publish dotnet publish Consumer.csproj -c Release -r linux-x64 \
        --self-contained true -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/native"; then
        run consumer-native-file file "$P0_DIR/native/Consumer"
        run consumer-native "$P0_DIR/native/Consumer"
        run consumer-native-expired "$P0_DIR/native/Consumer" expired-transaction
        run consumer-native-external-red "$P0_DIR/native/Consumer" external-connection
    fi
fi
cd "$P0_DIR/inherited" || exit 1
if wait "$inherit"; then
    run inherited-core dotnet run --project test/PalORM.Core.Tests -c Release --no-build &
    core=$!
    run inherited-sourcegen dotnet run --project test/PalORM.SourceGen.Tests -c Release --no-build &
    sourcegen=$!
    if [[ -n "${PALORM_MYSQL_CONNECTION:-}" ]]; then
        run inherited-integration dotnet run --project test/PalORM.Integration.Tests -c Release --no-build &
    fi
    wait "$core" "$sourcegen"
    wait
fi
