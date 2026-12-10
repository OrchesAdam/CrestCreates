#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HOST_PROJECT="$SCRIPT_DIR/../src/CrestCreates.Sample.AssetManagement.Host"
PROFILE="${1:-all}"
ARTIFACT_DIR="$SCRIPT_DIR/../../../artifacts/asset-nativeaot"
mkdir -p "$ARTIFACT_DIR"
ARTIFACT_DIR="$(cd "$ARTIFACT_DIR" && pwd)"
RUN_DIR=$(mktemp -d "$ARTIFACT_DIR/run-XXXXXX")
PUBLISH_DIR="$RUN_DIR/publish"
mkdir -p "$PUBLISH_DIR"
CONTAINER_NAME="crestcreates-asset-pg-${$}"
CONTAINER_STARTED=0
EXTERNAL_DB=0
cleanup() {
  # P6 Q5：外部 PG 上本次运行创建的测试 schema 一并回收（SIGKILL 遗留由
  # drop-orphaned-test-schemas.sh 处理）；临时容器数据库随容器删除。
  if [[ "$EXTERNAL_DB" == 1 ]] && declare -F drop_run_schemas >/dev/null; then
    drop_run_schemas || true
  fi
  if [[ "$CONTAINER_STARTED" == 1 ]]; then
    docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

if [[ -z "${ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING:-}" ]]; then
  docker run --rm -d --name "$CONTAINER_NAME" \
    -e POSTGRES_DB=crest_asset_management \
    -e POSTGRES_USER=crest \
    -e POSTGRES_PASSWORD=crest \
    -p 127.0.0.1::5432 postgres:16-alpine >/dev/null
  CONTAINER_STARTED=1
  READY=0
  for _ in {1..60}; do
    if docker exec "$CONTAINER_NAME" pg_isready -U crest -d crest_asset_management >/dev/null 2>&1; then
      READY=1
      break
    fi
    sleep 1
  done
  if [[ "$READY" != 1 ]]; then
    echo "PostgreSQL container did not become ready in time." >&2
    exit 1
  fi
  PORT="$(docker port "$CONTAINER_NAME" 5432/tcp | sed -E 's/.*:([0-9]+)$/\1/')"
  export ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING="Host=127.0.0.1;Port=$PORT;Database=crest_asset_management;Username=crest;Password=crest"
else
  EXTERNAL_DB=1
fi
dotnet publish "$HOST_PROJECT" \
  --disable-build-servers \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:CrestCreatesPublishMode=aot \
  -o "$PUBLISH_DIR" \
  2>&1 | tee "$RUN_DIR/publish.log"

# P5 S7 产物复合信号（与 P4 门禁同口径）：ELF、无入口 runtimeconfig/托管入口 DLL、无 CoreCLR 宿主库。
assert_native_artifacts() {
  local binary="$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" magic framework
  if [[ ! -f "$binary" ]]; then
    echo "Native binary is missing from the publish." >&2
    return 1
  fi
  magic=$(od -An -tx1 -N4 "$binary" | tr -d ' \n')
  if [[ "$magic" != "7f454c46" ]]; then
    echo "Native binary is not ELF (magic: $magic)." >&2
    return 1
  fi
  if [[ -e "$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host.runtimeconfig.json" ]]; then
    echo "Entry runtimeconfig leaked into the native publish." >&2
    return 1
  fi
  if [[ -e "$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host.dll" ]]; then
    echo "Managed entry assembly leaked into the native publish." >&2
    return 1
  fi
  for framework in libcoreclr.so libhostfxr.so libhostpolicy.so; do
    if ls "$PUBLISH_DIR/$framework"* >/dev/null 2>&1; then
      echo "CoreCLR host library leaked into the native publish: $framework" >&2
      return 1
    fi
  done
}
assert_native_artifacts

# P6 Q5：回收本次运行在外部 PG 上创建的测试 schema（脚本 PID 后缀精确匹配）。
drop_run_schemas() {
  local connection="${ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING:-}"
  [[ -z "$connection" ]] && return 0
  local uri
  uri="$(conn_uri "$connection")" || return 0
  {
    printf "select format('drop schema if exists %%I cascade;', nspname) from pg_namespace where nspname like 'crest_asset_runtime_aot_%%_${$}' or nspname = 'crest_asset_business_aot_${$}';\n"
    printf '\\gexec\n'
  } | docker run --rm -i --network host postgres:16-alpine psql "$uri" -q >/dev/null 2>&1 || true
}

conn_uri() {
  local cs="$1" host port db user pass
  host=$(sed -nE 's/.*[Hh]ost=([^;]+).*/\1/p' <<<"$cs")
  port=$(sed -nE 's/.*[Pp]ort=([0-9]+).*/\1/p' <<<"$cs")
  db=$(sed -nE 's/.*[Dd]atabase=([^;]+).*/\1/p' <<<"$cs")
  user=$(sed -nE 's/.*[Uu]sername=([^;]+).*/\1/p' <<<"$cs")
  pass=$(sed -nE 's/.*[Pp]assword=([^;]+).*/\1/p' <<<"$cs")
  printf 'postgresql://%s:%s@%s:%s/%s' "$user" "$pass" "$host" "${port:-5432}" "${db:-$user}"
}

# PORM-I08：业务 DDL 由脚本在宿主启动前显式应用（临时 psql 容器，不改宿主启动语义）。
apply_business_ddl() {
  local schema="$1" connection="${ASSET_MANAGEMENT_PALORM_CONNECTION:-$ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING}"
  {
    printf 'CREATE SCHEMA IF NOT EXISTS "%s";\n' "$schema"
    printf 'SET search_path TO "%s";\n' "$schema"
    cat "$SCRIPT_DIR/sql/asset_records_v1.sql"
    cat "$SCRIPT_DIR/sql/asset_catalog_entries_v1.sql"
    cat "$SCRIPT_DIR/sql/asset_record_change_effects_v1.sql"
  } | docker run --rm -i --network host postgres:16-alpine \
      psql "$(conn_uri "$connection")" -v ON_ERROR_STOP=1 -f -
}

run_v1() {
  local output
  export AssetManagement__DatabasePath="$RUN_DIR/v1.db"
  export ASSET_MANAGEMENT_RUNTIME_SCHEMA="crest_asset_runtime_aot_v1_${$}"
  if ! output=$("$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" --golden-scenario 2>&1); then
    printf '%s\n' "$output" | tee "$RUN_DIR/v1-run.log"
    return 1
  fi
  printf '%s\n' "$output" | tee "$RUN_DIR/v1-run.log"
  grep -Fq "CRESTCREATES_ASSET_MANAGEMENT_GOLDEN_OK" <<<"$output"
}

run_candidate() {
  local output
  export AssetManagement__DatabasePath="$RUN_DIR/candidate-v2.db"
  export ASSET_MANAGEMENT_RUNTIME_SCHEMA="crest_asset_runtime_aot_candidate_v2_${$}"
  if ! output=$("$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" --golden-scenario --golden-scenario-profile=asset-v2-candidate 2>&1); then
    printf '%s\n' "$output" | tee "$RUN_DIR/candidate-v2-run.log"
    return 1
  fi
  printf '%s\n' "$output" | tee "$RUN_DIR/candidate-v2-run.log"
  grep -Fq "CRESTCREATES_ASSET_MANAGEMENT_CANDIDATE_V2_GOLDEN_OK" <<<"$output"
}

check_invalid_selector() {
  export AssetManagement__DatabasePath="$RUN_DIR/invalid-selector.db"
  export ASSET_MANAGEMENT_RUNTIME_SCHEMA="crest_asset_runtime_aot_invalid_${$}"
  if timeout 10s "$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" --golden-scenario-profile=asset-v2-candidate >"$RUN_DIR/candidate-v2-invalid-selector.log" 2>&1; then
    echo "Candidate profile unexpectedly started without --golden-scenario." >&2
    return 1
  fi
  grep -Fq "only valid with --golden-scenario" "$RUN_DIR/candidate-v2-invalid-selector.log"
}

run_palorm() {
  local output business_schema
  business_schema="crest_asset_business_aot_${$}"
  apply_business_ddl "$business_schema"
  export AssetManagement__DatabasePath="$RUN_DIR/palorm.db"
  export ASSET_MANAGEMENT_RUNTIME_SCHEMA="crest_asset_runtime_aot_palorm_${$}"
  export ASSET_MANAGEMENT_PALORM_SCHEMA="$business_schema"
  if ! output=$("$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" --golden-scenario --golden-scenario-profile=palorm 2>&1); then
    printf '%s\n' "$output" | tee "$RUN_DIR/palorm-run.log"
    return 1
  fi
  printf '%s\n' "$output" | tee "$RUN_DIR/palorm-run.log"
  grep -Fq "CRESTCREATES_ASSET_PALORM_GOLDEN_OK" <<<"$output"
}

check_palorm_invalid_selector() {
  export AssetManagement__DatabasePath="$RUN_DIR/palorm-invalid-selector.db"
  export ASSET_MANAGEMENT_RUNTIME_SCHEMA="crest_asset_runtime_aot_palorm_invalid_${$}"
  if timeout 10s "$PUBLISH_DIR/CrestCreates.Sample.AssetManagement.Host" --golden-scenario-profile=palorm >"$RUN_DIR/palorm-invalid-selector.log" 2>&1; then
    echo "Palorm profile unexpectedly started without --golden-scenario." >&2
    return 1
  fi
  grep -Fq "only valid with --golden-scenario" "$RUN_DIR/palorm-invalid-selector.log"
}

case "$PROFILE" in
  all)
    run_v1
    run_candidate
    check_invalid_selector
    run_palorm
    check_palorm_invalid_selector
    ;;
  v1)
    run_v1
    ;;
  candidate-v2)
    run_candidate
    check_invalid_selector
    ;;
  palorm)
    run_palorm
    check_palorm_invalid_selector
    ;;
  *)
    echo "Unknown NativeAOT golden scenario profile: $PROFILE" >&2
    exit 2
    ;;
esac

printf 'NativeAOT artifacts: %s\n' "$RUN_DIR"
printf 'NativeAOT binary: %s/CrestCreates.Sample.AssetManagement.Host\n' "$PUBLISH_DIR"
