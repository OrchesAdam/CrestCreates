# Issue #197 P2 G2 证据记录：PalORM UoW Provider 契约 + 真实 PostgreSQL 故障证据

日期：2026-12-04（R4 修订 + G2 放行后治理项 R4-G，回应 PR #205 第四/五轮审查）
环境：linux-x64，SDK 11.0.100，专用容器 `cc-197-pg`（PostgreSQL 16.16 alpine，127.0.0.1:38645，
`POSTGRES_HOST_AUTH_METHOD=trust`，用户 `postgres`），串行执行（一次一个套件）。

## R4 修订记录（第四次审查修复，2026-12-04）

审查裁定「PR #205 复审完成，G2 暂不放行」，两项新修复（全部在 Crest adapter/内核侧完成，
PalORM 冻结包不变，仍为 7.1.0-crest.2）：

1. **[P1] Required 参与者仍可直接提交 owner 的事务** → 内核 `IUnitOfWorkScope.UnitOfWork`
   把同一 Provider 实例交给 join 参与者（`CreateJoined` 复用 `owner._unitOfWork`），参与者
   直接调用 `CommitTransactionAsync` 即可绕过内核结算提前提交（探针：`IsOwner=false` 时提交，
   独立连接立即读到 1 行；owner 随后回滚报 `RolledBack`，该行仍在）。
   修复：内核新增 `UnitOfWorkExecutionContext.TryGetCurrentFrameSource`（当前可见的**最近**
   受管帧载体，不解析 owner——与 `TryGetCurrentManagedTransaction` 的 owner 解析互补）；
   `PalOrmUnitOfWork.BeginTransactionAsync` 成功时捕获发起 Begin 的帧载体，显式结算入口
   （`CommitTransactionAsync`/`RollbackTransactionAsync`）在**事务存在时**经
   `EnsureOwnerSettlement` 做引用相等校验：只有发起 Begin 的帧可以结算；join 帧
   （IsOwner=false）被确定性拒绝（消息点名 owner 结算权）。Begin 时无受管帧（单元直连）
   且结算时仍无帧时保持既有语义（行为套件不受影响）。
   G2 覆盖：`Participant_cannot_settle_the_owner_transaction_and_owner_rollback_lands_nothing`
   ——真实 PG 上 owner+join 双 scope（断言共享同一 Provider 实例）→ 参与者经命令面写入
   （独立连接 0 行）→ 参与者 `CommitTransactionAsync`/`RollbackTransactionAsync` 均被拒
   （消息 "owner"）→ 独立连接仍 **0 行** → join 正常完成（`CompleteAsync`）→ owner 回滚
   → RolledBack/RolledBack → **0 行**。
2. **[P1] SQL 校验和执行可以读取到不同的命令文本** → `ExecuteAsync`/`ScalarAsync` 原本读取
   `FormattableString.Format` 校验后把**原对象**交给 PalORM 再读一次；可变
   `FormattableString` 实现（Format 两次返回不同文本）可在校验通过后执行另一条语句
   （探针：第二次文本带 `; COMMIT`，校验后提前提交 1 行，回滚后仍 1 行）。
   修复：新增 `PalOrmCommandSnapshot.Capture`——**校验前**唯一一次读取原对象的
   Format/ArgumentCount/各参数，固化为 `FormattableStringFactory.Create` 的不可变快照；
   守卫校验与 PalORM 执行共用同一份快照。两个命令入口统一走该路径。
   G2 覆盖：`Execute_runs_the_validated_snapshot_not_a_mutated_second_read`（首文本安全 INSERT、
   次文本同语句 + `; COMMIT`；断言独立连接 **0 行**、事务内 note 为首文本值、回滚后 0 行）与
   `Scalar_runs_the_validated_snapshot_not_a_mutated_second_read`（首文本 `SELECT 1`、次文本
   `SELECT 1; COMMIT`；已有待提交插入，断言独立连接仍 0 行——事务未被提前提交）。无 DB 侧
   `PalOrmCommandSnapshotTests` 断言快照冻结首读且多次读取稳定。

## G2 放行后治理项（R4-G，回应独立复审四项非阻断建议，2026-12-04）

独立复审裁定：**「G2：放行。阻断项：无。」**（R4 两项 P1 原始攻击路径均被真实阻断、
两项变异负控可判别、最小路径 70/70 与 24/24 独立复跑通过、身份/哈希核对一致）。
四项非阻断登记的处置：

1. **`Dispose`/`AbandonPendingWork` 回滚方向未纳入帧准入 → 登记，不加准入**：
   两者只回滚/释放、不提交，不可能使未提交工作持久化；`Abandon` 后重开的接续链由第 2 项
   关闭。契约裁定登记为「共享 UoW 的释放/终结只由内核（scope 释放/异常路径）驱动；
   参与者经公开面调用属 API 误用，方向仅丢弃」。回归
   `Participant_cannot_restart_the_shared_transaction_after_abandoning_it` 固定
   「参与者 Abandon 只丢弃 owner 事务、独立连接零落库」的方向安全事实。
2. **`Abandon → Begin → Commit` 链 → 关闭**：`BeginTransactionAsync` 新增开始准入
   `EnsureOwnerFrameMayBegin`——当前最近可见帧为 join 帧（IsOwner=false）时确定性拒绝
   （消息点名 owner frame）；owner 帧与无帧直连（单元）保持既有语义。
   G2 覆盖：上述回归断言参与者 Abandon 后 `BeginTransactionAsync` 抛
   `InvalidOperationException`（消息 "owner frame"），共享实例不能被参与者帧重新占用。
3. **owner 在 join 帧最近时结算被拒（fail-closed）补回归**：
   `Owner_settlement_is_rejected_while_a_join_frame_is_the_nearest_visible`——join 帧存活
   且为当前最近可见帧时 owner 调用 `CompleteAsync` 被拒（消息 "owner"）；scope 落
   State=Failed、TransactionOutcome=**Unknown**（提交派发前被拒不得报成功）、数据库 **0 行**
   （fail-closed 丢弃待提交写入）。
4. **历史阶段日志追溯性（文档修正）**：下方 v2/R2/R3 表的套件数字为**当时值**；
   `green/` 日志文件按路径被最新一次运行覆盖（现对应 R4-G 行），历史数字不得从这些
   文件复核，以各表记录为准。

## R3 修订记录（第三次审查修复，2026-12-04）

审查裁定「PR #205 建议修订后再合并，G2 暂不放行」，两项新修复（全部在 Crest adapter 侧完成，
PalORM 冻结包不变，仍为 7.1.0-crest.2）：

1. **[P1] 公开 API 仍返回可提交的原生事务** → `ManagedTransactionHandle` 与内核
   `TryGetCurrentManagedTransaction` 两个入口原本都能取到同一个 `DbTransaction`（探针提前提交后
   独立连接读到 1 行，回滚后仍 1 行）。修复：`ManagedTransactionHandle` 改为**不透明引用标记**
   （每事务实例唯一；公开面与内核准入同口径，符合 `IUnitOfWorkManagedResource` 契约本义
   「句柄仅用于身份关联；实现不得暴露可操作入口」）；原生事务收口为
   **`internal NativeTransaction`**（IVT 仅 `CrestCreates.IntegrationTests` +
   `CrestCreates.OrmProviders.Tests`），留在受控内部集成路径（内核 lease/borrower 接线、
   故障夹具）；业务侧仍只能经 `IPalOrmUnitOfWorkCommands` 参与事务。
   G2 覆盖：PG 命令面测试断言属性入口与 ambient 入口得到**同一不透明对象**、不可转为
   `DbTransaction`/`DbConnection`；公开面反射测试断言 `NativeTransaction` 非公开、
   `ManagedTransactionHandle` 属性类型为 `object`。
2. **[P1] SQL 守卫漏掉 PostgreSQL 转义字符串之后的事务控制语句** → 探针
   `SELECT E'\''; COMMIT`：E-字符串内 `\'` 是转义引号（PostgreSQL 认为字符串在 `'''` 处结束，
   `COMMIT` 是真实语句并提交 1 行）；`SkipQuoted` 只处理成对引号，误判为未闭合字符串而漏检。
   修复：守卫新增**可验证 SQL 形状**限制——`E'...'` 转义字符串、`U&'...'`/`U&"..."` Unicode
   转义字面量、字符串内「奇数个反斜杠紧邻引号」（`standard_conforming_strings` 开关会改变
   语句边界语义）一律拒绝，值必须走参数化；偶数个反斜杠在 on/off 下边界一致，放行。
   词法矩阵扩为 **52 例**（17 控制拒收 + 10 形状拒收 + 25 放行，含 dollar-quote 内 `E'\''`
   不误判、`'a''b'`/`'a\\'` 放行、`B'...'`/`X'...'` 放行）。
   G2 覆盖：命令面测试新增 `SELECT E'\''; COMMIT`（探针原形）、`SELECT 'a\''; COMMIT`、
   `SELECT U&'d\0061t\+000061'; COMMIT` 三条经业务入口全部被拒 → 事务仍可用（内见 1 行）→
   独立连接 **0 行** → 回滚后 **0 行**（零落库）。

## R2 修订记录（第二次审查修复，2026-12-04）

审查裁定「PR #205 建议修订后再合并，G2 暂不放行」，两项新修复（全部在 Crest adapter 侧完成，
PalORM 冻结包不变，仍为 7.1.0-crest.2）：

1. **[P1] 业务会话仍能绕过 UoW 提前提交** → `PalOrmUnitOfWork.Session` 收口为 `internal`
   （IVT 仅给两个测试程序集），业务侧唯一入口是新增公开受限命令面
   `IPalOrmUnitOfWorkCommands`（`ExecuteAsync`/`ScalarAsync`，只收参数化 `FormattableString`，
   不暴露连接/事务对象）。命令执行前经 `PalOrmTransactionControlGuard` 词法守卫：
   多语句逐句检查前导 token，确定性拒绝 `COMMIT`/`END`/`ROLLBACK`/`ABORT`/`BEGIN`/`START`/
   `SAVEPOINT`/`RELEASE`、`PREPARE TRANSACTION`、`SET TRANSACTION|SESSION`；字符串字面量、
   引用标识符、dollar-quote、注释（含嵌套）内的词不被误判。`ManagedResourceContext` 改为不透明
   身份对象（仅引用关联；EF 侧同口径返回上下文对象），`ManagedTransactionHandle` 保留原生
   `DbTransaction`（内核 P1/CAP 引用相等核对的契约身份，与 EF 一致；业务面不经它执行命令）。
   G2 覆盖：业务入口尝试全部事务控制命令被拒 → ScalarAsync 仍见事务内 1 行 → 回滚后
   **零落库**；`ManagedResourceContext` 非 null 且不是受管会话。
2. **[P2] 新连接打开路径忽略 `DbOptions.ConnectionTimeout`** → `BeginTransactionAsync` 的连接
   打开与 Provider 初始化统一挂在 linked CTS 上：`CancelAfter(ConnectionTimeout)` 覆盖
   `OpenAsync`（含同步完成时重新武装以覆盖 Initialize）；超时且调用方未取消 →
   `TimeoutException`（与 `DataSession.CreateAsync` 同型同消息）；调用方取消原样传播 OCE。
   新测试：200ms 预算 + 10s 调用方预算 → `TimeoutException`（<5s）且调用方未取消；
   30s 预算 + 300ms 调用方预算 → `OperationCanceledException`（<5s）。

## v2 修订记录（审查修复，2026-12-03）

审查裁定「PR #205 建议修订后再合并，G2 暂不放行」，四项修复：

1. **[P1] 断线后写入脱离 UoW 自动提交** → adapter 改为消费 P1 受管会话 seam（crest.2）：
   `BeginTransactionAsync` 自建连接 + 原生事务 + `DataSession.AttachManaged` 借入视图；
   借入后重绑/重连/并行读被守卫拒绝。新场景：断线后再次执行确定性失败、零落库、结算 Unknown/Failed。
2. **[P1] PG 丢弃事务时 UoW 仍报已提交并发布事件** → `SaveChangesAsync`（flush 阶段）执行事务内
   `SELECT 1` 探针：任何语句错误后 PG 事务进入 aborted，探针以 25P02 暴露，内核按「已确认回滚」
   分类（RolledBack/RolledBack、零通知），不再把被服务端降级为 ROLLBACK 的 COMMIT 报成已提交。
3. **[P2] Dispose 与 BeginTransactionAsync 并发遗留连接** → `_disposeRequested` 请求登记 +
   操作退出路径（`ExitOperation`）协调回收；拿不到操作所有权时保留可重试状态（不置 `_disposed`），
   操作完成时完成清理；释放后操作确定性抛 `ObjectDisposedException`。
4. **补「提交已确认、随后清理失败」执行证据** → 测试 Provider 在连接释放叶子注入
   `IOException`，断言数据已落库、`TransactionOutcome=Committed` 保留、无第二次写入。

冻结包随之更新为 **7.1.0-crest.2**（含 P1 受管会话 seam，origin commit `b711b198`），
包身份与 SHA256 见 `third_party/palorm-feed/README.md`。

## G2 门禁定义（Issue #197 §4）

> G2: existing applicable UoW provider tests + real PostgreSQL failure evidence; depends G1.

## 套件与结果

| 套件 | 用例数 | 结果 | 证据 |
| --- | --- | --- | --- |
| `CrestCreates.OrmProviders.Tests`（`FullyQualifiedName~PalOrm`，无 DB） | 70 | 70/70 通过（10 行为 + 52 守卫词法 + 5 注册 + 1 公开面反射 + 2 命令快照） | `logs/issue-197-p2/green/ormproviders-palorm-green.log` |
| `CrestCreates.IntegrationTests`（`FullyQualifiedName~PalOrmUnitOfWork`，真实 PG 16） | 26 | 26/26 通过（13 契约 + 6 故障 + 7 命令面） | `logs/issue-197-p2/green/pg-green.log` |

RED 先行证据（夹具先行阶段，实现尚为 NotImplementedException）：
`logs/issue-197-p2/red/ormproviders-red.log`（11 failed / 3 passed）、
`logs/issue-197-p2/red/pg-red.log`（9 failed）。

v2 完整回归序列（串行，一次一个套件，SDK 11.0.100，linux-x64）：

| 步骤 | 套件 | 结果 | 日志 |
| --- | --- | --- | --- |
| 1 | 解决方案构建 | 0 错误（26 告警均既有类别，无一来自 PalORM） | `logs/issue-197-p2/green/solution-build.log` |
| 2 | `CrestCreates.DependencyBoundaries.Tests`（带 `CREST_RUNTIME_PG_CONNECTION` 指向 cc-s1-pg） | 323/323 | `logs/issue-197-p2/green/dependency-boundaries-green.log` |
| 3 | `CrestCreates.OrmProviders.Tests` 全量 | 430/430 | `logs/issue-197-p2/green/ormproviders-full-green.log` |
| 4 | `CrestCreates.IntegrationTests` 全量（完整容器 env 矩阵，含 HealthConnectivity） | 120/120（103+17） | `logs/issue-197-p2/green/integration-full-green.log` |
| 5 | `SaaSHelpdesk.Tests` 全量（配 `CREST_HELPDESK_TEST_PG_CONNECTION`） | 334/334 | `logs/issue-197-p2/green/helpdesk-full-green.log` |

R2 完整回归序列（串行，一次一个套件，SDK 11.0.100，linux-x64，2026-12-04）：

| 步骤 | 套件 | 结果 | 日志 |
| --- | --- | --- | --- |
| 1 | 解决方案构建（根 `CrestCreates.slnx`） | 0 错误 | `logs/issue-197-p2/green/solution-build.log` |
| 2 | `CrestCreates.DependencyBoundaries.Tests`（带 `CREST_RUNTIME_PG_CONNECTION` 指向 cc-s1-pg） | 323/323 | `logs/issue-197-p2/green/dependency-boundaries-green.log` |
| 3 | `CrestCreates.OrmProviders.Tests` 全量 | 465/465 | `logs/issue-197-p2/green/ormproviders-full-green.log` |
| 4 | `CrestCreates.IntegrationTests` 全量（完整容器 env 矩阵，含 HealthConnectivity） | 124/124（103+21） | `logs/issue-197-p2/green/integration-full-green.log` |
| 5 | `SaaSHelpdesk.Tests` 全量（配 `CREST_HELPDESK_TEST_PG_CONNECTION`，`DOTNET_USE_POLLING_FILE_WATCHER=1`） | 334/334 | `logs/issue-197-p2/green/helpdesk-full-green.log` |

R3 完整回归序列（串行，一次一个套件，SDK 11.0.100，linux-x64，2026-12-04）：

| 步骤 | 套件 | 结果 | 日志 |
| --- | --- | --- | --- |
| 1 | 解决方案构建（根 `CrestCreates.slnx`） | 0 错误（27 告警均既有类别，PalORM 0） | `logs/issue-197-p2/green/solution-build.log` |
| 2 | `CrestCreates.DependencyBoundaries.Tests`（带 `CREST_RUNTIME_PG_CONNECTION` 指向 cc-s1-pg） | 323/323 | `logs/issue-197-p2/green/dependency-boundaries-green.log` |
| 3 | `CrestCreates.OrmProviders.Tests` 全量 | 483/483（R2 465 + 18 守卫行） | `logs/issue-197-p2/green/ormproviders-full-green.log` |
| 4 | `CrestCreates.IntegrationTests` 全量（完整容器 env 矩阵，含 HealthConnectivity） | 124/124（103+21） | `logs/issue-197-p2/green/integration-full-green.log` |
| 5 | `SaaSHelpdesk.Tests` 全量（配 `CREST_HELPDESK_TEST_PG_CONNECTION`，`DOTNET_USE_POLLING_FILE_WATCHER=1`） | 334/334 | `logs/issue-197-p2/green/helpdesk-full-green.log` |

R4 完整回归序列（串行，一次一个套件，SDK 11.0.100，linux-x64，2026-12-04）：

| 步骤 | 套件 | 结果 | 日志 |
| --- | --- | --- | --- |
| 1 | 解决方案构建（根 `CrestCreates.slnx`） | 0 错误（27 告警均既有类别，PalORM 0） | `logs/issue-197-p2/green/solution-build.log` |
| 2 | `CrestCreates.DependencyBoundaries.Tests`（带 `CREST_RUNTIME_PG_CONNECTION` 指向 cc-s1-pg） | 323/323 | `logs/issue-197-p2/green/dependency-boundaries-green.log` |
| 3 | `CrestCreates.OrmProviders.Tests` 全量 | 485/485（R3 483 + 2 命令快照） | `logs/issue-197-p2/green/ormproviders-full-green.log` |
| 4 | `CrestCreates.IntegrationTests` 全量（完整容器 env 矩阵，含 HealthConnectivity） | 127/127（103+24） | `logs/issue-197-p2/green/integration-full-green.log` |
| 5 | `SaaSHelpdesk.Tests` 全量（配 `CREST_HELPDESK_TEST_PG_CONNECTION`，`DOTNET_USE_POLLING_FILE_WATCHER=1`） | 334/334 | `logs/issue-197-p2/green/helpdesk-full-green.log` |

R4-G 治理项回归（串行，一次一个套件，SDK 11.0.100，linux-x64，2026-12-04）：

| 步骤 | 套件 | 结果 | 日志 |
| --- | --- | --- | --- |
| 1 | 项目构建（Data.PalORM + IntegrationTests） | 0 错误 | `logs/issue-197-p2/green/r4g-build.log` |
| 2 | PalORM 定向（`FullyQualifiedName~PalOrm`，无 DB） | 70/70 | `logs/issue-197-p2/green/ormproviders-palorm-green.log` |
| 3 | PalORM 定向（`FullyQualifiedName~PalOrmUnitOfWork`，真实 PG cc-197-pg） | 26/26（24 + 2 治理回归） | `logs/issue-197-p2/green/pg-green.log` |
| 4 | `CrestCreates.OrmProviders.Tests` 全量 | 485/485 | `logs/issue-197-p2/green/ormproviders-full-green.log` |
| 5 | `CrestCreates.IntegrationTests` 全量（完整容器 env 矩阵，含 HealthConnectivity） | 129/129（103+26） | `logs/issue-197-p2/green/integration-full-green.log` |

注：R4-G 仅改 PalORM adapter 与 PalORM 测试，内核/DependencyBoundaries/Helpdesk 无改动，
不重跑这三套（R4 轮结果仍有效）。

## 真实 PostgreSQL 故障/边界场景矩阵（G2 核心）

### `PalOrmUnitOfWorkPostgresTests`（契约矩阵，schema `paluow_{Guid}`）

使用真实 Npgsql 连接（`Pooling=false`，`Application Name=crest-palorm-uow-probe`），
每测试独立 schema `paluow_{Guid}`，表 `palorm_uow_probe`。

| 场景 | 测试 | 断言要点 | Invariant |
| --- | --- | --- | --- |
| 提交持久 | `Commit_persists_writes_and_reports_committed` | State=Completed, TransactionOutcome=Committed, 行可见 | PORM-I02 |
| 回滚丢弃 | `Rollback_discards_writes_and_reports_rolled_back` | RolledBack, 零行 | PORM-I02 |
| 隔离级别实测 | `Declared_isolation_levels_reach_the_actual_transaction`（×3） | `SHOW transaction_isolation` 实测 ReadCommitted/RepeatableRead/Serializable | 能力声明真实可达 |
| Join 参与完成 | `Join_participant_completes_inside_the_owner_transaction` | join 完成时 owner.TransactionOutcome=NotStarted（未提前结算） | 唯一执行内核 |
| Join 回滚标记 | `Join_rollback_marks_the_owner_rollback_only_and_discards_all_writes` | `UnitOfWorkRollbackOnlyException`，全部写入丢弃 | rollback-only 语义 |
| 取消 | `Begin_with_cancelled_token_fails_without_leaving_a_managed_session` | OCE，ManagedResourceContext 为 null | PORM-I03（无半开会话） |
| 连接回收 | `Managed_session_connections_are_released_after_commit_and_rollback` | pg_stat_activity 中会话连接 1→0（commit/rollback 各一次） | PORM-I03 |
| 业务 SQL 失败 | `Failed_statement_inside_the_transaction_rolls_back_with_the_scope` | `Npgsql.PostgresException`，SqlState=23505，作用域回滚 | 失败结算是回滚不冒充成功 |
| 后端终止 + 未提交 Dispose | `Uncommitted_dispose_after_backend_termination_reports_unknown_not_rolled_back` | `UnitOfWorkCleanupException`（phases: abandon），State=Failed，TransactionOutcome=Unknown，RollbackTerminationFailure is `UnitOfWorkAbandonFailureException` | PORM-I04（Unknown ≠ 已知回滚） |
| 后端终止 + Commit | `Commit_after_backend_termination_reports_unknown_instead_of_committed_or_rolled_back` | `pg_terminate_backend` 杀会话后 Complete 抛，Unknown+Failed | PORM-I04（Unknown ≠ 成功/已知回滚） |
| 未完成 Dispose | `Uncompleted_dispose_terminates_the_transaction_and_reports_rolled_back` | 自动终止事务，RolledBack | 释放即终结 |

### `PalOrmUnitOfWorkFaultTests`（v2 新增故障矩阵，schema `palormf_{Guid}`）

| 场景 | 测试 | 断言要点 | 审查项 |
| --- | --- | --- | --- |
| 断线后写入不逃逸 | `Writes_after_backend_termination_fail_inside_the_managed_session_and_land_nothing` | 正常事务内插入 armed 行 → `pg_terminate_backend` → 第一条命令抛驱动异常；第二条命令被 PalORM 借入事务存活守卫（ITM-640/767）拒绝，消息含 "outside the intended transaction"（绝不静默重连自动提交）；CompleteAsync 抛，TransactionOutcome=**Unknown**、State=Failed、RollbackTerminationFailure is `UnitOfWorkAbandonFailureException`；armed 行与逃逸行均 **0 行** | P1-1 / PORM-I03 / PORM-I04 |
| aborted 事务完成路径 | `Complete_after_a_caught_statement_error_reports_rollback_and_publishes_nothing` | 事务内插入后制造 23505 捕获 → 跟踪带域事件实体 → CompleteAsync 的 flush 探针抛 `PostgresException` SqlState=**25P02** → State=**RolledBack**、TransactionOutcome=**RolledBack**、NotificationOutcome=**None**、publisher **零发布**、实体事件队列保留 1 条、DB **0 行** | P1-2 / 结算与数据库一致且零通知 |
| Dispose 与 begin 并发 | `Dispose_during_begin_reclaims_the_connection_after_the_in_flight_operation_finishes` | `GatedOpenProvider` 在 OpenAsync 阻塞制造确定性并发窗口：begin 进行中 Dispose 返回（Session 仍 null）；放行后 begin 抛 `ObjectDisposedException`、Session null；pg_stat_activity 连接 **1→0**；二次 Dispose 幂等 | P2-3 / 最终回收 + 可重试状态 |
| 配置超时生效（R2） | `Begin_observes_the_configured_connection_timeout_when_the_open_blocks` | `ConnectionTimeout=200ms` + 调用方 10s 预算：begin 抛 `TimeoutException`（消息 "Connection open timed out after"）、<5s、调用方未取消、Session null | R2 P2 / 连接预算不被忽略 |
| 调用方取消保留（R2） | `Begin_preserves_caller_cancellation_when_the_connection_budget_is_larger` | `ConnectionTimeout=30s` + 调用方 300ms：begin 抛 `OperationCanceledException`、<5s、Session null（取消不被改写为超时） | R2 P2 / 取消语义 |
| 提交已确认 + 清理失败 | `Commit_confirmed_cleanup_failure_preserves_committed_fact_without_a_second_write` | `CleanupFaultingProvider` 在连接释放叶子注入 `IOException`：CompleteAsync 抛 `UnitOfWorkCommitCleanupFailureException`；State=Failed、TransactionOutcome=**Committed**、NotificationOutcome=**None**；行存在 **1 行** 且按 note 计数 **1 行**（无第二次写入） | 第 4 项 / 提交事实保留 |

### `PalOrmUnitOfWorkCommandSurfaceTests`（R2 新增、R3/R4/R4-G 扩充，schema `palormcmd_{Guid}`）

| 场景 | 测试 | 断言要点 | 审查项 |
| --- | --- | --- | --- |
| 提前提交被拒 + 零落库 | `Business_entry_rejects_transaction_control_and_rollback_lands_nothing` | 受限面确实可写（事务内 1 行、独立连接 0 行）；`COMMIT`/`END`/`ROLLBACK`/`SAVEPOINT s1`/`RELEASE SAVEPOINT s1`/`SET TRANSACTION READ ONLY`/`SELECT 1; COMMIT` 全部被拒（消息 "transaction control"）；拒绝后 ScalarAsync 仍见事务内 1 行（事务未被破坏）；Rollback → RolledBack/RolledBack → **0 行** | R2 P1 / 提前提交零落库 |
| 句柄不可操作（R3） | 同上 | `ManagedTransactionHandle` 非 null 且**不可转为** `DbTransaction`/`DbConnection`；ambient `TryGetCurrentManagedTransaction(null, …)` 成功且返回**同一引用**的不透明身份 | R3 P1 / 公开入口无可提交事务 |
| 转义字符串走私被拒 + 零落库（R3） | 同上 | `SELECT E'\''; COMMIT`（探针原形，`FormattableStringFactory.Create`）、`SELECT 'a\''; COMMIT`、`SELECT U&'d\0061t\+000061'; COMMIT` 全部被拒（消息 "restricted PalORM unit-of-work command surface"）；拒绝后独立连接 **0 行**；回滚后 **0 行** | R3 P1 / 词法边界对齐 |
| 无活动事务拒绝 | `Commands_require_an_active_unit_of_work` | 未 Start 时命令面抛 `InvalidOperationException`（消息 "no active managed transaction"） | 所有权边界 |
| 参与者不得结算（R4） | `Participant_cannot_settle_the_owner_transaction_and_owner_rollback_lands_nothing` | owner+join 双 scope 共享同一 Provider 实例；参与者写入（独立连接 0 行）→ `CommitTransactionAsync`/`RollbackTransactionAsync` 均抛 `InvalidOperationException`（消息 "owner"）→ 独立连接仍 **0 行** → join 完成 → owner 回滚 RolledBack/RolledBack → **0 行** | R4 P1 / owner 唯一结算权 |
| 命令快照执行（R4，Execute） | `Execute_runs_the_validated_snapshot_not_a_mutated_second_read` | 双面 `FormattableString`（首读安全 INSERT、次读同语句 + `; COMMIT`）：执行成功且事务内 note= 首文本值（`snapshot-safe`）、独立连接 **0 行**、回滚后 0 行 | R4 P1 / 校验即执行 |
| 命令快照执行（R4，Scalar） | `Scalar_runs_the_validated_snapshot_not_a_mutated_second_read` | 双面 `FormattableString`（首读 `SELECT 1`、次读 `SELECT 1; COMMIT`）：已有待提交插入，Scalar 返回 1 且独立连接仍 **0 行**（事务未被提前提交）、回滚后 0 行 | R4 P1 / 校验即执行 |
| 参与者不得重开共享事务（R4-G） | `Participant_cannot_restart_the_shared_transaction_after_abandoning_it` | 参与者写入后 `AbandonPendingWork`（登记边界：仅丢弃，独立连接 **0 行**）→ `BeginTransactionAsync` 在参与者帧内被拒（消息 "owner frame"）；共享实例不能被参与者帧重新占用 | 复审建议 2 / 关闭 Abandon→Begin→Commit 链 |
| owner 结算被 join 帧拒绝（R4-G） | `Owner_settlement_is_rejected_while_a_join_frame_is_the_nearest_visible` | join 帧为最近可见帧时 owner `CompleteAsync` 抛 `InvalidOperationException`（消息 "owner"）；State=Failed、TransactionOutcome=**Unknown**（fail-closed 不报成功）、数据库 **0 行** | 复审建议 3 / fail-closed 回归 |

### 无 DB 守卫/公开面套件（R2 新增、R3 扩充，`CrestCreates.OrmProviders.Tests`）

| 套件 | 覆盖 |
| --- | --- |
| `PalOrmTransactionControlGuardTests` | 拒绝矩阵 17 例（含前导空白/多语句/行内与嵌套块注释/`SET TRANSACTION|SESSION`/`PREPARE TRANSACTION`）；**形状拒收 10 例**（`E'\''; COMMIT` 探针原形、小写 `e`、任意位置 `E'...'`、`U&'...'`/`U&"..."`、奇数反斜杠紧邻引号 ×3）；放行矩阵 25 例（SELECT/INSERT/UPDATE/DELETE/WITH、字符串字面量内的 `;COMMIT`、`'a''b'`、`$$...$$`/`$tag$...$tag$`、**dollar-quote 内 `E'\''` 不误判**、引用标识符 `"COMMIT"`、`DO $$ BEGIN ... END $$`、`SET LOCAL`、`SET statement_timeout`、`PREPARE probe_plan`、`B'1010'`/`X'1F'`、`'a\b'`、偶数反斜杠 `'a\\'`、标识符 `e`、`u & 1`、空串与纯分号） |
| `PalOrmUnitOfWorkSurfaceTests` | 反射断言：公开面不存在 `Session` 与 `NativeTransaction` 属性；公开属性/方法返回/参数类型不含 `DataSession<>`/`DbConnection`/`DbTransaction`（`IPalOrmUnitOfWorkCommands` 同）；`ManagedTransactionHandle` 属性类型为 `object`（不透明身份） |
| `PalOrmCommandSnapshotTests`（R4） | `Capture` 冻结可变 `FormattableString` 的首读 Format/参数，原对象后续演化不影响快照、重复读取稳定；普通命令快照与原值逐项一致 |

故障注入方式：

- 连接级：`pg_terminate_backend(pid)` 终止受管会话后端（真实网络级故障）。
- 连接建立失败：行为套件用 `127.0.0.1:1` 拒绝连接（无 DB 用例）。
- SQL 级：主键唯一冲突（23505）→ 后续 25P02（aborted 事务）。
- 并发窗口：测试 Provider 包装连接的 OpenAsync 闸门（`TaskCompletionSource`）。
- 清理失败：测试 Provider 包装连接的 `Dispose`/`DisposeAsync` 在真实释放后注入 `IOException`。

## 重要契约事实（PalORM 冻结包 7.1.0-crest.2 实测）

1. 原生 SQL 命令失败**透传驱动异常**（如 `Npgsql.PostgresException`），不翻译为
   `PalORM.UniqueConstraintViolationException`；adapter 不做异常翻译。
2. PalORM 连接池默认回池；连接计数度量必须 `Pooling=false`（连接串经 PalORM rewrite 保留该开关）。
3. 受管借入视图（P1 seam）下会话**无重连/自治事务/并行读/会话级 SQL 降级路径**；
   借入事务随连接断裂被驱动释放后，后续命令被借入事务存活守卫响亮拒绝——与 PORM-I03 一致。
4. PostgreSQL 在任何语句错误后把事务标记为 aborted，其后的 COMMIT 被服务端当作 ROLLBACK
   且驱动不抛异常；结算必须以事务内探针（flush 阶段 `SELECT 1`）暴露该状态。
5. `AttachManaged` 拒绝 `ReadConnectionString`/`SessionSetupSql` 等会话级 SQL 路径；
   UoW 自建连接并执行 `TProvider.InitializeConnectionAsync`，命令事务绑定经
   `transaction.Connection`（Npgsql 驱动要求事务对象归属其连接）。

## 诚实边界

- **提交确认后清理失败**的执行证据来自**测试侧包装 Provider** 的连接释放叶子注入
  （`CleanupFaultingProvider`，委托真实 `PostgreSqlProvider`），不等价于生产 Npgsql 的真实释放故障；
  真实生产叶子故障未制造。
- **lease provider/borrower 未实现**：P2 内无验收夹具消费者（CAP 组合属单独探测），
  `IUnitOfWorkManagedResource` 四属性已实现并被测试覆盖，lease 签发/借用核对留 P3/P5。
- `RequiresNew` 不支持（`supportsRequiresNew: false`，FreeSql/SqlSugar 先例），
  注册套件断言在 BeginScope 期确定性拒绝。
- 仅 PostgreSQL 16 / linux-x64 / JIT 宿主；不推导其他 Provider、RID 或 NativeAOT 状态。
- 未探测 CAP/runtime transaction composition（Issue 要求单独探测后再声明）。
- 断线场景的第二条命令由 PalORM 借入事务存活守卫（ITM-640/767）拒绝；受管会话自身的
  重连拒绝守卫（`EnsureNotManaged`）为其下游纵深，本场景未单独触发。
- **事务控制与形状守卫是词法级**（R2/R3/R4）：扫描固化为**命令快照**后的 `Format`
  （校验前唯一一次读取原对象；插值参数不参与语句结构），
  跳过字符串字面量/引用标识符/dollar-quote/注释后逐句检查前导 token；另拒绝无法与 PostgreSQL
  词法对齐的字符串形状——`E'...'`（转义字符串）、`U&'...'`/`U&"..."`（Unicode 转义）、字符串内
  「奇数个反斜杠紧邻引号」（standard_conforming_strings 歧义）。代价：合法但含这些形状的语句
  （如 `E'plain'`、`'C:\temp\'`）也会被拒，方向 fail-closed，值应参数化。守卫只约束受限命令面，
  不替代数据库权限。
- **参与者结算收口在 PalORM Provider**（R4/R4-G）：内核 join 语义（参与者共享同一 Provider 实例）
  本身不变；`EnsureOwnerSettlement` 以发起 Begin 的受管帧载体做引用相等校验，显式 Commit/Rollback
  只允许 owner 帧；`EnsureOwnerFrameMayBegin` 拒绝 join 帧在共享实例上重新开事务（关闭
  Abandon→Begin→Commit 接续链）。`AbandonPendingWork`/`Dispose` 是内核终结/释放路径，不做帧准入
  ——方向仅回滚/释放，不能使未提交工作持久化；契约登记为「共享 UoW 的释放/终结只由内核驱动，
  参与者经公开面调用属 API 误用」。无受管帧的直连调用保持既有语义（无事务时仍先报
  "No transaction"）。EF Provider 的同等收口属内核级改造，未在本 PR 实施（其 CAP/lease 组合是
  受支持路径）。
- `ManagedTransactionHandle`（R3 后）返回**不透明引用标记**（每事务实例唯一），公开面与内核
  `TryGetCurrentManagedTransaction` 同口径；原生事务只经 `internal NativeTransaction` 供给
  受控内部集成路径（IVT 仅两个测试程序集：内核 lease/borrower 接线、故障夹具）。EF Provider
  仍返回原生事务（其 CAP/lease 组合是受支持路径）；PalORM 的 CAP/lease 组合未实现（P3/P5），
  届时在受控路径内消费 `NativeTransaction`。

