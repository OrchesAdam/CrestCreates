# Issue 197 P1 受管会话契约门记录

> **归档说明（2026-12-03 原始，2026-12-05 按审查 E-1..E-8 修订）**：本目录是 Issue #197 P1
> （PalORM fork 受管会话契约）的执行证据归档。证据身份：fork 分支
> `crest/p1-managed-session` head `9d192a74d3b7f532d9178cc52fa862829ddefd68`（基线为 G0 冻结
> `f311974924febc56ca31df6a29b11dfe6b6ab76b`，上游 `6360a997`）。产品包身份：CrestCreates
> vendored feed 的 `CrestCreates.PalORM.* 7.1.0-crest.2` 由 `b711b198` 构建；后续提交仅测试、
> 文档与地板，`src/` 零改动（复核见 [pack 复核日志](logs/pack-identity-recheck.log)）。
> 与 G0 的关系：G0 记录基线资格与 RED 探针；本目录记录 P1 最小公共 seam 落地后的 G1 验收
> （真实 PostgreSQL 外部事务/故障契约套件、独立会话回归、原生 publish/link/run），并披露
> 冻结基线自身的快照红与修复（E-4）。

执行日期 2026-12-03；修订重跑 2026-12-05，linux-x64。P1 实现只改 fork 仓库源码与测试；
消费者/夹具源码、全部日志与复跑命令随本目录归档，原生二进制不入库（以 `file` 记录与
sentinel 为证）。

## P1 契约与 G1 结果

P1 契约（spec §3.2）五项：①借入（绑定调用方连接 + 已开启事务，不自建第二连接）；
②租约与身份（释放/过期会话读写 fail-closed）；③禁降级（关闭重连、读路由、并行读独立连接、
自治 commit/rollback、隐式回填重放）；④清理（只释放会话自身）；⑤结算
（Committed/KnownRollback/Unknown 可观察）。

| G1 验收项 | 结果 | 证据 |
| --- | --- | --- |
| 真实 PostgreSQL 外部事务契约套件 | `ManagedSessionContractTests` **13/13** 通过（借入绑定/租约身份/禁降级五项/清理/结算，修订新增：已完成事务 Attach fail-closed、非泛型 `ExecuteWithResilience` 单次执行）；JIT 真实 PG（cc-197-pg 16.16） | [契约套件日志](logs/managed-contract-tests.log) |
| 真实 PostgreSQL 故障切点套件 | **受管 2/2**：pg_terminate_backend 后不重连 fail-closed、借入事务 COMMIT 被服务端拒绝后 fail-closed；**基线结算 1/1**：自持会话提交基础设施超时 Unknown——既有「提交三分类」回归，非受管路径，不计入受管证据（E-3）；专属串行键 `FaultInjectionPgConnectionReset` | [故障套件日志](logs/managed-fault-tests.log) |
| 冻结基线快照红披露（E-4） | G0 冻结 `f3119749` 的 SourceGen **277/278（红）**：22 个 `.snap` 期望 `7.1.0` 而实际生成 `7.1.0-crest.1`；P1 首个提交 `0eebacd1` 重录版本行后 **278/278**。冻结 tag 不重冻结，G0 结论按「已知红（仅测试基线版本串，产品包不受影响）」修订，见 CrestCreates #203 | fork 提交 `0eebacd1`；[#203 冻结结论修订](https://github.com/OrchesAdam/CrestCreates/pull/203) |
| 独立会话回归（回归地板） | Core **825/825**、SourceGen **278/278**、Integration **743/743**（绿运行 r2/r4）；修订 head 代表性全量 4 次 = 2 绿 2 红，红均为既有 soak 抖动（r1/r3，见诚实边界） | [Core](logs/core-tests.log) · [SourceGen](logs/sourcegen-tests.log) · [绿 r2](logs/integration-r2.log) · [红 r1](logs/integration-r1.log) · [红 r3](logs/integration-r3.log) · [绿 r4](logs/integration-r4.log) |
| 地板与计数 | `assert-test-counts`：Integration passed=**743** / externalDatabase=**267**；Core passed=**825**；SourceGen passed=**278**；族门禁全过（>= 语义）；`sourceMarkers=1735` 与三处文档声明同步（D10） | [地板-Integration](logs/floor-assert-integration.log) · [地板-Core/SourceGen](logs/floor-assert-core-sourcegen.log) |
| 文档与计数一致性 | `doc-consistency-check` 通过 **11** / 失败 **0** / 跳过 1（D14 `.ai` 缺失跳过）；D10 实测 1735 | [一致性检查](logs/doc-consistency-check.log) |
| 原生 publish/link/run | AotTest.Pg **10 场景逐项 PASSED**（stdio 全文归档）+ 驱动版本 `env:npgsql=11.0.0.0` + 终止后在途异常实际类型 `Npgsql.PostgresException` + 总 sentinel + **EXIT=0**；ELF pie x86-64（BuildID `15c5f145…`） | [发布](logs/aot-publish.log) · [原生运行](logs/aot-native-run.log) · [ELF](logs/aot-native-file.log) |
| 包身份复核 | vendored `7.1.0-crest.2` 三包 payload 与 `b711b198` 工作树重打逐字节一致（各 8/8 条目）；新 head 重打仅 nuspec `repository commit` 与 DLL `AssemblyInformationalVersion` 内嵌提交号不同（复核于 `2f27f47f`；`9d192a74` 仅 docs/json，无影响）。校验器直接解包 feed 三包：壳体哈希、8 条目清单哈希（记录于 [freeze-metadata](freeze-metadata.txt)）与 nuspec `repository commit=b711b198` 逐项断言，并交叉核对 feed README 与三条打包命令（`-p:Version=7.1.0-crest.2`） | [pack 复核日志](logs/pack-identity-recheck.log) |

P1 提交（fork `crest/p1-managed-session`，基线 `f3119749`）：

| 提交 | 内容 |
| --- | --- |
| `0eebacd1` | test: 重录生成快照基线为 crest.1 包身份（22 个 .snap 仅版本行 7.1.0 → 7.1.0-crest.1） |
| `b711b198` | feat: 受管会话最小公共 seam 与禁降级守卫（P1，CrestCreates#197）；35 files +1010/-33 |
| `2f27f47f` | test: 补受管会话判别性用例与边界文档（P1 审查修订）；4 files +181/-12，产品源码零改动 |
| `9d192a74` | test: 同步测试数地板与声明口径（P1 审查修订）；4 files +9/-9（1735 / 825 / 743 / 267） |

实现要点（评审参照）：`DataSession.AttachManaged` 完整校验链（空参→连接 Open→options 校验→
拒绝读连接路由→拒绝会话 SQL→事务存活→事务连接引用相等）后以 `ownsConnection:false` 借入；
`ManagedSessionLease` 以引用相等持有连接/事务，`IsValid` 不承诺服务端结算态；
`EnsureNotManaged` 在 UseTransaction/BeginTransaction/ForParallelReads/Reconnect/
ExecuteWithResilience 六个降级入口 fail-closed；`DisposeCoreAsync` 只释放租约、
受管会话永不入池。

## 代表性全量运行（E-2）

修订 head `9d192a74` 重跑 Integration 全量 4 次（串行）；每个日志首部六行元数据
（`# run` / `# head` / `# branch` / `# start` / `# cmd` / `# exit`，尾部 `# end`）：

| run | 开始（+08:00） | head | 命令要点 | 退出码 | 结果 | 日志 |
| --- | --- | --- | --- | --- | --- | --- |
| r1 | 2026-12-05T10:06:04 | `9d192a74` | 全量（含 build） | 2 | **红** 742/743（soak） | [integration-r1.log](logs/integration-r1.log) |
| r2 | 2026-12-05T10:08:38 | `9d192a74` | 全量 `--no-build` | 0 | **绿** 743/743 | [integration-r2.log](logs/integration-r2.log) · [报告](logs/integration-r2.tunit-report.json) |
| r3 | 2026-12-05T10:12:23 | `9d192a74` | 全量 `--no-build` | 2 | **红** 742/743（soak） | [integration-r3.log](logs/integration-r3.log) |
| r4 | 2026-12-05T10:14:50 | `9d192a74` | 全量 `--no-build` | 0 | **绿** 743/743 | [integration-r4.log](logs/integration-r4.log) |

2026-12-03 的历史日志（Integration 2 红 2 绿、冻结基线对照、旧 AOT 与 11/11 契约等）已移入
[`logs/history-20261203/`](logs/history-20261203/)，无逐次元数据头，仅作时序参考，不作为
计数证据；原「共 6 次运行、4 红 2 绿」统计声明按 E-2 撤回。基线对照日志
[baseline-integration-tests.log](logs/history-20261203/baseline-integration-tests.log) 仍被
诚实边界引用。

## sentinel 索引（P1，E-8 逐项）

| sentinel | 含义 | 出现位置 |
| --- | --- | --- |
| `env:npgsql=11.0.0.0` | 原生二进制内驱动版本（P1-7） | [原生运行](logs/aot-native-run.log) |
| `projection:dto-materialization PASSED` | DTO 投影物化 | 同上 |
| `crud:insert-get-update-concurrency PASSED` | CRUD + 并发更新 | 同上 |
| `json:owned-round-trip PASSED` | JSON 拥有集合往返 | 同上 |
| `bulk:insert-delete-soft-delete PASSED` | 批量插入/删除/软删 | 同上 |
| `migration:source-gen-ddl-idempotent PASSED` | 源生成 DDL 幂等迁移 | 同上 |
| `bulk:unnest-update-merge PASSED` | UNNEST 更新/合并 | 同上 |
| `query:pessimistic-locks PASSED` | 悲观锁查询 | 同上 |
| `managed-session:borrow-guards-commit-rollback PASSED` | 原生二进制内借入参与 commit/rollback、拒绝自治事务/重绑/并行读、Dispose 后租约释放 | 同上 |
| `managed-session:backend-termination in-flight-exception=Npgsql.PostgresException` | 后端终止后在途异常的实际类型（不再按形状白名单收窄，P1-7） | 同上 |
| `managed-session:backend-termination-fail-closed PASSED` | 原生二进制内 pg_terminate_backend 后不重连、读写 fail-closed | 同上 |
| `PalORM AOT PG verification PASSED` | 总 sentinel：上述 10 场景全通过 | 同上 |
| `EXIT=0` | 原生产物真实退出码（直接运行重定向捕获，非管道码） | 同上 |

## 状态记录（原 memory.md，E-1 并入）

P1 状态：fork 分支 `crest/p1-managed-session` head `9d192a74`；代码侧 PR
OrchesAdam/PalORM#1；证据侧 PR OrchesAdam/CrestCreates#204；G0 基线 `f3119749`
（tag `crest/7.1.0-crest.1`，结论按 #203「已知红」修订）；`7.1.0-crest.2` 已 vendored 于
CrestCreates `third_party/palorm-feed/`。`memory.md` 已按 #206 从 master 移除，本 PR
不再改动该文件（rebase 时丢弃原记录提交）。

## 复跑

离线复核归档：冻结元数据、运行日志元数据头与计数、地板断言行、文档一致性、抖动归因、
原生 stdio 全文与 ELF 记录。无需数据库与 fork 工作区。

```bash
python verify-p1-evidence.py
```

完整重跑需要 fork 工作区（`/home/orches/workspace/PalORM`）与专属 loopback
PostgreSQL 16.16（`cc-197-pg`，38645）与 MySQL（`cc-197-mysql`，3306）。
命令清单与工具链版本见 [freeze-metadata.txt](freeze-metadata.txt)；串行执行（不得并行）。
运行日志用如下模板采集元数据头（E-2）：

```bash
{ echo "# run: <name>"; echo "# head: $(git rev-parse HEAD)"; \
  echo "# branch: $(git branch --show-current)"; echo "# start: $(date -Iseconds)"; \
  echo "# cmd: <完整命令>"; } > <log>
<命令> >> <log> 2>&1; rc=$?; \
  echo "# end: $(date -Iseconds)" >> <log>; echo "# exit: $rc" >> <log>
```

1. `dotnet run` 依次跑 Core / SourceGen / Integration 全量（Integration 需 PG+MySQL 双环境变量）。
2. 契约与故障专项：`--treenode-filter "/*/*/ManagedSessionContractTests/*"` 与
   `"/*/*/ManagedSessionPostgreSqlFaultTests/*"`（`--no-build`）。
3. 原生门禁：`dotnet publish test/PalORM.AotTest.Pg -p:PublishAot=true ... -o artifacts/aot/postgresql-p1rev3`，
   直接运行原生产物并重定向 stdio 全文，以 `file` 记录 ELF。
4. 地板：`dotnet run scripts/assert-test-counts.cs <project> <report.json>`（精确 passed）
   与 `--families`（>= 语义）；文档：`dotnet run scripts/doc-consistency-check.cs`。

注：r2–r4 的 `--no-build` 测试二进制由 r1 在 `9d192a74` 上构建；`9d192a74` 与 `2f27f47f`
的 `src/`、`test/` 代码等同（差异仅 docs/json 地板与声明口径）。

## 审查修订对照（E-1..E-8）

| 项 | 处置 |
| --- | --- |
| E-1 memory.md 冲突 | 分支已 rebase 到 master；记录提交在 rebase 时丢弃（`memory.md` 不再改动），状态记录并入本 README「状态记录」节 |
| E-2 运行统计与日志不匹配 | 「6 次/4 红 2 绿」统计撤回；12-03 日志移入 `logs/history-20261203/`（无逐次元数据头，仅时序参考）；修订 head 重跑代表性 4 次（r1–r4），每次日志首部含 HEAD/命令/开始时间/run 序号/退出码 |
| E-3 故障口径含自持会话 | 证据表拆分为「受管 2/2 + 基线结算 1/1」，后者明确标注非受管路径、不计入受管证据 |
| E-4 基线快照红未披露 | 证据表新增「冻结基线 SourceGen 277/278（红）→ `0eebacd1` 修复 → 278/278」一行，并链接 #203 的「已知红」冻结结论修订 |
| E-5 校验器断言过宽 | `verify-p1-evidence.py` 改为精确行匹配：`passed=743 skipped=0 externalDb=267`、`passed=825`、`passed=278`、`通过: 11  失败: 0  跳过: 1`、D10 实测 1735 |
| E-6 rollForward 误写 | freeze-metadata 更正为 `"disable"` 并附 `global.json` 原文 |
| E-7 强制要求红日志 | 校验改为精确断言「2 红 r1/r3（各失败 1，soak）+ 2 绿 r2/r4」并与 README「2 红 2 绿」口径一致；红运行均核对 soak 用例名与非零退出 |
| E-8 原生日志无场景枚举 | 原生程序逐项打印 PASSED（10 场景），`aot-native-run.log` 归档 stdio 全文（含驱动版本、在途异常实际类型、EXIT=0） |

## 诚实边界

- **soak 抖动的既有性（如实归档）**：`Soak_ThreeConsecutiveRounds_ZeroInvariantViolations`
  在修订 head `9d192a74` 的代表性 4 次全量中出现 **2 次失败、2 次全绿**（形态「归还后
  IdleCount≠4，期望容量上界 4」——worker 归还与轮末断言的时序竞态，负载越高越易触发），
  单跑恒绿（历史隔离运行 2/2 绿，见 12-03 归档）；冻结基线 `f3119749` 全量对照**同样复现**
  同型失败（727 总/2 失败），见
  [基线对照](logs/history-20261203/baseline-integration-tests.log)。
  P1 代码路径与池路径封闭（受管会话永不入池、池化实例 `_managedLease` 恒 null），
  判定为**既有负载敏感缺陷，与 P1 无关**；绿运行以 r2/r4（743/743，含 externalDb 267 地板，
  见 [地板断言](logs/floor-assert-integration.log)）为最终回归记录。红运行 r1/r3 保留归档
  以证明抖动在修订 head 仍可复现（E-7 的「红存在」面）。
- 基线对照同时出现 `E9_PostgreSql_NonUtcDateTime_IsNormalizedToUtc` 的 42710
  （type `palorm_biz` already exists）并发 DDL 竞态；环境核查确认库内无残留类型与测试 schema，
  属另一既有抖动候选，与 P1 无关。
- 仅 linux-x64、PostgreSQL 方言、net11.0 单 TFM；不推导其他 RID/ORM/方言/TFM。
- 原生门禁只覆盖 AotTest.Pg 内联的两组受管场景（借入/守卫/结算 + 后端终止）；
  `ManagedSessionPostgreSqlFaultTests` 其余切点（自持提交超时 Unknown）只在 JIT 故障套件覆盖，
  不构成原生执行声明。
- 受管契约不承诺：并发互斥、崩溃恢复、隔离级别等价、服务端结算态探测；
  租约 `IsValid` 有效性以客户端事务存活判定为准。
- P1 只改 fork 源码/测试/生成快照与 PalORM 自身文档计数；产品包身份保持
  `7.1.0-crest.2`（源 `b711b198`），未重打包、未改版本、未新建 tag、未动上游 CI
  （G0-4 的上游红门记录保持不变）。
