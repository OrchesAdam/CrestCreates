# Issue 197 P1 受管会话契约门记录

> **归档说明（2026-12-03）**：本目录是 Issue #197 P1（PalORM fork 受管会话契约）的执行证据归档。
> 证据身份：fork 分支 `crest/p1-managed-session` head `b711b198`（基线为 G0 冻结
> `f311974924febc56ca31df6a29b11dfe6b6ab76b`，上游 `6360a997`），包身份保持
> `CrestCreates.PalORM.* 7.1.0-crest.1` 不变。与 G0 的关系：G0 记录基线资格与 RED 探针；
> 本目录记录 P1 最小公共 seam 落地后的 G1 验收（真实 PostgreSQL 外部事务/故障契约套件、
> 独立会话回归、原生 publish/link/run）。

执行日期 2026-12-03，linux-x64。P1 实现只改 fork 仓库源码与测试；消费者/夹具源码、
全部日志与复跑命令随本目录归档，原生二进制不入库（以 `file` 记录与 sentinel 为证）。

## P1 契约与 G1 结果

P1 契约（spec §3.2）五项：①借入（绑定调用方连接 + 已开启事务，不自建第二连接）；
②租约与身份（释放/过期会话读写 fail-closed）；③禁降级（关闭重连、读路由、并行读独立连接、
自治 commit/rollback、隐式回填重放）；④清理（只释放会话自身）；⑤结算
（Committed/KnownRollback/Unknown 可观察）。

| G1 验收项 | 结果 | 证据 |
| --- | --- | --- |
| 真实 PostgreSQL 外部事务契约套件 | `ManagedSessionContractTests` **11/11** 通过（借入绑定/租约身份/禁降级五项/清理/结算）；JIT 真实 PG（cc-197-pg 16.16） | [契约套件日志](logs/managed-contract-tests.log) |
| 真实 PostgreSQL 故障切点套件 | `ManagedSessionPostgreSqlFaultTests` **3/3** 通过：pg_terminate_backend 后不重连 fail-closed、借入事务 COMMIT 被服务端终止后 fail-closed、自持提交超时 Unknown；专属串行键 `FaultInjectionPgConnectionReset` | [故障套件日志](logs/managed-fault-tests.log) |
| 独立会话回归（回归地板） | Core **824/824**、SourceGen **278/278**、Integration **741/741**（绿运行）；地板 Integration passed 727→**741**、externalDatabase 251→**265**、sourceMarkers 1718→**1732** | [Core](logs/core-tests.log) · [SourceGen](logs/sourcegen-tests.log) · [Integration 绿](logs/integration-tests-final.log) · [地板断言](logs/floor-assert.log) |
| 原生 publish/link/run | AotTest.Pg 新增受管场景内联主流程：`managed-session:borrow-guards-commit-rollback`、`managed-session:backend-termination-fail-closed` 两 sentinel + 总 sentinel，原生产物直接运行 **EXIT=0**；ELF pie x86-64（14.5 MB） | [发布](logs/aot-publish.log) · [原生运行](logs/aot-native-run.log) · [ELF](logs/aot-native-file.log) |
| 文档与计数一致性 | `doc-consistency-check` 全过（含 D10 三处 [Test] 声明 1732 同步） | [一致性检查](logs/doc-consistency-check.log) |

P1 提交（fork `crest/p1-managed-session`，基线 `f3119749`）：

| 提交 | 内容 |
| --- | --- |
| `0eebacd1` | test: 重录生成快照基线为 crest.1 包身份（22 个 .snap 仅版本行 7.1.0 → 7.1.0-crest.1） |
| `b711b198` | feat: 受管会话最小公共 seam 与禁降级守卫（P1，CrestCreates#197）；diffstat 35 files +1010/-33 |

实现要点（评审参照）：`DataSession.AttachManaged` 完整校验链（空参→连接 Open→options 校验→
拒绝读连接路由→拒绝会话 SQL→事务存活→事务连接引用相等）后以 `ownsConnection:false` 借入；
`ManagedSessionLease` 以引用相等持有连接/事务，`IsValid` 不承诺服务端结算态；
`EnsureNotManaged` 在 UseTransaction/BeginTransaction/ForParallelReads/Reconnect/
ExecuteWithResilience 六个降级入口 fail-closed；`DisposeCoreAsync` 只释放租约、
受管会话永不入池。

## sentinel 索引（P1）

| sentinel | 含义 | 出现位置 |
| --- | --- | --- |
| `managed-session:borrow-guards-commit-rollback PASSED` | 原生二进制内借入参与 commit/rollback、拒绝自治事务/重绑/并行读、Dispose 后租约释放 | [原生运行](logs/aot-native-run.log) |
| `managed-session:backend-termination-fail-closed PASSED` | 原生二进制内 pg_terminate_backend 后不重连、读写 fail-closed | [原生运行](logs/aot-native-run.log) |
| `PalORM AOT PG verification PASSED` | 总 sentinel：既有 CRUD/投影/bulk/JSON/migration 场景 + 受管场景全通过 | [原生运行](logs/aot-native-run.log) |
| `EXIT=0` | 原生产物真实退出码（直接运行重定向捕获，非管道码） | [原生运行](logs/aot-native-run.log) |

## 复跑

离线复核归档：冻结元数据、套件计数、sentinel、ELF 记录、地板与文档一致性断言。
无需数据库与 fork 工作区。

```bash
python verify-p1-evidence.py
```

完整重跑需要 fork 工作区（`/home/orches/workspace/PalORM`）与专属 loopback
PostgreSQL 16.16（`cc-197-pg`，38645）与 MySQL（`cc-197-mysql`，3306）。
命令清单与工具链版本见 [freeze-metadata.txt](freeze-metadata.txt)；串行执行（不得并行）：

1. `dotnet run` 依次跑 Core / SourceGen / Integration（Integration 需 PG+MySQL 双环境变量）。
2. 契约与故障专项：`--treenode-filter "/*/*/ManagedSessionContractTests/*"` 与
   `"/*/*/ManagedSessionPostgreSqlFaultTests/*"`（`--no-build`）。
3. 原生门禁：`dotnet publish test/PalORM.AotTest.Pg -p:PublishAot=true ... -o artifacts/aot/postgresql-p1evidence`，
   直接运行原生产物并以 `file` 记录 ELF。
4. 地板：`dotnet run scripts/assert-test-counts.cs <project> <report.json>`（精确 passed）
   与 `--families`（>= 语义）；文档：`dotnet run scripts/doc-consistency-check.cs`。

## 诚实边界

- **soak 抖动的既有性（如实归档）**：`Soak_ThreeConsecutiveRounds_ZeroInvariantViolations`
  在 P1 树共 6 次全量运行中出现 4 次失败、2 次全绿（形态「归还后 IdleCount=1/2/3，
  期望容量上界 4」——worker 归还与轮末断言的时序竞态，负载越高越易触发），单跑恒绿；
  冻结基线 `f3119749` 全量对照**同样复现**同型失败（727 总/2 失败），
  见 [flake 记录一（证据重跑）](logs/integration-tests.log)、
  [flake 记录二（try1）](logs/integration-tests-try1-flake.log) 与
  [基线对照](logs/baseline-integration-tests.log)。P1 代码路径与池路径封闭（受管会话永不入池、
  池化实例 `_managedLease` 恒 null），判定为**既有负载敏感缺陷，与 P1 无关**；
  绿运行以 [Integration 绿（6 次中第 2 与第 6 次）](logs/integration-tests-final.log) 为最终回归记录
  （741/741，含跳过 0 与 externalDb 265 地板，见 [地板断言](logs/floor-assert.log)）。
- 基线对照同时出现 `E9_PostgreSql_NonUtcDateTime_IsNormalizedToUtc` 的 42710
  （type `palorm_biz` already exists）并发 DDL 竞态；环境核查确认库内无残留类型与测试 schema，
  属另一既有抖动候选，与 P1 无关。
- 仅 linux-x64、PostgreSQL 方言、net11.0 单 TFM；不推导其他 RID/ORM/方言/TFM。
- 原生门禁只覆盖 AotTest.Pg 内联的两组受管场景（借入/守卫/结算 + 后端终止）；
  `ManagedSessionPostgreSqlFaultTests` 其余切点（自持提交超时 Unknown）只在 JIT 故障套件覆盖，
  不构成原生执行声明。
- 受管契约不承诺：并发互斥、崩溃恢复、隔离级别等价、服务端结算态探测；
  租约 `IsValid` 有效性以客户端事务存活判定为准。
- P1 只改 fork 源码/测试/生成快照与 PalORM 自身文档计数；未重打包、未改版本、
  未新建 tag、未动上游 CI（G0-4 的上游红门记录保持不变）。
