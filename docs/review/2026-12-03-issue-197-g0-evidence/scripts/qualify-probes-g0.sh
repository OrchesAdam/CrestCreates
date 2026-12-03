#!/usr/bin/env bash
# G0-3: P1 RED probes re-verified on net11 in both JIT and native modes.
# external-connection: exit 10 + P0_RED_EXTERNAL_CONNECTION on stderr (rejection is the pass signal)
# same-session-rollback: exit 0 + P0_SAME_SESSION_ROLLBACK_OK
# expired-transaction: exit 0 + P0_EXPIRED_TRANSACTION_OK
# unknown control name: exit 2
set -euo pipefail
source "$(dirname "$0")/env.sh"
LOG_DIR="$P0_DIR/g0-logs"
mkdir -p "$LOG_DIR"
cd "$P0_DIR/candidate-consumer-g0"

fail() { echo "QUALIFY_PROBES_G0_FAILED: $*" >&2; exit 1; }
require_marker() { grep -Fxq "$2" "$1" || fail "missing marker '$2' in $(basename "$1")"; }

# ---- JIT ----
jit="dotnet bin/Release/net11.0/Consumer.dll"
set +e
$jit external-connection > "$LOG_DIR/probe-jit-external.out" 2> "$LOG_DIR/probe-jit-external.err"
code=$?
set -e
[ "$code" -eq 10 ] || fail "jit external-connection exit $code != 10"
grep -q P0_RED_EXTERNAL_CONNECTION "$LOG_DIR/probe-jit-external.err" || fail "jit external-connection missing RED marker"

$jit same-session-rollback > "$LOG_DIR/probe-jit-rollback.log" 2>&1 || fail "jit rollback exit"
require_marker "$LOG_DIR/probe-jit-rollback.log" P0_SAME_SESSION_ROLLBACK_OK

$jit expired-transaction > "$LOG_DIR/probe-jit-expired.log" 2>&1 || fail "jit expired exit"
require_marker "$LOG_DIR/probe-jit-expired.log" P0_EXPIRED_TRANSACTION_OK

set +e
$jit unknown-control > /dev/null 2>&1
code=$?
set -e
[ "$code" -eq 2 ] || fail "jit unknown-control exit $code != 2"

# ---- native ----
native="$P0_DIR/candidate-consumer-g0-native/Consumer"
set +e
"$native" external-connection > "$LOG_DIR/probe-native-external.out" 2> "$LOG_DIR/probe-native-external.err"
code=$?
set -e
[ "$code" -eq 10 ] || fail "native external-connection exit $code != 10"
grep -q P0_RED_EXTERNAL_CONNECTION "$LOG_DIR/probe-native-external.err" || fail "native external-connection missing RED marker"

"$native" same-session-rollback > "$LOG_DIR/probe-native-rollback.log" 2>&1 || fail "native rollback exit"
require_marker "$LOG_DIR/probe-native-rollback.log" P0_SAME_SESSION_ROLLBACK_OK

"$native" expired-transaction > "$LOG_DIR/probe-native-expired.log" 2>&1 || fail "native expired exit"
require_marker "$LOG_DIR/probe-native-expired.log" P0_EXPIRED_TRANSACTION_OK

set +e
"$native" unknown-control > /dev/null 2>&1
code=$?
set -e
[ "$code" -eq 2 ] || fail "native unknown-control exit $code != 2"

echo PROBES_G0_OK
