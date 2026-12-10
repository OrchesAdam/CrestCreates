#!/usr/bin/env bash
# P6 Q5：回收异常中断（SIGKILL / 宿主崩溃）遗留的测试 schema。
# 正常路径由夹具 Dispose 与 PostgreSqlTestSchemaCleanup 的进程退出兜底处理；
# 本脚本只处理无法兜底的孤儿。默认仅列出；--apply 才执行删除。
#
# 用法：
#   drop-orphaned-test-schemas.sh [--apply] [--connection "<Npgsql 连接串>"]
# 连接串来源优先级：--connection > ASSET_MANAGEMENT_RUNTIME_CONNECTION >
#   ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING。
#
# 警告：--apply 只在确认本机/本主机无并发测试会话时使用；所有匹配前缀的 schema
# 都会被视为孤儿（包含其他 worktree 正在运行的测试 schema）。
# P6-N01 评审注记：--apply 按前缀清理、无法判断并发使用者；不得在 CI 自动化中
# 无条件调用。
set -euo pipefail

APPLY=0
CONNECTION="${ASSET_MANAGEMENT_RUNTIME_CONNECTION:-${ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING:-}}"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --apply) APPLY=1; shift ;;
    --connection) CONNECTION="${2:-}"; shift 2 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[[ -n "$CONNECTION" ]] || {
  echo "A connection string is required (--connection or ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING)." >&2
  exit 2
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

URI="$(conn_uri "$CONNECTION")"

# 已知测试 schema 前缀（新增测试夹具前缀时在此登记）。
PREDICATE="nspname LIKE 'crest\_asset\_runtime\_e2e\_%'
       OR nspname LIKE 'crest\_asset\_production\_%'
       OR nspname LIKE 'crest\_asset\_release\_%'
       OR nspname LIKE 'crest\_asset\_runtime\_aot\_%'
       OR nspname LIKE 'crest\_asset\_business\_aot\_%'
       OR nspname LIKE 'crest\_asset\_runtime\_p5\_%'
       OR nspname LIKE 'p5\_s1\_%'
       OR nspname LIKE 'p5\_s2\_%'
       OR nspname LIKE 'p4a\_sa6\_%'
       OR nspname LIKE 'itest\_%'"

echo "== Orphaned test schemas (database: $(sed -nE 's/.*[Dd]atabase=([^;]+).*/\1/p' <<<"$CONNECTION")) =="
docker run --rm -i --network host postgres:16-alpine \
  psql "$URI" -q -t -A -v ON_ERROR_STOP=1 <<SQL
SELECT nspname FROM pg_namespace WHERE $PREDICATE ORDER BY nspname;
SQL

if [[ "$APPLY" != 1 ]]; then
  echo
  echo "Dry run only. Re-run with --apply (when no test session is active) to drop these schemas."
  exit 0
fi

echo
echo "Dropping orphaned schemas..."
docker run --rm -i --network host postgres:16-alpine \
  psql "$URI" -q -v ON_ERROR_STOP=1 <<SQL
SELECT format('drop schema if exists %I cascade;', nspname)
FROM pg_namespace
WHERE $PREDICATE;
\gexec
SQL
echo "Done."
