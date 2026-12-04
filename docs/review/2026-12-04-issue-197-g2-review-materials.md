# Issue #197 P2 — G2 复审材料

> 材料性质：作者提供的复核入口与证据索引，**不是放行结论**。G2 放行 / 有条件放行 / 不放行由复审方独立裁定；
> 本材料不包含合并动作，PR #205 保持 OPEN，等待复审裁定。
>
> 日期：2026-12-04（R4-G 治理项后；G2 已由独立复审裁定「放行，阻断项无」）
> 关联：Issue #197（G2 定义见 §4 路线表）· PR #205 · 证据记录 [logs/issue-197-p2/g2/README.md](../../logs/issue-197-p2/g2/README.md)
>
> R4-G 变更：回应复审四项非阻断登记——开始准入关闭 Abandon→Begin→Commit 链、补两条 fail-closed
> 回归（PG 套件 24→26）、登记 `Dispose`/`Abandon` 回滚方向边界、修正历史日志追溯注记。

## 0. 给复审方的三句话

1. 待判定项：**G2 = existing applicable UoW provider tests + real PostgreSQL failure evidence**（Issue #197 §4）——已裁定放行。
2. 当前对象：R4 两项 P1 修复 + R4-G 治理项（Begin 准入、两条 fail-closed 回归）；基线 `89e8418f`，HEAD 为分支最新提交。
3. 独立复核最小路径：§4.2 的两条命令（预期 `70/70`、`26/26`）+ §6 的负控矩阵；全量五步回归是加分项，不替代最小路径。

## 1. 身份与边界（先钉住复核对象）

| 项 | 值 |
| --- | --- |
| 仓库 | `OrchesAdam/CrestCreates` |
| PR | #205 `feat(persistence): PalORM UoW provider adapter + G2 real PostgreSQL evidence (#197 P2)`，状态 OPEN |
| 分支 | `feat/issue-197-p2-palorm-uow-20261203` |
| HEAD | `b4eeed7a5e44085452b55f042d63e5a813ca1d94`（R4 修复提交） |
| 基线（merge-base） | `89e8418f4ddb0b7ba2c662a3b50ff763e41ba4c1`（PR #202 合并点） |
| 变更规模 | 42 文件，+4382 / −1（`git diff --stat 89e8418f..b4eeed7a`） |
| PalORM 冻结包 | `CrestCreates.PalORM.Core` / `.PostgreSql` **7.1.0-crest.2**，fork 来源 `b711b198`（G1），SHA256 见 §5 |
| 工具链 | SDK 11.0.100（`global.json` 钉版），linux-x64，JIT |
| 数据库 | 专用 PostgreSQL 16.16 alpine，`127.0.0.1:38645`，`POSTGRES_HOST_AUTH_METHOD=trust` |
| 工作树 | 干净（`git status --porcelain` 为空） |

**G1 前置**：crest.2 由 fork 仓库 `OrchesAdam/PalORM` 的 `b711b198` 在 P1 冻结（上游基线 `6360a997`），
本次 P2 未改动冻结包字节。P2 只消费其受管会话 seam（`DataSession.AttachManaged` / `ManagedSessionLease`）。

PR #205 现有 4 条逐项回复评论（GitHub issue comments），无正式 review 记录；PR 分支当前未报告 CI checks。
本材料不改变该状态，G2 裁定以复审方结论为准。

**不在本材料范围**：P3 查询面、P5 原生执行与业务主链、其他方言/RID、CAP/runtime 组合、EF Provider 的同等结算收口。

## 2. G2 判据 → 材料落点

| G2 要素 | 本材料落点 | 复核方式 |
| --- | --- | --- |
| existing applicable UoW provider tests | `CrestCreates.OrmProviders.Tests` 的 `PalOrm` 套件（70 例：10 行为 + 52 守卫词法 + 5 注册 + 1 公开面 + 2 快照） | §4.2 命令 1；§5 日志 6 |
| real PostgreSQL failure evidence | `CrestCreates.IntegrationTests` 的 `PalOrmUnitOfWork` 套件（26 例：13 契约 + 6 故障 + 7 命令面） | §4.2 命令 2；§5 日志 7 |
| 攻击面负控（不是"能跑通"而是"绕过被拒且零落库"） | §6 矩阵：参与者结算、参与者重开事务（R4-G Begin 准入）、双面命令、转义字符串走私、事务控制命令 | 阅读断言 + §6.1 变异复跑 |
| 结算分类与资源回收 | 契约矩阵：Unknown ≠ Committed ≠ RolledBack；`pg_stat_activity` 连接 1→0 | §6 矩阵；g2 README 契约表 |
| 证据可追溯 | 9 份绿色日志归档入库（含 R4-G 构建日志）；包哈希入库；RED 先行日志入库 | §5；`sha256sum` 对照 |

## 3. R4 两项修复

### 3.1 [P1] Required 参与者可直接结算 owner 事务

**根因**：内核 `CreateJoined` 复用 `owner._unitOfWork`（同一 Provider 实例），join 参与者的
`IUnitOfWorkScope.UnitOfWork` 因而指向 owner 的 adapter 实例；adapter 的
`CommitTransactionAsync` / `RollbackTransactionAsync` 原本不区分"谁在调用"，参与者据此可提前提交。

**修复机制**（引用相等，而非权限推断）：

1. 内核新增当前帧读入口 [UnitOfWorkExecutionContext.cs#L152-L157](../../src/Persistence/CrestCreates.Data.Abstractions/UnitOfWorkExecutionContext.cs#L152-L157)
   `TryGetCurrentFrameSource(out source)`：返回当前 AsyncLocal 链上**最近**的受管帧载体，
   **不解析 owner**，因此 join 帧（`IsOwner=false`）同样可见——这正是核验所需的"调用帧"。
2. adapter 在 Begin 成功时捕获发起帧 [PalOrmUnitOfWork.cs#L162-L165](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L162-L165)
   （`_ownerFrameSource`）。
3. 显式结算入口 [PalOrmUnitOfWork.cs#L183-L224](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L183-L224)（Commit）与
   [PalOrmUnitOfWork.cs#L230-L268](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L230-L268)（Rollback）
   在事务存在时调用 [EnsureOwnerSettlement#L354-L379](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L354-L379)，
   以 `ReferenceEquals(当前帧载体, 发起 Begin 的帧载体)` 判定；不等即抛 `InvalidOperationException`，消息点名 owner 结算权。
4. 帧载体唯一性前提：每个 `UnitOfWorkScope` 各自 `private readonly ... _tokenSource = new()`，
   join scope 也是新实例并 `Push` 自己的帧（[UnitOfWorkScope.cs#L32](../../src/Persistence/CrestCreates.Data.Abstractions/UnitOfWorkBase/UnitOfWorkScope.cs#L32)、
   [#L74](../../src/Persistence/CrestCreates.Data.Abstractions/UnitOfWorkBase/UnitOfWorkScope.cs#L74)、
   [#L114-L137](../../src/Persistence/CrestCreates.Data.Abstractions/UnitOfWorkBase/UnitOfWorkScope.cs#L114-L137)）。
   因此 owner 与 join 的引用相等判定不可能"同为真"。

**判定表**（供复审逐行对照代码）：

| Begin 时可见帧 | 结算时可见帧 | 结果 | 依据 |
| --- | --- | --- | --- |
| owner 帧 A | 同一 owner 帧 A | 允许 | `ReferenceEquals` 为真 |
| owner 帧 A | join 帧 B（最近可见） | 拒绝，消息含 "owner" | 引用不等 |
| owner 帧 A | 无帧（scope 外） | 拒绝 | `_ownerFrameSource` 非 null 且无可见帧 |
| 无帧（单元直连） | 无帧 | 允许（既有语义） | 两侧均 null |
| 无帧 | 任意帧 | 拒绝（fail-closed） | 见 §8 已知语义边界 ① |

**Abandon 路径**：[AbandonPendingWork#L434-L520](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L434-L520) 直接 `_transaction.Rollback()`，
**不经** `EnsureOwnerSettlement`。方向仅为回滚/释放，不构成提前提交，故安全；该分支的 Unknown 分类由既有故障套件覆盖。

### 3.2 [P1] SQL 校验与执行可读取到不同命令文本

**根因**：`ExecuteAsync` / `ScalarAsync` 先读取 `FormattableString.Format` 做守卫校验，再把**原对象**交给 PalORM，
PalORM 执行时再读一次 `Format`。可变实现（每次读取返回不同文本）可在"校验通过"与"真正执行"之间换语句，
例如第二次文本追加 `; COMMIT`，从而绕过守卫提前提交。

**修复机制**（消除 TOCTOU）：

- 新增 [PalOrmCommandSnapshot.cs#L14-L25](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmCommandSnapshot.cs#L14-L25)：
  **校验前唯一一次**读取 `Format` / `ArgumentCount` / 各参数，用 `FormattableStringFactory.Create` 固化为不可变快照。
- [ExecuteAsync#L293-L309](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L293-L309) 与
  [ScalarAsync#L315-L331](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L315-L331) 统一执行序列：
  `Capture(原对象)` → `Guard.EnsureNoTransactionControl(快照.Format)` → `session.Execute/Scalar(快照)`。
  守卫与执行读取的是**同一个快照对象**，不存在第二次读取原对象的机会。
- 参数值本身不做深拷贝：守卫只检查语句结构（`Format`），插值参数不参与结构判定，因此参数对象的可变性
  不构成同类绕过；这一点见 §8 边界 ③。

**覆盖测试**：`MutatingFormattableString`（[PalOrmUnitOfWorkCommandSurfaceTests.cs#L314-L334](../../tests/Framework/Web/CrestCreates.IntegrationTests/PalOrmUnitOfWorkCommandSurfaceTests.cs#L314-L334)）
首读返回安全文本、次读返回带 `; COMMIT` 的文本：
`Execute_runs_the_validated_snapshot_not_a_mutated_second_read`（[#L253-L282](../../tests/Framework/Web/CrestCreates.IntegrationTests/PalOrmUnitOfWorkCommandSurfaceTests.cs#L253-L282)）与
`Scalar_runs_the_validated_snapshot_not_a_mutated_second_read`（[#L285-L312](../../tests/Framework/Web/CrestCreates.IntegrationTests/PalOrmUnitOfWorkCommandSurfaceTests.cs#L285-L312)）。
无 DB 侧另有 `PalOrmCommandSnapshotTests` 冻结首读与重复读取稳定性。

### 3.3 R4-G 治理项（G2 放行后，回应复审四项非阻断登记）

1. **开始准入关闭 Abandon→Begin→Commit 链**：`BeginTransactionAsync` 入口新增
   [EnsureOwnerFrameMayBegin#L338-L352](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs#L338-L352)——
   最近可见帧为 join 帧（`IsOwner=false`）时确定性拒绝（消息含 "owner frame"）；
   owner 帧（`IsOwner=true`）与无帧直连保持既有语义。共享实例不能被参与者帧重新占用。
2. **`Dispose`/`AbandonPendingWork` 回滚方向：登记，不加帧准入**——两者只回滚/释放、不提交，
   不能使未提交工作持久化；契约登记为「共享 UoW 的释放/终结只由内核驱动，参与者经公开面调用属 API 误用」。
3. **fail-closed 回归**：`Owner_settlement_is_rejected_while_a_join_frame_is_the_nearest_visible`
   （[#L353](../../tests/Framework/Web/CrestCreates.IntegrationTests/PalOrmUnitOfWorkCommandSurfaceTests.cs#L353)，§6 R4G-2）
   固定 §8 边界 2——提交派发前被拒落 Unknown+Failed、数据库 0 行；对应负控
   `Participant_cannot_restart_the_shared_transaction_after_abandoning_it`
   （[#L315](../../tests/Framework/Web/CrestCreates.IntegrationTests/PalOrmUnitOfWorkCommandSurfaceTests.cs#L315)，§6 R4G-1）。
4. **历史日志追溯**：g2 README 的 v2/R2/R3 套件数字为当时值；`green/` 日志按路径被最新运行覆盖，
   历史数字以各表记录为准，不得从这些文件复核。

## 4. 独立复跑

### 4.1 前置

- SDK：`dotnet --version` = `11.0.100`（与 `global.json` 一致）。
- 数据库：任意可丢弃的 PostgreSQL 16 实例；本材料证据使用专用容器：

```bash
podman run -d --name cc-197-pg -e POSTGRES_HOST_AUTH_METHOD=trust \
  -p 127.0.0.1:38645:5432 docker.io/library/postgres:16-alpine
```

- 连接串环境变量（测试自建 schema 隔离，可指向空实例）：

```bash
export CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres'
```

### 4.2 最小复核路径（本次材料准备已重跑，均通过）

```bash
# 1) 无 DB 的 PalORM 套件：预期 Passed 70, Failed 0
dotnet test tests/Persistence/CrestCreates.OrmProviders.Tests/CrestCreates.OrmProviders.Tests.csproj \
  -c Debug --filter "FullyQualifiedName~PalOrm"

# 2) 真实 PG 的 PalORM UoW 套件：预期 Passed 26, Failed 0
dotnet test tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj \
  -c Debug --filter "FullyQualifiedName~PalOrmUnitOfWork"
```

> 若先单独构建过解决方案，可加 `--no-build`；未构建时去掉。两条命令串行执行，不要并行。
> R4-G 重跑环境为 2026-12-04、分支 HEAD（R4-G 提交）、容器 `cc-197-pg`，结果 `70/70` 与 `26/26`；
> R4 轮同一路径为 `70/70` 与 `24/24`。

### 4.3 全量五步回归（可选，命令形态与归档日志一一对应）

环境变量矩阵见 [infra/README.md](../../infra/README.md)（`CREST_RUNTIME_PG_CONNECTION`、`CREST_HELPDESK_TEST_PG_CONNECTION` 等；
完整矩阵含 HealthConnectivity/RabbitMQ/CAP）。串行、一次一个套件：

```bash
dotnet build CrestCreates.slnx -c Debug
dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj -c Debug --no-build
dotnet test tests/Persistence/CrestCreates.OrmProviders.Tests/CrestCreates.OrmProviders.Tests.csproj -c Debug --no-build
dotnet test tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj -c Debug --no-build
dotnet test samples/SaaSHelpdesk/SaaSHelpdesk.Tests/SaaSHelpdesk.Tests.csproj -c Debug --no-build
```

### 4.4 核对归档日志

```bash
grep -H "Passed!" logs/issue-197-p2/green/*.log
sha256sum logs/issue-197-p2/green/*.log third_party/palorm-feed/*.nupkg
```

期望摘要行见 §5。若哈希与 §5 不一致，说明日志已被改动，应以重跑结果为准。

## 5. 证据索引（9 份绿色日志 + 包哈希）

| # | 日志 | 套件 / 过滤 | 期望摘要 | SHA256 |
| --- | --- | --- | --- | --- |
| 1 | [solution-build.log](../../logs/issue-197-p2/green/solution-build.log) | 根 `CrestCreates.slnx` 构建 | `27 个警告` / `0 个错误`；无 `Data.PalORM` 告警 | `e1be45debc1b1803be5896ce1ec35e805648009fc394572e4c234e92045f7d24` |
| 2 | [dependency-boundaries-green.log](../../logs/issue-197-p2/green/dependency-boundaries-green.log) | DependencyBoundaries 全量 | `Passed 323` | `811b0851adb7713bc19b77b947f825f126f5d48abee0725b6fbf60f10a8c670b` |
| 3 | [ormproviders-full-green.log](../../logs/issue-197-p2/green/ormproviders-full-green.log) | OrmProviders 全量 | `Passed 485` | `42de1faef3e60fa4985303b8b80baab650300eb4e8968938affdec1588de29dc` |
| 4 | [integration-full-green.log](../../logs/issue-197-p2/green/integration-full-green.log) | IntegrationTests 全量（含 HealthConnectivity） | `Passed 129` | `2f7e15865678da947f98fc42e77342b8b6be4737ba52a00bf552443f8676fd5a` |
| 5 | [helpdesk-full-green.log](../../logs/issue-197-p2/green/helpdesk-full-green.log) | SaaSHelpdesk 全量 | `Passed 334` | `f36c015679fef8a39cefe26960232ff58adbecb3a7d94ed4236e96cba4fb25ed` |
| 6 | [ormproviders-palorm-green.log](../../logs/issue-197-p2/green/ormproviders-palorm-green.log) | OrmProviders `FullyQualifiedName~PalOrm` | `Passed 70` | `c6bf8a91600840ee028c98164b3b826e1db77e810a58351fa0d5dd8132f3d66a` |
| 7 | [pg-green.log](../../logs/issue-197-p2/green/pg-green.log) | IntegrationTests `FullyQualifiedName~PalOrmUnitOfWork` | `Passed 26` | `937e13968617f81290fc44cad90d64f3551529f2d73abde897dafc9f6f409ddf` |
| 8 | [ormproviders-green.log](../../logs/issue-197-p2/green/ormproviders-green.log) | 早期行为 + 注册子集（历史留存） | `Passed 15` | `707bf584f891c5105d036fe6a2d8c1ef4d73565521dda1a40a2dc92d2baf39ec` |
| 9 | [r4g-build.log](../../logs/issue-197-p2/green/r4g-build.log) | R4-G 项目构建（Data.PalORM + IntegrationTests） | `0 个错误` | `b9ceec695d686d670c0d49ec50528053ec3d8f91362d1e7e519129eebe883ec6` |

第 8 份为 P1 阶段（2026-12-03）行为 10 + 注册 5 的历史绿灯，**不参与 R4-G 计数**；
R4-G 权威计数为第 6、7 份（70 / 26），全量回归为第 3、4 份（485 / 129）。RED 先行日志：
`logs/issue-197-p2/red/ormproviders-red.log`（11 failed / 3 passed）、`logs/issue-197-p2/red/pg-red.log`（9 failed）。

冻结包哈希（与 [third_party/palorm-feed/README.md](../../third_party/palorm-feed/README.md) 一致）：

| 包 | SHA256 |
| --- | --- |
| `CrestCreates.PalORM.Core.7.1.0-crest.2.nupkg` | `3ee99b47d8bf2413f948ce61f88c9553c432118b4d74256eaa1b7d41e91e34fb` |
| `CrestCreates.PalORM.PostgreSql.7.1.0-crest.2.nupkg` | `16f78d1d2f586116b2bf85979cf19af2cfea322914344a463cfc5a68e0e4dd37` |

## 6. G2 负控矩阵（真实 PG）

| ID | 场景 | 攻击 / 注入 | 期望可观测结果 | 测试 |
| --- | --- | --- | --- | --- |
| R4-1 | 参与者不得结算 | owner + join 双 scope（断言同一 Provider 实例）；参与者写 1 行后直接 `Commit`/`Rollback` | 两次均抛 `InvalidOperationException`（消息含 `owner`）；独立连接始终 **0 行**；join 完成、owner 回滚后 **0 行** | `Participant_cannot_settle_the_owner_transaction_and_owner_rollback_lands_nothing` |
| R4-2 | Execute 双面命令 | 首读安全 `INSERT`，次读同语句 + `; COMMIT` | 执行首读文本；事务内 `note=snapshot-safe`；独立连接 **0 行**；回滚后 **0 行** | `Execute_runs_the_validated_snapshot_not_a_mutated_second_read` |
| R4-3 | Scalar 双面命令 | 首读 `SELECT 1`，次读 `SELECT 1; COMMIT`；已有待提交插入 | 返回 `1`；独立连接仍 **0 行**（未被提前提交）；回滚后 **0 行** | `Scalar_runs_the_validated_snapshot_not_a_mutated_second_read` |
| R4G-1 | 参与者不得重开共享事务 | join 帧内 `AbandonPendingWork`（登记边界：仅丢弃）后调 `BeginTransactionAsync` | 被拒（消息含 `owner frame`）；Abandon 后独立连接 **0 行**（只丢弃、不提交） | `Participant_cannot_restart_the_shared_transaction_after_abandoning_it` |
| R4G-2 | 结算仅 owner 帧 | join 帧存活且为最近可见帧时 owner `CompleteAsync` | 抛 `InvalidOperationException`（消息含 `owner`）；`State=Failed`、`TransactionOutcome=Unknown`；数据库 **0 行** | `Owner_settlement_is_rejected_while_a_join_frame_is_the_nearest_visible` |
| R3-1 | 公开面无可提交事务 | 属性入口与 ambient 入口取句柄并尝试转 `DbTransaction` | 两入口同一不透明对象；不可转换；公开面无 `Session`/`NativeTransaction` | `Business_entry_rejects_transaction_control_and_rollback_lands_nothing` + `PalOrmUnitOfWorkSurfaceTests` |
| R3-2 | 转义字符串走私 | `SELECT E'\''; COMMIT`、`SELECT 'a\''; COMMIT`、`SELECT U&'d\0061t\+000061'; COMMIT` | 全部被拒（消息含 `restricted PalORM unit-of-work command surface`）；事务内仍 1 行；独立连接 **0 行**；回滚后 **0 行** | 同上命令面测试 |
| R2-1 | 事务控制命令 | `COMMIT` / `END` / `ROLLBACK` / `SAVEPOINT` / `RELEASE` / `SET TRANSACTION` / `SELECT 1; COMMIT` | 全部被拒；事务仍可用；回滚零落库 | `Business_entry_rejects_transaction_control_and_rollback_lands_nothing` |
| v2-1 | 断线后写入不逃逸 | 事务内写 armed 行 → `pg_terminate_backend` → 再写 | 第二命令被借入事务存活守卫拒绝；`TransactionOutcome=Unknown`、`State=Failed`；armed 与逃逸行均 **0 行** | `Writes_after_backend_termination_fail_inside_the_managed_session_and_land_nothing` |
| v2-2 | aborted 事务不冒充提交 | 事务内制造 23505 并捕获 → Complete | flush 探针 `25P02`；`RolledBack`/`RolledBack`；`NotificationOutcome=None`；零发布；DB **0 行** | `Complete_after_a_caught_statement_error_reports_rollback_and_publishes_nothing` |
| 契约 | 提交/回滚/隔离/join/取消/回收/SQL 失败/后端终止 | 见 g2 README 契约表 | 提交持久、回滚丢弃、isolation 实测、连接 1→0、Unknown≠RolledBack | 13 例（`PalOrmUnitOfWorkPostgresTests`） |

完整矩阵与 Invariant 映射见 [logs/issue-197-p2/g2/README.md](../../logs/issue-197-p2/g2/README.md)。

### 6.1 复审方可自执行的负控（变异测试）

在**一次性 worktree** 内做，避免污染待审工作树：

```bash
git worktree add /tmp/cc-197-g2-mutation b4eeed7a
cd /tmp/cc-197-g2-mutation
```

**变异 A（快照失效）**：把 `PalOrmCommandSnapshot.Capture` 方法体首行改为 `return commandText;`，重建并运行：

```bash
dotnet build tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj -c Debug
CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres' \
dotnet test tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj -c Debug --no-build \
  --filter "FullyQualifiedName~Execute_runs_the_validated_snapshot"
```

预期 **FAIL**：第二次读取执行了 `; COMMIT`，独立连接读到 1 行，触发
"the mutated second text ... must never execute" 断言。若仍通过，说明该负控没有判别力，应判定证据不足。

**变异 B（结算守卫失效）**：在 `EnsureOwnerSettlement` 方法体首行插入 `return;`，重建并运行：

```bash
dotnet test tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj -c Debug --no-build \
  --filter "FullyQualifiedName~Participant_cannot_settle"
```

预期 **FAIL**：参与者提交成功，`ThrowAsync<InvalidOperationException>` 找不到异常。

两次变异之间先 `git checkout -- .` 恢复，再施加下一个变异；完成后
`git worktree remove /tmp/cc-197-g2-mutation --force` 清理。

## 7. 变更清单（`89e8418f..b4eeed7a`）

产品代码 9 文件（复核重点）：

| 文件 | 性质 | 复核关注点 |
| --- | --- | --- |
| [UnitOfWorkExecutionContext.cs](../../src/Persistence/CrestCreates.Data.Abstractions/UnitOfWorkExecutionContext.cs) | 修改（+14） | `TryGetCurrentFrameSource` 是否只读最近帧、不解析 owner |
| [OrmProvider.cs](../../src/Persistence/CrestCreates.Data.Abstractions/OrmProvider.cs) | 修改（+6/−1） | 枚举新增 `PalORM`，是否影响既有值顺序/持久化 |
| [PalOrmUnitOfWork.cs](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmUnitOfWork.cs) | 新增 706 行 | Begin 捕获、结算准入、快照路径、abandon 方向 |
| [PalOrmCommandSnapshot.cs](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmCommandSnapshot.cs) | 新增 27 行 | 唯一一次读取并固化 |
| [PalOrmTransactionControlGuard.cs](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/PalOrmTransactionControlGuard.cs) | 新增 272 行 | 词法矩阵与 fail-closed 形状限制 |
| [IPalOrmUnitOfWorkCommands.cs](../../src/Persistence/CrestCreates.Data.PalORM/UnitOfWork/IPalOrmUnitOfWorkCommands.cs) | 新增 23 行 | 公开面仅参数化命令，不暴露连接/事务 |
| [PalOrmUnitOfWorkServiceCollectionExtensions.cs](../../src/Persistence/CrestCreates.Data.PalORM/Extensions/PalOrmUnitOfWorkServiceCollectionExtensions.cs) | 新增 59 行 | `supportsRequiresNew: false`、能力声明 |
| [CrestCreates.Data.PalORM.csproj](../../src/Persistence/CrestCreates.Data.PalORM/CrestCreates.Data.PalORM.csproj) + `packages.lock.json` | 新增 | 依赖方向、冻结包版本钉住 |

测试 9 文件：Boundary 1（`PalOrmAdapterArchitectureTests`）、OrmProviders 5、Integration 3；两个测试 csproj 各 +1 引用。
配置/证据：`.gitignore`（放行 vendored nupkg）、`CrestCreates.slnx`、`Directory.Packages.props`、`nuget.config`（本地源 + source mapping）、
`third_party/palorm-feed/`（4 个 nupkg + README）、`docs/Feature/CapabilityMap.md`（项目准入）、`memory.md`、`logs/issue-197-p2/`。

R4-G 追加（`b4eeed7a` 之后的分支提交）：`PalOrmUnitOfWork.cs` +18（`EnsureOwnerFrameMayBegin` 开始准入）、
`PalOrmUnitOfWorkCommandSurfaceTests.cs` +72（两条治理回归）、g2 README 与 `memory.md` 治理记录、本材料同步。

## 8. 诚实边界

**作者声明的四条**：

1. 参与者结算收口在 **PalORM Provider**；EF Provider 的同等收口属内核级改造，**未实施**（其 CAP/lease 组合是受支持路径）。
2. SQL 守卫仍为**词法级 + 命令快照固化**；只约束受限命令面，不替代数据库权限。
3. **无新增原生门禁**；P2 不宣称 NativeAOT/trim，原生执行属 P5/G5。
4. `Dispose`/`AbandonPendingWork` 回滚方向**不加帧准入**（登记）：只回滚/释放、不提交；共享 UoW 的
   释放/终结只由内核驱动，参与者经公开面调用属 API 误用。参与者在 join 帧内 Begin 已被 R4-G 准入拒绝。

**证据性质与其它边界**：

- 「提交确认后清理失败」的执行证据来自**测试侧包装 Provider** 的连接释放叶子注入（委托真实 `PostgreSqlProvider`），
  不等价于生产 Npgsql 的真实释放故障。
- lease provider/borrower 未实现（留 P3/P5）；CAP/runtime 事务组合未探测；`RequiresNew` 不支持（BeginScope 期确定性拒绝）。
- 仅 PostgreSQL 16 / linux-x64 / JIT 宿主；不推导其他 Provider、RID 或 NativeAOT 状态。
- 结果均为**本地串行执行**，不是 GitHub Actions CI 运行（PR #205 当前未报告 checks）；复审应以复跑结果为准。
- 本次材料准备只重跑了 §4.2 两条最小路径；五步全量数字来自归档日志，未在本轮重跑。

**代码推导出的已知语义边界**（不包装，供复审判断是否需要登记为缺陷）：

1. **无帧 Begin + 有帧结算 → 拒绝**（§3.1 判定表第 5 行）。单元直连 Begin 后若在有受管 scope 的上下文中结算，
   会被 fail-closed 拒绝。当前行为套件只覆盖"直连且始终无帧"的提交路径；该交叉组合无测试（登记）。
2. **owner 在仍有 join 帧为最近可见帧时结算 → 拒绝**。正常内核路径要求 join 先完成/释放；该拒绝方向安全，
   已由 R4-G 回归固定（§6 R4G-2：Unknown+Failed、数据库 0 行）。
3. **快照只冻结语句结构与参数引用，不深拷贝参数对象**；参数不参与事务控制判定，故不构成 R4 同类绕过。
4. 守卫对合法但含 `E'plain'`、`U&...`、奇数反斜杠紧邻引号的语句**一律拒绝**（fail-closed），值应参数化。
5. **参与者 Abandon 本身仍是登记的 API 误用面**（R4-G）：仅丢弃不提交，其后 Begin 被准入拒绝；
   `Dispose` 同理只释放。

## 9. 裁定选项

| 裁定 | 含义 | 后续动作 |
| --- | --- | --- |
| 放行 G2 | §2 判据全部满足，无 P0/P1 阻塞 | 由复审方记录裁定；PR #205 是否合并另行决定（本材料不自动合并） |
| 有条件放行 | 存在非阻塞缺陷或需补证据（如 §8 边界 1/2 需登记/补测） | 列出条件与复核点，作者补交后在原 PR 追加证据 |
| 不放行 | 判据不满足或负控无判别力 | 指明失败项与复现命令，PR 保持 OPEN |

## 10. 复审记录（由复审方填写）

> 2026-12-04 记录自独立复审结论：**「G2：放行。阻断项：无。」** 四项非阻断登记
> （Dispose/Abandon 方向、Abandon→Begin→Commit 链、边界 2 回归、历史日志追溯性）
> 已由 R4-G 处置（见 §3.3）；复审方未合并 PR #205，合并决定另行进行。

| 项 | 结论 |
| --- | --- |
| 身份核对（HEAD/基线/包哈希） | 一致（R4 轮：本地与远端 HEAD `b4eeed7a`、基线 `89e8418f`、日志与包 SHA256 逐字节一致） |
| 最小路径复跑（70/70、24/24） | 通过（复审方独立复跑；R4-G 后为 70/70、26/26） |
| 负控矩阵判读（R4-1/R4-2/R4-3 等） | 攻击路径均被阻断、零落库 |
| 变异负控（§6.1 A/B） | 均 FAIL（有判别力） |
| 诚实边界是否接受 | 接受（回滚方向残留面登记级、不阻断） |
| G2 裁定 | **放行**（2026-12-04，阻断项无） |
| 备注 | PR #205 保持 OPEN；合并权在维护者 |
