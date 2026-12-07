# Issue 197 G0 基线资格门记录

> **归档说明（2026-12-03 原始；2026-12-05 按审查 G-1..G-7 修订）**：本目录是 Issue #197 G0（net11 重基线）的执行证据归档。
> 证据身份：CrestCreates 契约基线 `f999b048`（PR #201 net11 升级后的 master）用 SDK 11.0.100
> 构建的 **net11.0 契约产物** + fork 冻结包 `CrestCreates.PalORM.* 7.1.0-crest.1`
> （提交 `f311974924febc56ca31df6a29b11dfe6b6ab76b`，上游基线 `6360a997`）。
> 与 P0 的关系：P0 的证据身份是 net10 契约基线；本目录按 [ADR §8](../2026-12-03-issue-197-p0-adr.md)
> 在 net11 线重跑组合/包资格/P1 探针，并完成 fork 冻结与上游红门根因核实。
>
> **G0 结论修订（G-1）**：冻结 tag `crest/7.1.0-crest.1`（`f3119749`）自身测试套件为
> **已知红**——`SnapshotTests.GeneratedSources_MatchCommittedSnapshots` 失败，22 个 `.snap`
> 的版本行仍为 `7.1.0` 而生成物为 `7.1.0-crest.1`。该红仅影响测试基线版本串，**不影响冻结包
> payload**（三包 nuspec `repository commit` 均为 `f3119749`，见下方离线断言）。冻结 tag 不可变，
> 不重冻结；修复提交为 fork P1 分支首提交 `0eebacd1`（SnapshotTests 2/2 通过，见 P1 证据
> PR #204）。原「资格已闭合」表述据此撤回。

执行日期 2026-12-03，linux-x64。原始可复跑工作区（钉版 SDK、包缓存、生成包、本机原生 ELF，
约 4.8G）位于 `/tmp/crest-197-p0.cYM6Dr` 临时目录，不随仓库提交；消费者/夹具源码、锁文件、
复跑脚本与全部日志随本目录归档。

## G0 五项结果

| ADR §8 项 | 结果 | 证据 |
| --- | --- | --- |
| 1. fork 冻结正式候选提交 | 提交 `f3119749`（3 文件 +12/-2）、annotated tag `crest/7.1.0-crest.1`（对象 `217b03c2`）、分支 `crest/freeze-7.1.0-crest.1`；fork `main` 仍 `6360a997`；三包 7.1.0-crest.1 打包 + SHA256/SHA512 + SPDX 2.2 SBOM。**已知红（G-1）：冻结 tag 自身 `SnapshotTests` 1/2 失败（22 个 .snap 版本串 7.1.0 vs 7.1.0-crest.1），仅测试基线、产品包不受影响；修复见 fork P1 首提交 `0eebacd1`，不重冻结** | [冻结元数据](freeze-metadata.txt) · [远端 refs](logs/fork-g0-ls-remote.txt) · [diff](logs/freeze-diff-g0.patch) · [包检查](logs/candidate-g0-package-contents.log) · [SBOM](sbom/manifest.spdx.json) |
| 2a. net11 组合 Trim/Native | composition-g0：net11 契约（`f999b048` 构建产物）+ 两套生成器 + 冻结包，trim 与 NativeAOT publish/link/run 均通过，双 sentinel：`P0_CREST_NET11_CONTRACT_AND_GENERATOR_OK` + `P0_PACKAGE_POSTGRESQL_OK` | [Trim 发布](logs/composition-g0-trim-publish.log) · [Trim 执行](logs/composition-g0-trim.log) · [原生发布](logs/composition-g0-native-publish.log) · [原生执行](logs/composition-g0-native.log) · [ELF](logs/composition-g0-native-file.log) |
| 2b. 独立包消费资格 | candidate-consumer-g0：包内容 3/3 断言、JIT 运行、`--locked-mode` 锁定还原、`PalORMTargetDialects` buildTransitive 导入、NativeAOT publish/link/run 通过 | [包内容](logs/candidate-g0-package-contents.log) · [JIT](logs/candidate-g0-jit.log) · [锁定还原](logs/candidate-g0-locked-restore.log) · [targets 导入](logs/candidate-g0-imported-build-items.log) · [原生执行](logs/candidate-g0-native.log) · [ELF](logs/candidate-g0-native-file.log) |
| 3. P1 RED 探针 net11 复验 | JIT 与原生一致：外部活事务借入拒绝 exit 10 + `P0_RED_EXTERNAL_CONNECTION`；同连接回滚对照 exit 0 + `P0_SAME_SESSION_ROLLBACK_OK`；失效事务连续两次写拒绝 exit 0 + `P0_EXPIRED_TRANSACTION_OK`；未知控制名 exit 2 | [退出码台账](logs/probe-status.tsv) · [JIT RED](logs/probe-jit-external.err) · [原生 RED](logs/probe-native-external.err) · [JIT 回滚](logs/probe-jit-rollback.log) · [原生回滚](logs/probe-native-rollback.log) · [JIT 失效](logs/probe-jit-expired.log) · [原生失效](logs/probe-native-expired.log) |
| 4. 上游失败门禁根因 | Nightly 唯一红点 = CI Health Check 未注入 `GH_TOKEN`（gh exit 4，确定性工作流缺陷；**已逐一核实 5 个 run，另有 2 个同类观察**）；Performance Gate 唯一红点 = restore NU1109（中央钉 `Microsoft.Bcl.AsyncInterfaces 10.0.14` vs 运行时克隆的 BDN main 要求 `>= 11.0.0`）。均未禁用门禁 | [根因备忘](upstream-ci-failures-g0.md) · [Nightly 失败日志](logs/upstream-nightly-46911906888-failed.log) · [Perf 失败日志](logs/upstream-perfgate-46248910736-failed.log) · [nightly.yml@6360a997](logs/upstream-nightly-6360a997.yml) · [perf-gate.yml@6360a997](logs/upstream-perf-gate-6360a997.yml) |
| 5. 证据归档 | 本目录（日志 44 文件、脚本、包、SBOM、消费者源码与锁文件）；`verify-g0-evidence.py` 可离线复核 | [校验器](verify-g0-evidence.py) |

### G0-1 补充：冻结 tag 测试套件已知红（G-1 修订，2026-12-05）

| 项 | 记录 |
| --- | --- |
| 复现 | 在冻结提交 `f3119749` 上运行 fork SourceGen 全量：`SnapshotTests` 类 2 用例中 `GeneratedSources_MatchCommittedSnapshots` 失败 1 例，同次全量 278 总计 / 失败 1 / 成功 277；22 个 `.snap` 中 `GeneratedCode` 版本行为 `7.1.0`，实际生成物为 `7.1.0-crest.1`。2026-12-07 复跑原始红线日志已归档：[snapshot-tests-f3119749.log](logs/snapshot-tests-f3119749.log)（同口径 278/1/277、exit 2、22 条版本串偏离），校验器钉住该结论（含 head/cmd/branch/start/end 元数据） |
| 根因 | 冻结提交只改了 `Directory.Build.props`/`.targets` 与 targets 改名（3 文件 +12/-2），未重录生成快照的版本串；失败仅存在于测试基线断言，不涉产品源码 |
| 影响面 | **仅测试基线版本串**；三个冻结包 payload 不受影响（离线校验器现直接 `unzip` 断言 nuspec `repository commit == f3119749`，G-4） |
| 修复归属 | fork P1 分支首提交 `0eebacd1`（重录 22 个 .snap 版本行）；修复后 SnapshotTests 2/2 通过、SourceGen 全量 278/278（见 P1 证据 PR #204） |
| 裁定 | tag 不可变，**不重冻结**；G0 结论修订为「冻结 tag 测试套件已知红（仅测试基线版本串，产品包不受影响）」，产品包可用性不受影响 |

## sentinel 索引（G0）

| sentinel | 含义 | 出现位置 |
| --- | --- | --- |
| `P0_CREST_NET11_CONTRACT_AND_GENERATOR_OK` | net11 Crest 契约 + 两套生成器在同一编译/运行内有效（WorkflowId `p0.crest.net11` + 生成枚举） | composition-g0 trim/native 执行 |
| `P0_PACKAGE_POSTGRESQL_OK` | 冻结包在真实 PostgreSQL 上完成 CRUD/投影/bulk/JSON/migration 冒烟 | composition-g0 与 candidate-g0 的 JIT/native |
| `P0_RED_EXTERNAL_CONNECTION` | 受管事务拒绝借入他连接活事务（RED 为通过信号，exit 10） | P1 探针 JIT/native |
| `P0_SAME_SESSION_ROLLBACK_OK` | 同连接回滚后独立观察行数为零 | P1 探针 JIT/native |
| `P0_EXPIRED_TRANSACTION_OK` | 外部释放事务后连续两次写被拒（disposed externally） | P1 探针 JIT/native |
| `COMPOSITION_G0_OK` / `CANDIDATE_G0_OK` / `PROBES_G0_OK` | 三个 G0 套件全部断言通过 | [组合](logs/composition-g0-run.txt) · [包](logs/candidate-g0-run.txt) · [探针](logs/probes-g0-run.txt) |

## 复跑

离线复核归档：包 SHA256、**nupkg 内 nuspec `repository commit == f3119749`（G-4）**、
两份 `UpstreamPgSmoke.cs` 一致性哈希（G-5）、sentinel、探针退出码台账、冻结 refs、SBOM 哈希、
ELF 记录、上游红因要点、**G0-1 冻结 tag 红线日志（22 条快照版本串、278/1/277、exit 2）**。
无需数据库与完整工作区（原生二进制不在归档内，ELF 以 `file` 记录与脚本断言为证）。

```bash
python verify-g0-evidence.py
```

完整重跑需要原始工作区布局（`env.sh` 中的 `P0_DIR`）：

1. 钉版 SDK 11.0.100（官方 tarball 哈希见 P0 证据 `logs/sdk-tarball-hash.txt`）。
2. `crest-contracts-net11/`：从 master `f999b048` 导出 Crest 仓库；构建
   `src/Core/CrestCreates.Core.Abstractions`（Release, net11.0）与
   `src/Tooling/CrestCreates.CodeGenerator`（netstandard2.0），日志见
   [契约构建](logs/logs-g0-crest-contract-build.log) 与 [生成器构建](logs/logs-g0-crest-generator-build.log)。
3. fork 包：从 `f3119749` 打包三包到本地 `feed-g0/`，SHA 清单见 `packages/`。
4. 数据库：专属 loopback PostgreSQL 16.16（`palorm` 与 `palorm_composition` 两库）；
   本次为 alpine/musl 镜像，server_version 与 P0 的 16.16 相同（[版本记录](logs/logs-g0-pg-version.txt)）。
5. 串行执行（不得并行）：

```bash
bash scripts/qualify-composition-g0.sh
bash scripts/qualify-candidate-g0.sh
bash scripts/qualify-probes-g0.sh
python scripts/check-packages-g0.py
```

三个脚本均以 `set -euo pipefail` + 本次运行 sentinel + ELF magic（`file` 与 4 字节 magic）三重断言收口，
任一偏差打印 `QUALIFY_*_G0_FAILED` 并非零退出。

> **G-6 说明**：`qualify-candidate-g0.sh` 中的 `--locked-mode` 还原位于 JIT/native 构建之后，
> 仅校验 `packages.lock.json` 与 feed 包的一致性，**不构成构建期锁定模式门禁**；完整锁定模式
> 构建需将 restore 前置（另行跟进，本轮未改动归档脚本的已执行内容）。

## 诚实边界

- 仅 linux-x64、PostgreSQL 方言、本目录列出的 fixture 场景；不推导其他 RID/ORM/方言。
- 包发布链路（nuget.org、OIDC、SBOM 公开分发）未执行；G0 只产出本地 feed + SPDX 记录，
  发布加固仍按 ADR §5 作为后续项。
- fork `main` 未改动，冻结只存在于 `crest/freeze-7.1.0-crest.1` 分支与 `crest/7.1.0-crest.1` tag；
  PackageProjectUrl/PackageReleaseNotes 仍指上游仓库（范围最小化，见 ADR §5 待办）。
- G0-4 记录的是根因与豁免依据，**不是**修复：上游工作流未改动，Nightly/Performance Gate 在
  上游仍会红；fork 侧未新增/禁用任何门禁。
- P1 探针只覆盖受管事务借入拒绝、同连接回滚可见性与失效事务拒绝三个场景；
  不构成并发互斥、崩溃恢复或隔离级别等价声明。
- **G0 结论修订（G-1）**：G0 的关闭状态是「冻结 tag 测试套件已知红」——产品包资格（内容、
  离线 payload 绑定、组合 Trim/Native、独立包消费、P1 探针）仍成立，但不宣称 fork 测试
  套件在冻结 tag 上全绿；修复只存在于 P1 分支（`0eebacd1`），tag 不重冻结。

## 审查修订对照（G-1..G-7）

| 项 | 处置 |
| --- | --- |
| G-1 冻结 tag 测试套件为红 | 结论修订为「已知红（仅测试基线版本串，产品包不受影响）」；新增「G0-1 补充」节记录复现/根因/影响面/修复归属（`0eebacd1`）/不重冻结裁定；二轮复核补齐原始红线日志 [snapshot-tests-f3119749.log](logs/snapshot-tests-f3119749.log)（22 条版本串、278/1/277、exit 2）并纳入校验器断言 |
| G-2 memory.md modify/delete 冲突 | 分支已 rebase 到 master；提交不再改动 `memory.md`（rebase 冲突按 master 删除处置） |
| G-3 ADR §1/§2 与 G0 不一致 | ADR §1 更新为已关闭（已知红修订）；§2 新增「G0 冻结制品」行，P0 候选制品明确标注为历史基线 |
| G-4 nupkg 与 f3119749 的离线绑定未证明 | `verify-g0-evidence.py` 直接用 `zipfile` 打开三包，断言 nuspec `repository commit == f3119749` 且版本为 `7.1.0-crest.1` |
| G-5 两份 UpstreamPgSmoke.cs 漂移风险 | 校验器新增一致性哈希断言（两份 sha256 相等且等于归档记录值 `1fa30a09…`） |
| G-6 locked restore 晚于构建 | README 复跑节新增说明：该步骤仅校验锁文件一致性，不构成构建期锁定模式门禁 |
| G-7 「7 个 run 同因」只列 5 个 | 备忘与 README/ADR 措辞统一为「已逐一核实 5 个 run，另有 2 个同类观察」 |
