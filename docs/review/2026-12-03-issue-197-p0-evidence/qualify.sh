#!/usr/bin/env bash
# Rerun entry for the P0 baseline. Every required step is checked twice:
# (1) exit status against its expected value (negative controls are non-zero
# by design) and (2) a diagnostic marker or sentinel in THIS run's log, so a
# failure for the wrong reason (e.g. NU1301 instead of NU1202, or a silent
# native binary exiting 10 without P0_RED_EXTERNAL_CONNECTION) is rejected.
# The native artifact must start with the ELF magic. Any deviation prints a
# named QUALIFY_FAILED summary and exits non-zero.
# Expected statuses: consumer-net10-runtime-red=1 (cross-TFM restore
# rejected with NU1202), probe-external-connection=10 and
# consumer-native-external-red=10 (borrowed live external transaction
# rejected); everything else expects 0.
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

# check_marker <name> <marker1|marker2|...>; parent-side log assertions
check_marker() {
    local name=$1 markers=$2
    local saved_ifs="$IFS" marker
    IFS='|'
    for marker in $markers; do
        if ! grep -Fq -- "$marker" "$P0_DIR/logs/$name.log"; then
            failures+=("$name marker '$marker' missing from log")
        fi
    done
    IFS="$saved_ifs"
}

# require_marker <name> <expected-status> <marker1|marker2|...> <command...>
require_marker() {
    local name=$1 expected=$2 markers=$3
    shift 3
    run "$name" "$@"
    if [[ "$last_status" -ne "$expected" ]]; then
        failures+=("$name expected=$expected actual=$last_status")
        return 0
    fi
    check_marker "$name" "$markers"
    return 0
}

skip_required() {
    local name=$1 reason=$2
    failures+=("$name not executed: $reason")
}

elf_ok() {
    [[ "$(head -c4 "$1" 2>/dev/null | od -An -tx1 | tr -d ' \n')" == "7f454c46" ]]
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

require_marker sdk 0 '11.0.100' dotnet --info
require_marker compiler 0 '5.12.0' dotnet "$P0_DIR/sdk/sdk/11.0.100/Roslyn/bincore/csc.dll" -version

(cd "$P0_DIR/inherited" && run inherited-build dotnet build PalORM.ci.slnf -c Release -m:4) &
inherit_pid=$!

pack_failed=0
for part in Core PostgreSql SourceGen; do
    require_marker "pack-$part" 0 'Successfully created package' dotnet pack "src/PalORM.$part" -c Release \
        -o "$P0_DIR/feed" -p:PackageVersion=7.1.0-p0.6360a997
    if [[ "$last_status" -ne 0 ]]; then
        pack_failed=1
        break
    fi
done

if [[ "$pack_failed" -eq 0 && -f "$P0_DIR/feed/PalORM.SourceGen.7.1.0-p0.6360a997.nupkg" ]]; then
    cd "$P0_DIR/consumer" || exit 1
    sha256sum "$P0_DIR"/feed/*.nupkg > "$P0_DIR/logs/package-sha256.txt"

    require_marker consumer-net10-runtime-red 1 'NU1202' \
        dotnet restore Consumer.csproj -p:TargetFramework=net10.0 \
        -p:NuGetLockFilePath="$P0_DIR/logs/net10.packages.lock.json"
    require_marker consumer-build 0 'Build succeeded' dotnet build Consumer.csproj -c Release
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
        require_marker consumer-jit 0 'P0_PACKAGE_POSTGRESQL_OK' \
            dotnet bin/Release/net11.0/Consumer.dll
        require_marker probe-external-connection 10 'P0_RED_EXTERNAL_CONNECTION' \
            dotnet bin/Release/net11.0/Consumer.dll external-connection
        require_marker probe-same-session-rollback 0 'P0_SAME_SESSION_ROLLBACK_OK' \
            dotnet bin/Release/net11.0/Consumer.dll same-session-rollback
        require_marker probe-expired-transaction 0 'P0_EXPIRED_TRANSACTION_OK' \
            dotnet bin/Release/net11.0/Consumer.dll expired-transaction
    else
        skip_required consumer-jit "consumer-build failed"
        skip_required probe-external-connection "consumer-build failed"
        skip_required probe-same-session-rollback "consumer-build failed"
        skip_required probe-expired-transaction "consumer-build failed"
    fi

    require_marker consumer-native-publish 0 'Generating native code' \
        dotnet publish Consumer.csproj -c Release -r linux-x64 \
        --self-contained true -p:PublishAot=true -p:PublishTrimmed=true -o "$P0_DIR/native"
    if [[ "$last_status" -eq 0 ]]; then
        if ! elf_ok "$P0_DIR/native/Consumer"; then
            failures+=("native/Consumer is not an ELF binary")
        fi
        require_marker consumer-native-file 0 'ELF 64-bit' file "$P0_DIR/native/Consumer"
        require_marker consumer-native 0 'P0_PACKAGE_POSTGRESQL_OK' "$P0_DIR/native/Consumer"
        require_marker consumer-native-expired 0 'P0_EXPIRED_TRANSACTION_OK' \
            "$P0_DIR/native/Consumer" expired-transaction
        require_marker consumer-native-external-red 10 'P0_RED_EXTERNAL_CONNECTION' \
            "$P0_DIR/native/Consumer" external-connection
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
    if ! grep -Fq 'Build succeeded' "$P0_DIR/logs/inherited-build.log"; then
        failures+=("inherited-build status=0 but marker 'Build succeeded' missing from log")
    fi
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
    if [[ "$suite_status" -ne 0 ]]; then
        failures+=("inherited-core expected=0 actual=$suite_status")
    else
        check_marker inherited-core 'succeeded: 824|failed: 0|skipped: 0'
    fi
    wait "$sourcegen_pid"
    suite_status=$?
    if [[ "$suite_status" -ne 0 ]]; then
        failures+=("inherited-sourcegen expected=0 actual=$suite_status")
    else
        check_marker inherited-sourcegen 'succeeded: 278|failed: 0|skipped: 0'
    fi
    if [[ -n "$integration_pid" ]]; then
        wait "$integration_pid"
        suite_status=$?
        if [[ "$suite_status" -ne 0 ]]; then
            failures+=("inherited-integration expected=0 actual=$suite_status")
        else
            check_marker inherited-integration 'succeeded: 727|failed: 0|skipped: 0'
        fi
    else
        skip_required inherited-integration "PALORM_MYSQL_CONNECTION not exported"
    fi
fi

finish
