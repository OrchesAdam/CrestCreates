#!/usr/bin/env bash
# Rerun entry for the P0 baseline. Every required step is checked against its
# expected exit status (negative controls are non-zero by design) and the
# script exits non-zero with a named summary if any required step deviated.
# Expected REDs: consumer-net10-runtime-red=1 (cross-TFM restore rejected),
# probe-external-connection=10, consumer-native-external-red=10 (borrowed live
# external transaction rejected). Everything else expects 0.
set -uo pipefail
source "$(dirname "$0")/env.sh"

stamp="$P0_DIR/logs/status.tsv"
failures=()
last_status=0

record() {
    local name=$1 status=$2
    printf '%s %s\n' "$name" "$status" | tee -a "$stamp"
    last_status=$status
}

run() {
    local name=$1
    shift
    "$@" > "$P0_DIR/logs/$name.log" 2>&1
    local status=$?
    record "$name" "$status"
    return "$status"
}

# require <name> <expected-status> <command...>
require() {
    local name=$1 expected=$2
    shift 2
    run "$name" "$@"
    if [[ "$last_status" -ne "$expected" ]]; then
        failures+=("$name expected=$expected actual=$last_status")
    fi
    return 0
}

skip_required() {
    local name=$1 reason=$2
    failures+=("$name not executed: $reason")
}

finish() {
    if (( ${#failures[@]} )); then
        printf 'QUALIFY_FAILED\n' >&2
        local item
        for item in "${failures[@]}"; do
            printf '  - %s\n' "$item" >&2
        done
        exit 1
    fi
    echo 'QUALIFY_OK'
    exit 0
}

if [[ ! -f "$P0_DIR/sdk/.ready" ]]; then
    echo "P0 SDK not prepared: $P0_DIR/sdk/.ready missing" >&2
    exit 3
fi
cd "$P0_DIR/fork" || exit 1

require sdk 0 dotnet --info
require compiler 0 dotnet "$P0_DIR/sdk/sdk/11.0.100/Roslyn/bincore/csc.dll" -version

(cd "$P0_DIR/inherited" && run inherited-build dotnet build PalORM.ci.slnf -c Release -m:4) &
inherit_pid=$!

pack_failed=0
for part in Core PostgreSql SourceGen; do
    require "pack-$part" 0 dotnet pack "src/PalORM.$part" -c Release \
        -o "$P0_DIR/feed" -p:PackageVersion=7.1.0-p0.6360a997
    if [[ "$last_status" -ne 0 ]]; then
        pack_failed=1
        break
    fi
done

if [[ "$pack_failed" -eq 0 && -f "$P0_DIR/feed/PalORM.SourceGen.7.1.0-p0.6360a997.nupkg" ]]; then
    cd "$P0_DIR/consumer" || exit 1
    sha256sum "$P0_DIR"/feed/*.nupkg > "$P0_DIR/logs/package-sha256.txt"

    require consumer-net10-runtime-red 1 dotnet restore Consumer.csproj -p:TargetFramework=net10.0 \
        -p:NuGetLockFilePath="$P0_DIR/logs/net10.packages.lock.json"
    require consumer-build 0 dotnet build Consumer.csproj -c Release
    if [[ "$last_status" -eq 0 ]]; then
        python - <<'PY' > "$P0_DIR/logs/consumer-package-graph.log"
import json
assets = json.load(open("obj/project.assets.json"))
for key, record in sorted(assets["libraries"].items()):
    print(record["type"], key, record.get("sha512", "-"))
    assert record["type"] == "package"
    assert not key.lower().startswith(("microsoft.entityframeworkcore", "freesql", "sqlsugar"))
for key in ("PalORM.Core", "PalORM.PostgreSql", "PalORM.SourceGen"):
    record = assets["libraries"][key + "/7.1.0-p0.6360a997"]
    assert record["type"] == "package"
PY
        record consumer-package-graph "$?"
        if [[ "$last_status" -ne 0 ]]; then
            failures+=("consumer-package-graph expected=0 actual=$last_status")
        fi
        require consumer-jit 0 dotnet bin/Release/net11.0/Consumer.dll
        require probe-external-connection 10 dotnet bin/Release/net11.0/Consumer.dll external-connection
        require probe-same-session-rollback 0 dotnet bin/Release/net11.0/Consumer.dll same-session-rollback
        require probe-expired-transaction 0 dotnet bin/Release/net11.0/Consumer.dll expired-transaction
    else
        skip_required consumer-jit "consumer-build failed"
        skip_required probe-external-connection "consumer-build failed"
        skip_required probe-same-session-rollback "consumer-build failed"
        skip_required probe-expired-transaction "consumer-build failed"
    fi

    require consumer-native-publish 0 dotnet publish Consumer.csproj -c Release -r linux-x64 \
        --self-contained true -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/native"
    if [[ "$last_status" -eq 0 ]]; then
        require consumer-native-file 0 file "$P0_DIR/native/Consumer"
        require consumer-native 0 "$P0_DIR/native/Consumer"
        require consumer-native-expired 0 "$P0_DIR/native/Consumer" expired-transaction
        require consumer-native-external-red 10 "$P0_DIR/native/Consumer" external-connection
    else
        skip_required consumer-native-file "consumer-native-publish failed"
        skip_required consumer-native "consumer-native-publish failed"
        skip_required consumer-native-expired "consumer-native-publish failed"
        skip_required consumer-native-external-red "consumer-native-publish failed"
    fi
elif [[ "$pack_failed" -eq 0 ]]; then
    failures+=("consumer feed missing: PalORM.SourceGen.7.1.0-p0.6360a997.nupkg not produced")
fi

cd "$P0_DIR/inherited" || exit 1
wait "$inherit_pid"
inherit_status=$?
if [[ "$inherit_status" -ne 0 ]]; then
    failures+=("inherited-build expected=0 actual=$inherit_status")
    skip_required inherited-core "inherited-build failed"
    skip_required inherited-sourcegen "inherited-build failed"
    skip_required inherited-integration "inherited-build failed"
else
    run inherited-core dotnet run --project test/PalORM.Core.Tests -c Release --no-build &
    core_pid=$!
    run inherited-sourcegen dotnet run --project test/PalORM.SourceGen.Tests -c Release --no-build &
    sourcegen_pid=$!
    integration_pid=
    if [[ -n "${PALORM_MYSQL_CONNECTION:-}" ]]; then
        run inherited-integration dotnet run --project test/PalORM.Integration.Tests -c Release --no-build &
        integration_pid=$!
    fi
    wait "$core_pid"
    suite_status=$?
    [[ "$suite_status" -ne 0 ]] && failures+=("inherited-core expected=0 actual=$suite_status")
    wait "$sourcegen_pid"
    suite_status=$?
    [[ "$suite_status" -ne 0 ]] && failures+=("inherited-sourcegen expected=0 actual=$suite_status")
    if [[ -n "$integration_pid" ]]; then
        wait "$integration_pid"
        suite_status=$?
        [[ "$suite_status" -ne 0 ]] && failures+=("inherited-integration expected=0 actual=$suite_status")
    else
        skip_required inherited-integration "PALORM_MYSQL_CONNECTION not exported"
    fi
fi

finish
