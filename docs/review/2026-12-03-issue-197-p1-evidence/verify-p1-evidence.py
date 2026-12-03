#!/usr/bin/env python3
"""Issue 197 P1 证据离线复核。

校验归档目录内的冻结元数据、套件日志计数、原生 sentinel、ELF 记录、
地板断言与文档一致性结果。不连接数据库、不需要 fork 工作区：
所有断言都针对随目录归档的文本日志。

用法：python verify-p1-evidence.py
失败打印 VERIFY_P1_EVIDENCE_FAILED 并以非零退出。
"""
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
LOGS = HERE / "logs"
failures: list[str] = []


def fail(msg: str) -> None:
    failures.append(msg)
    print(f"FAIL {msg}")


def read(name: str) -> str:
    path = LOGS / name
    if not path.exists():
        fail(f"缺少日志 {name}")
        return ""
    return path.read_text(encoding="utf-8", errors="replace")


def expect(cond: bool, msg: str) -> None:
    if not cond:
        fail(msg)


def suite_summary(text: str, name: str) -> tuple[int, int]:
    """解析 TUnit 摘要：返回 (总计, 失败)。"""
    total = re.search(r"总计:\s*(\d+)", text)
    failed = re.search(r"失败:\s*(\d+)", text)
    expect(total is not None, f"{name} 缺少「总计」摘要行")
    expect(failed is not None, f"{name} 缺少「失败」摘要行")
    return (
        int(total.group(1)) if total else -1,
        int(failed.group(1)) if failed else -1,
    )


def check_freeze() -> None:
    text = (HERE / "freeze-metadata.txt").read_text(encoding="utf-8")
    expect("crest/p1-managed-session" in text, "freeze-metadata 缺少 P1 分支名")
    expect(
        re.search(r"b711b198[0-9a-f]{32}", text) is not None,
        "freeze-metadata 缺少 P1 head 40 位 hash",
    )
    expect(
        re.search(r"f3119749[0-9a-f]{32}", text) is not None,
        "freeze-metadata 缺少冻结基线 40 位 hash",
    )
    expect(
        "35 files changed, 1010 insertions(+), 33 deletions(-)" in text,
        "freeze-metadata diffstat 与 P1 提交不符",
    )
    expect("7.1.0-crest.1" in text, "freeze-metadata 缺少包身份 7.1.0-crest.1")
    print("PASS freeze-metadata")


def check_green_suite(name: str, expected_total: int) -> None:
    text = read(name)
    total, failed = suite_summary(text, name)
    expect(total == expected_total, f"{name} 总计 {total}，期望 {expected_total}")
    expect(failed == 0, f"{name} 失败 {failed}，期望 0")
    print(f"PASS {name} ({expected_total}/{expected_total})")


def check_flake_attribution() -> None:
    """如实归档的抖动记录：P1 证据重跑全量出现 soak 失败，冻结基线同样复现。"""
    p1 = read("integration-tests.log")
    expect(
        re.search(r"失败\s+Soak_ThreeConsecutiveRounds_ZeroInvariantViolations", p1)
        is not None,
        "integration-tests.log 未记录 P1 树 soak 抖动（应如实归档）",
    )
    base = read("baseline-integration-tests.log")
    expect(
        re.search(r"失败\s+Soak_ThreeConsecutiveRounds_ZeroInvariantViolations", base)
        is not None,
        "baseline-integration-tests.log 未复现基线 soak 抖动",
    )
    expect(
        "42710" in base,
        "baseline-integration-tests.log 缺少基线 E9 42710 抖动记录",
    )
    print("PASS soak/E9 抖动三重归因记录（P1 树 + 冻结基线复现）")


def check_floor() -> None:
    text = read("floor-assert.log")
    expect("741" in text, "floor-assert.log 缺少 Integration 地板 741")
    expect("265" in text, "floor-assert.log 缺少 externalDatabase 地板 265")
    expect("FAIL" not in text.upper(), "floor-assert.log 含 FAIL")
    print("PASS floor-assert (741/265)")


def check_docs() -> None:
    text = read("doc-consistency-check.log")
    expect("1732" in text or "通过" in text, "doc-consistency-check.log 无结果摘要")
    expect("失败: 0" in text or "0 失败" in text, "doc-consistency-check 存在失败项")
    print("PASS doc-consistency-check")


def check_aot() -> None:
    publish = read("aot-publish.log")
    expect("Generating native code" in publish, "aot-publish.log 未见原生代码生成")
    expect("PalORM.AotTest.Pg ->" in publish, "aot-publish.log 未见产物路径")
    run = read("aot-native-run.log")
    for sentinel in (
        "managed-session:borrow-guards-commit-rollback PASSED",
        "managed-session:backend-termination-fail-closed PASSED",
        "PalORM AOT PG verification PASSED",
    ):
        expect(sentinel in run, f"aot-native-run.log 缺少 sentinel: {sentinel}")
    expect("EXIT=0" in run, "aot-native-run.log 未记录 EXIT=0")
    elf = read("aot-native-file.log")
    expect("ELF 64-bit" in elf, "aot-native-file.log 未见 ELF 64-bit 记录")
    expect("pie executable" in elf, "aot-native-file.log 未见 pie executable 记录")
    print("PASS aot publish/native-run/ELF（三 sentinel + EXIT=0）")


def main() -> int:
    check_freeze()
    check_green_suite("core-tests.log", 824)
    check_green_suite("sourcegen-tests.log", 278)
    check_green_suite("integration-tests-final.log", 741)
    check_green_suite("managed-contract-tests.log", 11)
    check_green_suite("managed-fault-tests.log", 3)
    check_flake_attribution()
    check_floor()
    check_docs()
    check_aot()
    if failures:
        print(f"VERIFY_P1_EVIDENCE_FAILED ({len(failures)} 项)")
        return 1
    print("VERIFY_P1_EVIDENCE_OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
