#!/usr/bin/env python3
"""Issue 197 P1 证据离线复核（审查 E-2..E-8 修订版）。

校验归档目录内的冻结元数据、运行日志元数据头与计数、地板精确断言行、
文档一致性（D10）、抖动归因（红存在 + 绿存在 + 归因文本）、原生 stdio 全文
与 pack 复核记录。不连接数据库、不需要 fork 工作区。

用法：python verify-p1-evidence.py
失败打印 VERIFY_P1_EVIDENCE_FAILED 并以非零退出。
"""
import hashlib
import re
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
LOGS = HERE / "logs"
HISTORY = LOGS / "history-20261203"
README = HERE / "README.md"
HEAD = "9d192a74d3b7f532d9178cc52fa862829ddefd68"
BRANCH = "crest/p1-managed-session"
failures: list[str] = []


def fail(msg: str) -> None:
    failures.append(msg)
    print(f"FAIL {msg}")


def expect(cond: bool, msg: str) -> None:
    if not cond:
        fail(msg)


def read_any(path: Path, label: str) -> str:
    if not path.exists():
        fail(f"缺少 {label}")
        return ""
    return path.read_text(encoding="utf-8", errors="replace")


def read_log(name: str) -> str:
    return read_any(LOGS / name, f"日志 {name}")


def meta(text: str, name: str) -> dict[str, str]:
    found: dict[str, str] = {}
    for line in text.splitlines():
        m = re.match(r"# (run|head|branch|start|cmd|end|exit): (.*)$", line)
        if m:
            found.setdefault(m.group(1), m.group(2).strip())
    for key in ("run", "head", "branch", "start", "cmd", "end"):
        expect(key in found, f"{name} 缺少元数据行 # {key}:")
    if "head" in found:
        expect(found["head"] == HEAD, f"{name} head 非 {HEAD[:8]}…（{found['head']}）")
    if "branch" in found:
        expect(found["branch"] == BRANCH, f"{name} 分支非 {BRANCH}")
    return found


def suite_counts(text: str, name: str) -> tuple[int, int]:
    total = re.search(r"总计:\s*(\d+)", text)
    failed = re.search(r"失败:\s*(\d+)", text)
    expect(total is not None, f"{name} 缺少「总计」摘要行")
    expect(failed is not None, f"{name} 缺少「失败」摘要行")
    return (
        int(total.group(1)) if total else -1,
        int(failed.group(1)) if failed else -1,
    )


def check_freeze() -> None:
    text = read_any(HERE / "freeze-metadata.txt", "freeze-metadata.txt")
    expect(BRANCH in text, "freeze-metadata 缺少 P1 分支名")
    expect(
        re.search(r"9d192a74[0-9a-f]{32}", text) is not None,
        "freeze-metadata 缺少 P1 head 40 位 hash",
    )
    expect(
        re.search(r"f3119749[0-9a-f]{32}", text) is not None,
        "freeze-metadata 缺少冻结基线 40 位 hash",
    )
    for commit in ("0eebacd1", "b711b198", "2f27f47f", "9d192a74"):
        expect(commit in text, f"freeze-metadata 缺少提交 {commit}")
    expect(
        "35 files changed, 1010 insertions(+), 33 deletions(-)" in text,
        "freeze-metadata diffstat 与 P1 提交不符",
    )
    expect("7.1.0-crest.2" in text, "freeze-metadata 缺少包身份 7.1.0-crest.2")
    positions = []
    for project in ("Core", "PostgreSql", "SourceGen"):
        line = f"dotnet pack src/PalORM.{project} -c Release -o <feed> -p:Version=7.1.0-crest.2"
        expect(line in text, f"freeze-metadata 缺少完整打包命令（{project}）")
        positions.append(text.index(line))
    expect(positions == sorted(positions), "freeze-metadata 打包命令顺序应为 Core/PostgreSql/SourceGen")
    for manifest in (
        "0435c4f35610d41d6fd60dcbbde2957b294e9983297aed2fbf136f2f1d922459",
        "87b4b2829167838b6a8054700167122678b7ef4708700dc3ee6c81a65768601c",
        "261805ce182e155af80a2ba06689b0aa9c30294d2dbaef242a1750794c9bda81",
    ):
        expect(manifest in text, f"freeze-metadata 缺少 payload 条目清单哈希 {manifest[:8]}…")
    expect(
        '"rollForward": "disable"' in text,
        "freeze-metadata rollForward 未记为 disable（E-6）",
    )
    expect('"version": "11.0.100"' in text, "freeze-metadata 缺少 global.json 原文版本行")
    expect("1735" in text, "freeze-metadata 缺少 sourceMarkers 1735")
    print("PASS freeze-metadata（head/四提交/包身份/rollForward disable + global.json 原文）")


def check_green_suite(name: str, expected_total: int) -> None:
    text = read_log(name)
    found = meta(text, name)
    total, failed = suite_counts(text, name)
    expect(total == expected_total, f"{name} 总计 {total}，期望 {expected_total}")
    expect(failed == 0, f"{name} 失败 {failed}，期望 0")
    expect(found.get("exit") == "0", f"{name} 退出码 {found.get('exit')}，期望 0")
    print(f"PASS {name} ({expected_total}/{expected_total}, exit 0)")


def check_integration_runs() -> None:
    """E-2/E-7：代表性 4 次全量，红绿均存在，元数据完整。"""
    results: dict[str, tuple[int, int, str]] = {}
    for name in (
        "integration-r1.log",
        "integration-r2.log",
        "integration-r3.log",
        "integration-r4.log",
    ):
        text = read_log(name)
        found = meta(text, name)
        total, failed = suite_counts(text, name)
        expect(total == 743, f"{name} 总计 {total}，期望 743")
        results[name] = (total, failed, found.get("exit", ""))
    reds = [n for n, (_, f, _) in results.items() if f > 0]
    greens = [n for n, (_, f, _) in results.items() if f == 0]
    expect(set(reds) == {"integration-r1.log", "integration-r3.log"},
           f"红运行应为 r1/r3，实际 {sorted(reds)}（E-7 精确 2 红）")
    expect(set(greens) == {"integration-r2.log", "integration-r4.log"},
           f"绿运行应为 r2/r4，实际 {sorted(greens)}（E-7 精确 2 绿）")
    for name in reds:
        text = read_log(name)
        expect(results[name][1] == 1, f"{name} 红运行失败数 {results[name][1]}，期望 1（742/743）")
        expect(
            "Soak_ThreeConsecutiveRounds_ZeroInvariantViolations" in text,
            f"{name} 红运行未见 soak 用例名（非既有抖动）",
        )
        expect(results[name][2] != "0", f"{name} 红运行退出码应为非零")
    for name in greens:
        expect(results[name][2] == "0", f"{name} 绿运行退出码应为 0")
    print(
        "PASS integration 代表性运行 4 次（精确 2 红 r1/r3 + 2 绿 r2/r4；红均 soak 且失败数 1）"
    )


def check_floor() -> None:
    """E-5：精确匹配地板行，不再用子串。"""
    integration = read_log("floor-assert-integration.log")
    expect(
        re.search(
            r"^PalORM\.Integration\.Tests: passed=743 skipped=0 externalDb=267$",
            integration,
            re.MULTILINE,
        )
        is not None,
        "floor-assert-integration.log 缺少精确行 passed=743 skipped=0 externalDb=267",
    )
    expect("# exit: 0" in integration, "floor-assert-integration.log 退出码非 0")
    for family in ("concurrency", "dialect", "faultInjection"):
        expect(
            re.search(rf"{family}: \d+（地板 \d+）", integration) is not None,
            f"floor-assert-integration.log 缺少族行 {family}",
        )
    expect("# families-exit: 0" in integration, "族门禁退出码非 0")
    core = read_log("floor-assert-core-sourcegen.log")
    expect(
        re.search(r"^PalORM\.Core\.Tests: passed=825 skipped=0$", core, re.MULTILINE)
        is not None,
        "floor-assert-core-sourcegen.log 缺少精确行 Core passed=825",
    )
    expect(
        re.search(
            r"^PalORM\.SourceGen\.Tests: passed=278 skipped=0$", core, re.MULTILINE
        )
        is not None,
        "floor-assert-core-sourcegen.log 缺少精确行 SourceGen passed=278",
    )
    expect("# exit: 0 / 0" in core, "Core/SourceGen 地板断言退出码非 0")
    print("PASS floor 精确断言（Integration 743/267、Core 825、SourceGen 278、族门禁）")


def check_docs() -> None:
    """E-5：解析 D10 行与汇总行，sourceMarkers=1735。"""
    text = read_log("doc-consistency-check.log")
    expect(
        re.search(r"通过:\s*11\s+失败:\s*0\s+跳过:\s*1", text) is not None,
        "doc-consistency-check.log 汇总行非「通过: 11 失败: 0 跳过: 1」",
    )
    expect("D10" in text, "doc-consistency-check.log 缺少 D10 结果行")
    expect("1735" in text, "doc-consistency-check.log 缺少 sourceMarkers 1735")
    expect("# exit: 0" in text, "doc-consistency-check.log 退出码非 0")
    print("PASS doc-consistency（通过 11 / 失败 0 / 跳过 1；D10=1735）")


def check_flake_attribution() -> None:
    """E-7：红 + 绿均已在 check_integration_runs 校验；此处核对归因文本与基线复现。"""
    readme = read_any(README, "README.md")
    expect(
        "既有负载敏感缺陷" in readme,
        "README 缺少 soak 抖动的既有性归因（既有负载敏感缺陷）",
    )
    expect("冻结基线" in readme, "README 缺少冻结基线对照说明")
    baseline = read_any(HISTORY / "baseline-integration-tests.log", "基线对照日志")
    expect(
        re.search(r"失败\s+Soak_ThreeConsecutiveRounds_ZeroInvariantViolations", baseline)
        is not None,
        "基线对照日志未复现 soak 抖动",
    )
    expect("42710" in baseline, "基线对照日志缺少 E9 42710 抖动记录")
    print("PASS 抖动归因（红+绿存在；既有负载敏感缺陷；冻结基线同型复现）")


def check_aot() -> None:
    publish = read_log("aot-publish.log")
    found = meta(publish, "aot-publish.log")
    expect("Generating native code" in publish, "aot-publish.log 未见原生代码生成")
    expect("postgresql-p1rev" in publish, "aot-publish.log 未见本轮产物路径")
    expect(found.get("exit") == "0", "aot-publish.log 退出码非 0")
    run = read_log("aot-native-run.log")
    meta(run, "aot-native-run.log")
    expect("env:npgsql=11.0.0.0" in run, "aot-native-run.log 缺少驱动版本行")
    for sentinel in (
        "projection:dto-materialization PASSED",
        "crud:insert-get-update-concurrency PASSED",
        "json:owned-round-trip PASSED",
        "bulk:insert-delete-soft-delete PASSED",
        "migration:source-gen-ddl-idempotent PASSED",
        "bulk:unnest-update-merge PASSED",
        "query:pessimistic-locks PASSED",
        "managed-session:borrow-guards-commit-rollback PASSED",
        "managed-session:backend-termination-fail-closed PASSED",
        "PalORM AOT PG verification PASSED",
    ):
        expect(sentinel in run, f"aot-native-run.log 缺少 sentinel: {sentinel}")
    expect(
        "in-flight-exception=Npgsql.PostgresException" in run,
        "aot-native-run.log 缺少在途异常实际类型行",
    )
    expect(re.search(r"^EXIT=0$", run, re.MULTILINE) is not None, "原生运行未记录 EXIT=0")
    elf = read_log("aot-native-file.log")
    expect("ELF 64-bit" in elf, "aot-native-file.log 未见 ELF 64-bit 记录")
    expect("pie executable" in elf, "aot-native-file.log 未见 pie executable 记录")
    print("PASS aot publish/stdio 全文（10 场景逐项 + 驱动版本 + EXIT=0）/ELF")


def check_pack_identity() -> None:
    text = read_log("pack-identity-recheck.log")
    for package in ("Core", "PostgreSql", "SourceGen"):
        expect(
            f"{package}: payload-identical (8/8 entries)" in text,
            f"pack 复核日志缺少 {package} 8/8 条目一致结论",
        )
    feed_dir = HERE.parents[2] / "third_party" / "palorm-feed"
    feed = read_any(feed_dir / "README.md", "third_party/palorm-feed/README.md")
    expect(
        re.search(r"^\| `CrestCreates\.PalORM\.Core` \| 7\.1\.0-crest\.2 \|", feed, re.MULTILINE)
        is not None,
        "feed README 缺少 crest.2 Core 行（交叉核对）",
    )
    nuspec_commit = "b711b19801600658fdcd3d71041e3b2409467c9e"
    for package, sha, manifest_sha in (
        (
            "Core",
            "3ee99b47d8bf2413f948ce61f88c9553c432118b4d74256eaa1b7d41e91e34fb",
            "0435c4f35610d41d6fd60dcbbde2957b294e9983297aed2fbf136f2f1d922459",
        ),
        (
            "PostgreSql",
            "16f78d1d2f586116b2bf85979cf19af2cfea322914344a463cfc5a68e0e4dd37",
            "87b4b2829167838b6a8054700167122678b7ef4708700dc3ee6c81a65768601c",
        ),
        (
            "SourceGen",
            "a569e3767a9f488f719bc6a51eb8148a84cfeff118f4771d8ebd0aa18d997413",
            "261805ce182e155af80a2ba06689b0aa9c30294d2dbaef242a1750794c9bda81",
        ),
    ):
        expect(sha in text, f"pack 复核日志缺少 vendored 哈希 {sha[:8]}…")
        expect(sha in feed, f"feed README 缺少哈希 {sha[:8]}…（交叉核对）")
        nupkg = feed_dir / f"CrestCreates.PalORM.{package}.7.1.0-crest.2.nupkg"
        expect(nupkg.exists(), f"feed 缺少 {nupkg.name}")
        if not nupkg.exists():
            continue
        expect(
            hashlib.sha256(nupkg.read_bytes()).hexdigest() == sha,
            f"{nupkg.name} 壳体哈希与 feed README 不符",
        )
        with zipfile.ZipFile(nupkg) as z:
            names = sorted(z.namelist())
            lines = [f"{hashlib.sha256(z.read(n)).hexdigest()}  {n}" for n in names]
            (nuspec_name,) = [n for n in names if n.endswith(".nuspec")]
            nuspec = ET.fromstring(z.read(nuspec_name))
        expect(len(names) == 8, f"{nupkg.name} 条目数 {len(names)}，期望 8")
        expect(
            hashlib.sha256(("\n".join(lines) + "\n").encode()).hexdigest() == manifest_sha,
            f"{nupkg.name} payload 条目清单哈希与 freeze-metadata 不符",
        )
        ns = nuspec.tag.split("}")[0].lstrip("{")
        meta = nuspec.find(f"{{{ns}}}metadata")
        expect(
            meta.find(f"{{{ns}}}version").text == "7.1.0-crest.2",
            f"{nupkg.name} nuspec 版本非 7.1.0-crest.2",
        )
        repo = meta.find(f"{{{ns}}}repository")
        expect(repo is not None and repo.get("commit") == nuspec_commit,
               f"{nupkg.name} nuspec repository commit 非 {nuspec_commit[:8]}…")
    expect("三包各 8/8 条目" in text, "pack 复核日志缺少 24/24 结论")
    expect("InformationalVersion" in text, "pack 复核日志缺少提交号嵌入面差异说明")
    print("PASS pack 身份复核（feed nupkg 直接解包：壳体哈希/8 条目清单/nuspec b711b198；日志 24/24）")


def check_readme_disclosures() -> None:
    readme = read_any(README, "README.md")
    expect("277/278" in readme, "README 未披露冻结基线 SourceGen 277/278 红（E-4）")
    expect("0eebacd1" in readme, "README 未说明 0eebacd1 修复快照红（E-4）")
    expect("受管 2/2" in readme, "README 故障口径未拆分为受管 2/2（E-3）")
    expect("基线结算 1/1" in readme, "README 故障口径未单列基线结算 1/1（E-3）")
    expect("history-20261203" in readme, "README 未说明历史日志归档位置（E-2）")
    expect("memory.md" in readme, "README 缺少 E-1 状态记录并入说明")
    print("PASS README 修订披露（E-1/E-2/E-3/E-4 文本核对）")


def main() -> int:
    check_freeze()
    check_green_suite("core-tests.log", 825)
    check_green_suite("sourcegen-tests.log", 278)
    check_green_suite("managed-contract-tests.log", 13)
    check_green_suite("managed-fault-tests.log", 3)
    check_integration_runs()
    check_floor()
    check_docs()
    check_flake_attribution()
    check_aot()
    check_pack_identity()
    check_readme_disclosures()
    if failures:
        print(f"VERIFY_P1_EVIDENCE_FAILED ({len(failures)} 项)")
        return 1
    print("VERIFY_P1_EVIDENCE_OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
