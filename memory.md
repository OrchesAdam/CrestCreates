# CrestCreates platform status — 2026-12-04

## 2026-12-04 — #197 P3：PalORM 有界仓储与查询面 + G3 fail-closed 证据（本地完成，未提交）

- **范围**：Issue #197 §4 P3（adapter 查询/写路径）。`CrestCreates.Data.PalORM` 新增：`Query/PalOrmExpressionTranslator.cs`（有界子集翻译：比较/`&&`/`||`/`!`/null 检查/`list.Contains`/`string.Equals`/实例 `Equals`；不支持形态稳定消息 `NotSupportedException`）、`PalOrmQueryableBuilder`（只读查询：租户 gate + live + scope 强制谓词、分页/Count/Any 同谓词）、`PalOrmProjectionQueryableBuilder`（内存投影，JIT-only 声明）、`PalOrmSqlFragment`；`Repositories/PalOrmRepository.cs`：`PalOrmRepository<TEntity,TKey,TProvider>`（public）+ Guid 快捷 `PalOrmRepository<TEntity,TProvider>`。读路径（GetAsync/GetList/GetPaged/GetCount/Any：租户/软删/Self/Org/OrgAndSub scope）+ 写路径（Insert/Update/Delete/UpdateRange/DeleteRange：单实体写经 crest.3 write-guard seam 编译为条件 UPDATE/DELETE——WHERE 主键+租户+scope+软删+戳，0 行 → `CrestConcurrencyException` fail-closed；范围写对 tenant/stamp 实体拒绝 = EF D7 parity；不提供 upsert）。
- **冻结包消费**：升 `7.1.0-crest.3`（fork `OrchesAdam/PalORM` 提交 `c72491ea`，`crest/p3-write-guard`；Core/PostgreSql/SourceGen 三包 nupkg 入库 + SHA256 表 + 中央版本锁定 + lock 文件；SourceGen 自 P3 起消费——编译期实体注册 `ModuleInitializer` 片段，analyzer 形态）。
- **S9 回归发现并修复的差分**：fork `UpdateAsync` 写全部非主键列（含 `CreationTime`/`CreatorId`），EF `PreserveCreationAudit` 保证创建列不被 Update 覆盖——adapter 新增 `PreservePersistedCreationAuditAsync`（按主键跨过滤预读还原，同 EF `EnsurePersistedTenantOwnershipAsync` 预读口径；预读不构成授权），接入单实体 Update 与软删；范围写无需还原（`IAuditedEntity : IHasConcurrencyStamp` ⇒ D7 范围写必拒）。
- **边界守卫**：PORM-I01 白名单演进——adapter 新增引用 `CrestCreates.Authorization.Abstractions`（`ICurrentUser`/`DataScope`）与 `CrestCreates.MultiTenancy.Abstract`（`ICurrentTenant`），二者为纯契约层、与 `Data.EFCore` 同口径；守卫更名 `PORM_I01_Adapter_References_Only_DataAbstractions_Domain_And_Context_Abstractions`，继续禁 ORM 兄弟/上层宿主。
- **测试与 G3 证据**：OrmProviders 新增 24（翻译器 19 + fragment 5）；IntegrationTests 新增 37（Suite A `PalOrmRepositoryContractTests` 19、Suite B `PalOrmTenantDataPermissionContractTests` 12、Suite C `PalOrmWritePathScopeTests` 3、seam 探针 3）。G3 终跑（真实 PG 16.16，`cc-197-pg` 38645，serial）：**19/19 + 12/12 + 3/3**；写路径负控：同租户越权按键写 0 行 + DB 零写入、预读后归属并发变更 → 条件写 0 行、重复软删 0 行；两条创建审计篡改负控。证据：`logs/issue-197-p3/g3/README.md`（含 S2 RED 缺口探针）、`logs/issue-197-p3/s9/README.md`。
- **S9 串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg`/`cc-s1-rabbitmq` + 专属 `cc-197-pg`，一次一个套件）：构建 0 错误；IntegrationTests 全量 **164/164**（166 装配 − 2 HealthConnectivity 环境排除）、OrmProviders **509/509**（485 + 24）、DependencyBoundaries **323/323**（首跑唯一失败为旧版守卫白名单，按 EF 同口径修订后全绿）。
- **诚实边界**：JIT-only，P3 不新增原生门禁（原生执行属 P5/G5）；投影查询内存实现、翻译器闭包求值 JIT-only；翻译器为有界子集（`Distinct`/任意方法调用确定性 NotSupported）；保留差分：缺失行异常类型（EF `InvalidOperationException` vs PalORM `CrestConcurrencyException`，均拒绝）、D6 有意严于 EF（宿主按键写仅共享行/单实体软删轮换戳/范围软删不轮换）；仅 PostgreSQL 16 / linux-x64 已执行，不推导其他 Provider/RID；adapter 尚无 src 宿主接线（P5 前不得接线）。

## 2026-12-03 — #197 P2：PalORM UoW Provider adapter + G2 真实 PG 故障证据（本地完成，未提交）

- **范围**：Issue #197 §4 P2（Crest 消费面 adapter，G2 依赖 G1）。新增 `src/Persistence/CrestCreates.Data.PalORM`：`PalOrmUnitOfWork<TProvider>`（sealed，实现 `IUnitOfWork` + Abandonable/CommittedNotifier/ManagedResource/DomainEventTracker，零跟踪形态——SaveChanges=0、无实体跟踪/LINQ/表达式翻译，查询面属 P3）与唯一装配入口 `AddPalOrmUnitOfWork<TProvider>(optionsFactory, capabilities?)`（内部 `AddUnitOfWorkProvider(OrmProvider.PalORM, …, supportsRequiresNew: false)`）；`OrmProvider` 枚举增 `PalORM`。
- **冻结包消费**：`CrestCreates.PalORM.Core`/`.PostgreSql` **7.1.0-crest.2**（v2 修订起；vendored feed `third_party/palorm-feed/` nupkg 入库 + `nuget.config` 本地源/source mapping + `Directory.Packages.props` 集中锁定）。crest.2 含 P1 受管会话 seam（`DataSession.AttachManaged`/`ManagedSessionLease`/`EnsureNotManaged`，origin commit `b711b198`）；crest.1 仅保留用于 G0 重放，不得作为 P2 消费版本。
- **测试与 G2 证据**：夹具先行 RED（OrmProviders 11 failed/3 passed；PG 9 failed）→ GREEN：行为 **15/15**（无 DB）+ 真实 PG **17/17**（`cc-197-pg` 38645，PG 16.16；13 契约 + 4 故障）。G2 场景：提交持久/回滚丢弃/隔离级别×3（`SHOW transaction_isolation` 实测）/join 完成时 owner 未提前结算/join rollback-only 全量丢弃/取消无半开会话/连接回收（pg_stat_activity 1→0，`Pooling=false`）/SQL 失败（23505 透传 `Npgsql.PostgresException`，PalORM 不翻译驱动异常）/`pg_terminate_backend` 后 commit 与未提交 dispose 均判 **Unknown+Failed**（PORM-I04），未提交 dispose 上抛 `UnitOfWorkCleanupException`（phases: abandon）。v2 故障矩阵（`PalOrmUnitOfWorkFaultTests`）：①断线后再次执行确定性失败（第二条命令被 PalORM 借入事务存活守卫 ITM-640/767 拒绝）且 armed/逃逸行均零落库、结算 Unknown+Failed；②捕获 23505 后 Continue 完成——flush 探针（事务内 `SELECT 1`）以 25P02 暴露 aborted 事务，State=RolledBack/TransactionOutcome=RolledBack/零通知/零落库；③Dispose 与 begin 并发——GatedOpenProvider 制造确定性窗口，放行后 begin 抛 ObjectDisposedException、连接 1→0、二次 Dispose 幂等；④提交已确认+清理失败（CleanupFaultingProvider 连接释放注入 IOException）——Committed 保留、无第二次写入。证据：`logs/issue-197-p2/{red,green,g2/README.md}`。
- **边界守卫**：`PalOrmAdapterArchitectureTests` 3 件——adapter ProjectReference 仅 `Data.Abstractions`+`Domain`（禁 ORM 兄弟/上层，PORM-I01 编译期强制）、`CrestCreates.PalORM.Core` 仅经中央版本钉住 `7.1.0-crest.N`、P3/P5 接线前 src 中仅 `src/Persistence` 可引用 adapter。CapabilityMap 项目准入 + 索引登记（**JIT-only 候选，未宣称 NativeAOT/trim**）。
- **串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg` + `cc-s1-rabbitmq` + 专属 cap/health/kafka/mongo，一次一个套件）：解决方案构建 0 错误；DependencyBoundaries **323/323**、OrmProviders **430/430**（415+15）、IntegrationTests **116/116**（103+13，含 HealthConnectivity——Redis/专属容器本次在运行）、SaaSHelpdesk **334/334**。
- **PR #205 审查修订（v2，2026-12-03）**：审查裁定「建议修订后再合并，G2 暂不放行」，四项全部落地。① P1 断线逃逸——`BeginTransactionAsync` 改为自建连接 + 原生事务 + `DataSession.AttachManaged` 受管视图（消费 crest.2 P1 seam 与租约），断线后命令由 PalORM 借入事务存活守卫/受管会话重绑守卫 fail-closed，零落库纳入 G2；② P1 aborted 事务被报已提交——`SaveChangesAsync`（flush 阶段）执行事务内 `SELECT 1` 探针，PG 将 COMMIT 降级为 ROLLBACK 的路径以 25P02 暴露，内核按已确认回滚分类（RolledBack/零通知/零落库）；③ P2 Dispose 与 begin 并发遗留连接——`_disposeRequested` 请求登记 + `ExitOperation` 协调回收 + `_disposed` 仅在清理完成后置位，拿不到所有权保留可重试状态；④ G2 补「提交已确认、随后清理失败」执行证据（测试侧包装 Provider 连接释放注入 IOException，`UnitOfWorkCommitCleanupFailureException` 下 Committed 保留、无第二次写入）。冻结包升 **7.1.0-crest.2**；新故障套件 `PalOrmUnitOfWorkFaultTests` 4/4；回归数字见下条 v2 回归行。
- **v2 串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg` + `cc-s1-rabbitmq` + 专属 cap/health，一次一个套件）：解决方案构建 0 错误（26 告警均既有类别，无一来自 PalORM）；DependencyBoundaries **323/323**（带 `CREST_RUNTIME_PG_CONNECTION`）、OrmProviders **430/430**、IntegrationTests **120/120**（103+17，含 HealthConnectivity）、SaaSHelpdesk **334/334**、PalORM 专项 OrmProviders 15/15 + PG 集成 17/17（13 契约 + 4 故障）。
- **PR #205 审查修订（R2，2026-12-04）**：审查裁定「建议修订后再合并，G2 暂不放行」，两项新问题落地（全部在 Crest adapter 侧，冻结包不变仍 7.1.0-crest.2）。① P1 业务会话可绕过 UoW 提前提交（`ManagedLease.Transaction.CommitAsync` 或会话原始 SQL `COMMIT` 后独立连接读到 1 行、回滚后仍 1 行）——`Session` 收口 `internal`（IVT 仅两个测试程序集），新增公开受限命令面 `IPalOrmUnitOfWorkCommands`（`ExecuteAsync`/`ScalarAsync`，仅参数化 `FormattableString`，不暴露连接/事务对象），执行前经 `PalOrmTransactionControlGuard` 词法守卫（逐句前导 token，拒 COMMIT/END/ROLLBACK/ABORT/BEGIN/START/SAVEPOINT/RELEASE、PREPARE TRANSACTION、SET TRANSACTION|SESSION；跳过字符串/引用标识符/dollar-quote/注释；故意不处理反斜杠转义以免 `'a\'; COMMIT` fail-open，`E'...\'...'` 可能误拒=fail-closed）；`ManagedResourceContext` 改为不透明身份对象，`ManagedTransactionHandle` 保留原生 DbTransaction（内核 P1/CAP 引用核对契约，与 EF 同口径）。G2 验收 `PalOrmUnitOfWorkCommandSurfaceTests`：7 种事务控制命令全拒 → 事务内仍 1 行 → 回滚零落库。② P2 连接打开忽略 `DbOptions.ConnectionTimeout`（200ms 配置下 UoW 路径等到 1605ms 调用方取消才退出）——打开+Initialize 挂 linked CTS + 条件 CancelAfter（Open 同步完成时重新武装以覆盖 Initialize），超时且 caller 未取消 → TimeoutException（同 `DataSession.CreateAsync` 型/消息），caller 取消原样传播；新故障测试 200ms→TimeoutException（<5s、caller 未取消）、30s 预算+300ms caller→OCE。
- **R2 串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg`/`cc-s1-rabbitmq` + 专属 `cc-197-pg`/health PG+Redis，一次一个套件）：根解决方案构建 0 错误；DependencyBoundaries **323/323**、OrmProviders **465/465**、IntegrationTests **124/124**（103+21，含 HealthConnectivity）、SaaSHelpdesk **334/334**；PalORM 专项 OrmProviders **50/50**（10 行为 + 34 守卫生放行矩阵 + 6 公开面反射）+ PG 集成 **21/21**（13 契约 + 6 故障 + 2 命令面）。
- **PR #205 审查修订（R3，2026-12-04）**：审查裁定「建议修订后再合并，G2 暂不放行」，两项新问题落地（全部在 Crest adapter 侧，冻结包不变仍 7.1.0-crest.2）。① P1 公开 API 仍返回可提交原生事务（`ManagedTransactionHandle` 属性与内核 `TryGetCurrentManagedTransaction` 两入口均取得同一 `DbTransaction`，提前提交后独立连接读到 1 行、回滚后仍 1 行）——`ManagedTransactionHandle` 改为**不透明引用标记**（每事务实例唯一；`IUnitOfWorkManagedResource` 契约本义「句柄仅用于身份关联、实现不得暴露可操作入口」），原生事务收口 **`internal NativeTransaction`**（IVT 仅两个测试程序集）供受控内部集成路径（内核 lease/borrower 接线、故障夹具），取代 R2 的「保留原生事务对象」边界；G2 断言属性/ambient 两入口同一不透明对象、不可转 DbTransaction/DbConnection。② P1 SQL 守卫漏 PostgreSQL 转义字符串后的事务控制（`SELECT E'\''; COMMIT` 实际提交 1 行；`SkipQuoted` 只处理成对引号）——守卫新增**可验证 SQL 形状**限制：`E'...'` 转义字符串、`U&'...'`/`U&"..."` Unicode 转义、字符串内「奇数个反斜杠紧邻引号」（standard_conforming_strings 歧义）一律拒绝，值必须参数化；偶数反斜杠 on/off 边界一致放行；词法矩阵 **52 例**（17 控制拒收 + 10 形状拒收 + 25 放行，含 dollar-quote 内 `E'\''` 不误判）。G2 覆盖：`SELECT E'\''; COMMIT` 探针原形 + `'a\''; COMMIT` + `U&...` 经业务入口全拒 → 事务内仍 1 行 → 独立连接 0 行 → 回滚零落库。
- **R3 串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg`/`cc-s1-rabbitmq` + 专属 `cc-197-pg`/health PG+Redis，一次一个套件）：根解决方案构建 0 错误（27 告警均既有类别，PalORM 0）；DependencyBoundaries **323/323**、OrmProviders **483/483**（R2 465 + 18 守卫行）、IntegrationTests **124/124**（103+21，含 HealthConnectivity）、SaaSHelpdesk **334/334**；PalORM 专项 OrmProviders **68/68**（10 行为 + 52 守卫词法 + 5 注册 + 1 公开面）+ PG 集成 **21/21**（13 契约 + 6 故障 + 2 命令面）。
- **R3 诚实边界**：守卫为词法级（只约束受限命令面，不替代数据库权限）；`E'...'`/`U&...`/奇数反斜杠紧邻引号一律拒收，合法但含这些形状的语句（如 `E'plain'`、`'C:\temp\'`）也会被拒，方向 fail-closed，值应参数化；`NativeTransaction` 为 internal（IVT 两个测试程序集），公开面与内核准入只见不透明身份；无新增原生门禁，仍 JIT-only / PostgreSQL 16 / linux-x64，不推导其他 RID/Provider。
- **PR #205 审查修订（R4，2026-12-04）**：审查裁定「`f9798cfd` 复审完成，G2 暂不放行」，两项新 P1（全部在 Crest adapter/内核侧，冻结包不变仍 7.1.0-crest.2）。① **Required 参与者直接提交 owner 事务**：内核 `CreateJoined` 复用 `owner._unitOfWork`，参与者拿到同一 Provider 实例直接 `CommitTransactionAsync` 即提前提交（探针：IsOwner=false 提交 → 独立连接 1 行，owner 回滚后仍在）。修复：内核新增 `UnitOfWorkExecutionContext.TryGetCurrentFrameSource`（当前可见的**最近**受管帧载体，不解析 owner——与 `TryGetCurrentManagedTransaction` 的 owner 解析互补）；`BeginTransactionAsync` 成功时捕获发起 Begin 的帧载体，`CommitTransactionAsync`/`RollbackTransactionAsync` 在事务存在时经 `EnsureOwnerSettlement` 做引用相等校验，join 帧（IsOwner=false）确定性拒绝；Begin 无帧且结算仍无帧（单元直连）保持既有语义；`AbandonPendingWork` 是内核终结路径不做该校验（方向安全）。G2：owner+join 双 scope 共享实例断言 → 参与者写入（独立连接 0 行）→ 参与者 commit/rollback 均被拒（消息 "owner"）→ join 完成 → owner 回滚 RolledBack/RolledBack → 0 行。② **SQL 校验与执行读取不同命令文本**：原实现校验 `Format` 后把原对象交 PalORM 再读一次；可变 `FormattableString`（Format 两次返回不同文本）可在校验后执行 `; COMMIT` 提前提交（探针 1 行）。修复：新增 `PalOrmCommandSnapshot.Capture`——校验前唯一一次读取 Format/ArgumentCount/各参数，固化为 `FormattableStringFactory.Create` 不可变快照，守卫与执行共用同一份快照；`ExecuteAsync`/`ScalarAsync` 统一走该路径。G2：Execute（首读安全 INSERT、次读同语句+`; COMMIT`：独立连接 0 行、note=首文本值、回滚 0 行）与 Scalar（首读 `SELECT 1`、次读 `SELECT 1; COMMIT`：待提交插入仍不可见、回滚 0 行）+ 无 DB `PalOrmCommandSnapshotTests` 冻结首读断言。
- **R4 串行回归**（SDK 11.0.100，linux-x64，长驻 `cc-s1-pg`/`cc-s1-rabbitmq` + 专属 `cc-197-pg`/health PG+Redis，一次一个套件）：根解决方案构建 0 错误（27 告警均既有类别，PalORM 0）；DependencyBoundaries **323/323**、OrmProviders **485/485**（R3 483 + 2 命令快照）、IntegrationTests **127/127**（103+24，含 HealthConnectivity）、SaaSHelpdesk **334/334**；PalORM 专项 OrmProviders **70/70**（10 行为 + 52 守卫词法 + 5 注册 + 1 公开面 + 2 命令快照）+ PG 集成 **24/24**（13 契约 + 6 故障 + 5 命令面）。
- **R4 诚实边界**：参与者结算收口只在 PalORM Provider（内核 join 共享实例语义不变；EF 同等收口属内核级改造，未在本 PR 实施）；`EnsureOwnerSettlement` 只约束显式 Commit/Rollback，`AbandonPendingWork`（内核终结路径）不校验、方向安全（回滚/释放）；无受管帧直连调用保持既有语义；命令快照固化的是 Format/参数一次读取，守卫仍是词法级；无新增原生门禁，仍 JIT-only / PostgreSQL 16 / linux-x64。
- **R4-G 治理项 + G2 放行裁定（2026-12-04）**：独立复审裁定「**G2：放行。阻断项：无。**」（R4 两项 P1 原始攻击路径均被真实阻断、两项变异负控可判别、70/70 与 24/24 独立复跑通过、身份/哈希核对一致），附四项非阻断登记。处置：① `Dispose`/`AbandonPendingWork` 回滚方向**登记，不加帧准入**——只回滚/释放、不提交，不可能使未提交工作持久化；契约登记为「共享 UoW 的释放/终结只由内核驱动，参与者经公开面调用属 API 误用」；② 关闭 **Abandon→Begin→Commit 链**：`BeginTransactionAsync` 新增开始准入 `EnsureOwnerFrameMayBegin`——最近可见帧为 join 帧（IsOwner=false）时确定性拒绝（消息 "owner frame"），owner 帧与无帧直连保持既有语义；③ 补 fail-closed 回归：join 帧为最近可见帧时 owner `CompleteAsync` 被拒（消息 "owner"）、State=Failed、TransactionOutcome=**Unknown**（提交派发前被拒不得报成功）、数据库 0 行；④ 修正 g2 README 历史阶段日志追溯注记（v2/R2/R3 数字为当时值，green 日志按路径被最新运行覆盖）。新增 PG 回归两条（`Participant_cannot_restart_the_shared_transaction_after_abandoning_it`、`Owner_settlement_is_rejected_while_a_join_frame_is_the_nearest_visible`）。
- **R4-G 串行回归**（SDK 11.0.100，linux-x64，专属 `cc-197-pg` + 长驻 `cc-s1-pg`/`cc-s1-rabbitmq`/health PG+Redis，一次一个套件）：Data.PalORM + IntegrationTests 项目构建 0 错误；PalORM 专项 OrmProviders **70/70**、PG 集成 **26/26**（24 + 2 治理回归）、OrmProviders 全量 **485/485**、IntegrationTests 全量 **129/129**（103+26，含 HealthConnectivity）；R4-G 仅改 PalORM adapter 与测试，内核/DependencyBoundaries/Helpdesk 无改动不重跑（R4 轮 323/334 仍有效）。证据日志（同路径覆盖）：`logs/issue-197-p2/green/` 下 r4g-build、ormproviders-palorm-green、pg-green、ormproviders-full-green、integration-full-green。
- **R4-G 诚实边界**：Begin 帧准入与结算帧校验只收口在 PalORM Provider（EF 未同等收口，属内核级改造）；`EnsureOwnerFrameMayBegin` 只拒绝「可见最近帧为 join 帧」的开始，参与者 Abandon 本身仍是登记的 API 误用面（方向仅丢弃）；owner 在被拒结算后落 Unknown+Failed 属 fail-closed 分类（提交派发前被拒也报 Unknown，不谎称成功）；无新增原生门禁，仍 JIT-only / PostgreSQL 16 / linux-x64。
- **R2 诚实边界**：事务控制守卫为词法级（只约束受限命令面，不替代数据库权限；`E'...\'...'` 内含转义引号的合法语句可能被误拒，方向 fail-closed）；`ManagedTransactionHandle` 仍是原生事务对象（业务面不经它执行命令；该句柄边界已被 R3 取代——公开面为不透明身份，原生事务收 internal）；无新增原生门禁，仍 JIT-only / PostgreSQL 16 / linux-x64，不推导其他 RID/Provider。
- **诚实边界**：JIT-only，P2 不新增原生门禁（原生执行属 P5/G5）；commit 确认后清理失败路径已有执行证据，但注入点是**测试侧包装 Provider** 的连接释放叶子（非生产 Npgsql 真实释放故障），`UnitOfWorkCommitCleanupFailureException` 分类本身（内核固定 Committed 不回滚，`UnitOfWorkScopeSettlement.cs:88`）由真实 Complete 链验证；lease provider/borrower 未实现（无验收夹具消费者，留 P3/P5；UoW 已消费 `ManagedSessionLease` 并在故障套件断言绑定/存活）；CAP 组合未探测；RequiresNew 不支持（BeginScope 期确定性拒绝，FreeSql/SqlSugar 先例）；仅 PostgreSQL 16 / linux-x64，不推导其他 RID/Provider。

## 2026-12-03 — #197 PalORM 路线设计 + P0 证据归档（设计 PR，未合并）

- **裁定**：PalORM（fork `OrchesAdam/PalORM`，7.1.0@6360a997，net11 单目标）作为 NativeAOT 业务持久化主 ORM 进入正式路线；EF Core 保留 JIT-only 维护线（#198）；P6 前默认宿主不变、PalORM opt-in、PostgreSQL 优先。
- **文档**：[P0 ADR](docs/review/2026-12-03-issue-197-p0-adr.md)（net11 重基线版：冻结基线表、TFM/驱动历史证据、API 缺口、包发行/CI、G0 剩余清单）；[路线设计](docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md)（P0–P6/G0–G6、adapter `src/Persistence/CrestCreates.Data.PalORM`、PORM-I01..I10 落点、测试骨架）；[P0 证据归档](docs/review/2026-12-03-issue-197-p0-evidence/README.md)（2026-12-01 net10 契约基线日志 71 文件，net11 重跑前不得引用为 net11 结论）。
- **关键设计决策**：① `OrmProvider` 枚举新增 `PalOrm` 成员，生成器分派同批更新；② 三 Provider 触发矩阵 §5 共享内核重评估 → 显式裁定 PalORM 仓储独立实现（无表达式翻译/无伪 IQueryable，与两 SDK 共同点不足；第二处同构缺陷才重开）；③ Generated CRUD typed adapter emitter 按 Provider 参数化（EF 零 diff；PalORM 输出 PalOrmQueryableBuilder 静态调用，不实现通用 LINQ）；④ 数据权限以 builder 形状提供，RED 才向 fork 提强制谓词能力；⑤ 单工具链 net11 取代 P0 初版双 TFM 候选宿主。
- **诚实边界**：设计阶段零生产代码；P0 日志为 net10 契约基线历史证据；G0（fork 冻结候选提交/net11 重跑组合与包资格/P1 RED net11 复验/上游 CI 失败根因/证据归档勾稽）未完成前不激活 P1。
- **评审修订（2026-12-03，PR #202 第一轮，已推送 ea55b532）**：① P1 写入路径——生成 CRUD Update/Delete 不经查询侧数据权限（`CrudServiceImplementationEmitter` GetAsync→ownership→仓储写），P3/P4 须把租户+Self/Org+软删+并发约束下沉到最终写命令或 fail-closed，验收含零写入负控；② P1 结算映射三分——提交确认后清理失败抛 `UnitOfWorkCommitCleanupFailureException` 固定 Committed（不得记 Unknown/重放），真实 PG 验证；③ P2 生成链事实修正——正式入口 `EntitySourceGenerator.GenerateRepositoryImplementation`（`:309`）+ `RepositoryGeneratorDiagnostics`（CCCREPO001/002），`RepositorySourceGenerator:509` 为死代码、`EntityAttribute.OrmProvider` 为字符串；④ P2 编译顺序——PalORM `ForAttributeWithMetadataName` 看不到同轮 SG 输出，映射走源码声明或 CoreCompile 前普通 Compile（G4 条件）；⑤ P2 qualify.sh 退出码聚合（显式 expected-RED + QUALIFY_FAILED 命名清单，沙箱注入 pack 19 / inherited-build 17 验证）；⑥ P2 归档补 `check-packages.py` + consumer/composition/candidate-consumer 源码 + 干净检出重建步骤；⑦ 导航与措辞（相对链接 `../../review/`、GeneratedCrud 28/28 = 25 非原生 + 3 原生门禁）。
- **评审修订（2026-12-03，PR #202 第二轮，本次）**：① P1 写入授权强化——预读（含带权限谓词的读）不构成写入授权：ReadCommitted 下预读与最终写命令之间行的租户/归属/软删可被并发修改；§3.4 改为**最终写命令原子校验**（Update/Delete 编译为条件写入，WHERE 主键+租户+Self/Org+软删+并发标记，受影响行 0 → 按「不存在或不可见」fail-closed；锁/隔离级别等价保证仅当有真实数据库并发证据），§6 `PalOrmWritePathScopeTests` 增「预读后归属变更」并发负控（断言受影响行 0、零越权 DB 写入、对外不可见）；② P2 qualify.sh 双重断言——每步同时检查退出码与本次运行日志诊断/sentinel（`NU1202`、`P0_*` 四 sentinel、`succeeded: 824/278/727` 计数、`Generating native code`、`ELF 64-bit`），并校验原生产物 ELF magic；错误原因的 RED（`NU1301` 顶替 `NU1202`）与静默退出均判 `QUALIFY_FAILED`；沙箱六场景验证（ok → `QUALIFY_OK`；NU1301 假 RED / 原生 exit 10 无 sentinel / 非 ELF / pack 19 / inherited-build 17 → 均 `QUALIFY_FAILED` 且命名清单点名）；`qualify-candidate.sh`/`qualify-composition.sh` 同步补 `file` + ELF magic 断言；③ 勘误——重建步骤改引 `logs/sdk-tarball-hash.txt`（官方 SDK 11.0.100 linux-x64 tarball SHA-512，已与 .NET release metadata 核对一致；原 `sdk-checksum.log` 仅为 `sha256sum -c` OK 记录，不作重建依据）。

## 2026-12-03 — 工具链升级 .NET 11（net11.0 / SDK 11.0.100 / EF Core 11）（已合并 PR #201，merge f999b048）

- **升级面**：`global.json` SDK `10.0.100` → `11.0.100`（`rollForward: latestMinor`，实际解析 SDK 11.0.100 / MSBuild 18.12.2）；`Directory.Build.props` 默认 TFM `net10.0` → `net11.0`（324 个文件变更，其中 276 个 csproj + 构建 props/targets/workflows；+450/−420 行；CodeGenerator 保持 `netstandard2.0`，BuildTasks 升 `net11.0`）。`Directory.Packages.props`：`RuntimePackageVersion`(EF Core/ASP.NET 栈) → 11.0.0、Npgsql / Npgsql.EntityFrameworkCore.PostgreSQL → 11.0.0、Microsoft.OpenApi → 3.11.1、Microsoft.CodeAnalysis.* → 5.12.0、Microsoft.Build.* → 18.12.2、Microsoft.AspNetCore.WebUtilities → `$(RuntimePackageVersion)`；MySql.EntityFrameworkCore 10.0.7、Scalar、Quartz、OpenIddict 等保持既有线。CI 三个 workflow 的 `dotnet-version` 统一 11.0.100。
- **兼容修复**：① EF Core 11 移除 `ExecuteSqlInterpolatedAsync` → 4 文件改 `ExecuteSqlAsync`（HelpdeskPermissionSeeder、HelpdeskTenantMigrationTargetGuard、HelpdeskTenantTargetBackfill、TenantDatabaseIsolationStore）；② `GetColumnName()` 收窄到 `IReadOnlyProperty` → 2 文件显式 cast（HelpdeskDbContext、EfCoreUniqueConstraintTarget）；③ SDK 11 默认注入 HotReload/JSModules 运行时配置导致开发宿主差异 → `CrestCreates.Web.csproj` 设 `EnableHotReloadInRuntimeConfigDevFile=false`；④ NU1510（net11 共享框架内置包）集中 NoWarn（刻意版本对齐）；NU1608（EF Design 11.0.0 精确约束 CodeAnalysis.CSharp 5.9.0 vs 我方 5.12.0）**保留为真实信号不抑制**；⑤ 构建期工具路径（BuildTasks.targets、JsonContracts Build props/Repository.props）net10.0 → net11.0。
- **测试侧两处 net11 行为修复**：① .NET 11 将 `Microsoft.Extensions.DependencyInjection.Abstractions`（声明 `IServiceCollection`）从 Microsoft.AspNetCore.App 移入 Microsoft.NETCore.App，CodeGenerator 测试的共享框架闭包只枚举 AspNetCore 目录 → `CrudConsumerFrameworkClosure` 改为同时枚举两个共享框架目录（修复 30/488 → **488/488**）；② .NET 11 `Host.StopAsync` 会把后台服务未处理异常传播给调用方（最小探针证实，`BackgroundServiceExceptionBehavior=StopHost` 先记 critical 再从 StopAsync 抛出）→ `KafkaSettlementTests.FailedDlqDelivery_StopsHostWithoutAdvancing_AndRestartRecovers` 显式捕获并断言 `ProduceException<string,byte[]>` / `ErrorCode.MsgSizeTooLarge`（消费端 rethrow 的 restart-required 设计不变，offset/calls 结算断言保留）。
- **JIT 回归**（SDK 11.0.100，linux-x64，长驻 PG `cc-s1-pg` + RabbitMQ `cc-s1-rabbitmq` + 专属 kafka/mongo/cap/health 实例，严格串行一次一个套件，`DOTNET_USE_POLLING_FILE_WATCHER=1`）：构建 0 错误；**76 个套件全部 EXIT 0**。批次一 40 套件：Application **449/449**、SaaSHelpdesk **334/334**、DependencyBoundaries **320/320**、DynamicApi **179/179**、OrmProviders **415/415**、Runtime.Persistence.PostgreSql **499/499**、Agent.ControlPlane **636/636**、Agent.Authoring **139/139**、Metadata **482/482**、Web.Tests **184/184** 等 37 个一次通过；3 个环境缺失型失败（Asset E2E、IntegrationTests、MongoDB）在补全 env 矩阵后重跑全绿——Asset E2E **148 passed + 2 opt-in skip**、IntegrationTests **103/103**（含 HealthConnectivity）、MongoDB **91/91**。批次二 36 套件：CodeGenerator **488/488**、BuildTasks **133/133**、JsonContracts BuildTasks **162/162**、RabbitMQ 单元 **58/58** + 集成 **37/37**、LocalEvent 集成 **121/121**、Agent.Tools **408/408**、Workflow **124/124**、Capability **189/189** 等 33 个一次通过；3 个失败修复后复验——CAP 集成 **38/38**（补 4 个专属容器名 env）、CodeGenerator **488/488**（共享框架闭包）、Kafka 集成 **27/27**（Host.StopAsync 行为适配）。
- **原生门禁**（SDK 11.0.100 + ILCompiler 11，linux-x64，真实 publish/link/run，18 条命令逐个串行）：**17 套 fixture 全部 EXIT 0**——Core **2/2**、CapabilityEndpoint **13/13**、GeneratedCrud **28/28**、TicketHttpProjection **7/7**、Authorization **1/1**、Mcp **1/1**、Mcp.Memory **1/1**、Data.Abstractions **1/1**、TenantTarget **1/1**、PostgreSql AotHost **1/1**、ControlPlane.JsonContracts **11/11**、Agent.Memory.Tools **1/1**、Agent.Tools **1/1**、LocalEvent AotHost **1/1**、RabbitMQ AotHost **2/2**、Asset **3/3**、Procurement **9/9**。AGENTS.md 的 SDK/BuildTasks 行已同步。
- **诚实边界**：仅 linux-x64；17 套原生门禁为既有 fixture 在 net11/SDK 11 下的复跑证据，**不新增任何 NativeAOT 声明**，不推导其他 RID/Provider；EF 全宿主仍按 #198 裁定为 JIT-only（本升级不移除该守卫）；NU1608（EF Design 11.0.0 ↔ Roslyn 5.12.0 精确约束差）未消解，作为真实依赖信号保留；JIT 套件为本地执行证据（GitHub workflows 保持手动禁用），不构成 CI 运行。

## 2026-12-03 — #198：EF 全宿主 NativeAOT 裁定为 JIT-only + 组合期确定性 fail-fast（本地完成，未提交）

- **#198-1 设计裁定**：EF Core 官方 NativeAOT 支持仍是实验性（需 compiled model/预编译查询，不支持动态 LINQ 与运行时模型构建）；EF 全宿主启动依赖 `HostMigrationAndSeedRunner` → `Database.MigrateAsync`、运行时模型构建与 OpenIddict EF 存储（`Expression.New`）——closed registration 无法交付可运行的 EF 原生宿主。结论：**EF-backed 全宿主正式声明 JIT-only**（JIT/trim 发布），NativeAOT 业务持久化路径归 #197（PalORM）；原生宿主组合必须在启动期 fail-fast 而不是落入 10 层 DI 异常墙。
- **#198-2 实现**：新增 `EfCoreRepositoryServiceCollectionExtensions.AddCrestEfCoreRepositories()`（`CrestCreates.Data.EFCore.Extensions`）作为开放泛型仓储注册唯一入口；`EnsureDynamicCodeAvailable(RuntimeFeature.IsDynamicCodeSupported)` 在 AOT 下抛确定性 `NotSupportedException`（消息点名 JIT-only / NativeAOT / closed fixture repositories）。5 处注册点收口：`EfCoreOrmModule`、`CrestCreatesWebApplicationExtensions.AddCrestWeb`、ERP/Helpdesk 的 `EntityFrameworkCoreModule`、`HelpdeskWebApplicationFactory` 测试夹具；其余开放泛型注册在 src/samples/tests 中零残留。
- **#198-3 单测**：新增 `EfCoreRepositoryRegistrationTests` **4/4**（两个 descriptor 均为 Scoped 开放泛型映射、AOT 负路径消息含 "JIT-only"/"NativeAOT"、JIT 正路径、null services 拒绝）。
- **#198-4 JIT 回归**（`~/.dotnet` SDK 10.0.114，linux-x64，严格串行一次一个套件）：解决方案构建 0 错误；OrmProviders **415/415**（411 + 4 新增）、SaaSHelpdesk **333/333**、ErpManagement **11/11**、Web.Tests **184/184**、IntegrationTests **101/101**（排除环境缺 Redis 的 HealthConnectivity；`CREST_ERP_TEST_RABBIT_CONTAINER=cc-s1-rabbitmq` 仅用于 `rabbitmqctl` 每夹具临时 vhost 建删）。Helpdesk 套件前两轮出现宿主构建期环境失败（`fs.inotify.max_user_instances=128` 耗尽，堆栈在 `WebApplication.CreateBuilder` 的 FileSystemWatcher，无产品断言失败）；以 `DOTNET_USE_POLLING_FILE_WATCHER=1` 重跑 333/333。
- **#198-5 原生验证**：`-p:CrestCreatesPublishMode=aot` publish/link 成功（EXIT 0，仅既有 OpenIddict IL2026）；原生二进制运行 **exit 134**，输出唯一确定性 `System.NotSupportedException: EF Core persistence is JIT-only: …`（`AddCrestEfCoreRepositories` ← `AddCrestWeb` ← `Program`），`VerifyOpenGenericAotCompatibility` 出现 **0 次**（取代 #55 记录的开放泛型 DI 异常墙）。六套既有原生门禁复跑全绿：Authorization **1/1**（35s）、CapabilityEndpoint **13/13**（1m26s）、GeneratedCrud **28/28**（1m39s，`CREST_GENERATED_CRUD_TEST_PG_CONNECTION` 指向 `cc-s1-pg`）、TicketHttpProjection **7/7**（3m28s）、AssetManagement **3/3**（4m32s）、Procurement **9/9**（2m31s）。
- **诚实边界**：SaaSHelpdesk.Web 原生宿主仍是**不可运行（设计内 fail-fast）**，本条目不是原生执行覆盖；六套门禁为既有 fixture 复跑，不新增 NativeAOT 声明（linux-x64，仅已执行场景）；EF persistence 自此正式记为 JIT-only，不推导其他 Provider/RID；#197 PalORM 原生持久化未开始。
## 2026-12-03 — PR #200 审查修复

- 准入从目录读取当前角色成员关系，与令牌签发时的成员关系解耦。本人有效权限直接投影准入帧；帧只读且请求结束即撤销 ambient 生命周期。
- 权限缓存键无歧义，设定容量上限，目录读完后再次判定到期。ACL 隔离同 ID 的目录/外部主体，EF 按 Ordinal 复核租户键。资源授权注册表冻结，声明依赖在宿主启动校验。Authorization 原生门禁纳入 CI 与 Full Validation。
- 证据边界沿用 §23，授权审计持久化、显式系统执行主体、目录故障的 503/readiness 分类仍缺端到端交付。

## 2026-12-03 — #55：拦截器 provider 解析收口到 IServiceProviderAccessor 契约（本地完成，未提交）

- **#55-1 契约收口**：新增 `ServiceProviderAccessorExtensions.ResolveService<T>`（null-safe，`accessor?.ServiceProvider?.GetService(typeof(T)) as T`）落 `CrestCreates.Aop.Abstractions`；`MethodContextExtensions` 的 `GetServiceProvider`/`GetService<T>`/`GetService(Type)` 全部改由 `context.Target as IServiceProviderAccessor` 契约解析，不再存在 pinned/静态兜底；四个 AOP 拦截器（`PermissionMoAttribute`/`CacheMoAttribute`/`MultiTenantMoAttribute`/`AuditedMoAttribute`）同口径改写。语义保持：权限门仍 fail-closed（缺 accessor 即拒绝并点名契约），缓存/租户/审计维持既有降级或 `AuditedMethodAccountabilityRuntimeContext` 优先路径。
- **#55-2 移除 pinned 宿主钩子与包**：删除 `CrestCreatesWebApplicationExtensions` 中的 `builder.Host.UsePinnedScopeServiceProvider()`；`Directory.Packages.props` 移除 `DependencyInjection.StaticAccessor.Hosting`、`Rougamo.Extensions.DependencyInjection.Abstractions`、`Rougamo.Extensions.DependencyInjection.Microsoft`；Aop 相关项目改引 `Rougamo.Fody`（Caching、AuditLogging.Abstractions 新增 `FodyWeavers.xml`；AuditLogging.Abstractions 增 `Aop.Abstractions` 项目引用）。
- **#55-3 校验开启后的测试侧收口**：pinned 工厂安装的是非校验 ServiceProviderFactory，移除后 Development 默认 `ValidateScopes/ValidateOnBuild=true` 才真正生效。SaaSHelpdesk 测试 5 个文件把根 provider 解析 scoped（`IPermissionGrantManager`/`IPermissionGrantStore`/`ISettingManager`/`IPasswordHasher`）改为 `CreateScope()` 模式；`HelpdeskHostConfigurationTests` 的 partial-host late-config 用例显式关闭校验（只构建局部服务图，不弱化真实宿主）。`CapabilityServiceCollectionExtensions` 拆出 opt-in `AddCapabilityDescriptorGovernance()`（handler/schema bootstrap 校验器 + descriptor binding status contributor，依赖描述符治理组合），`AddCapabilityRuntime()` 只保留运行时主链；Asset/Procurement 描述符宿主显式调用治理注册。
- **#55-4 回归与原生门禁**（`~/.dotnet` SDK 10.0.114，linux-x64，严格串行一次一个套件）：解决方案构建 0 错误（12 已知警告）；SaaSHelpdesk **333/333**（首轮 331/333 证明 scoped 修复判别力）、ErpManagement **11/11**、DependencyBoundaries **320/320**、Infrastructure **34/34**、Capability **189/189**、Application **443/443**、DynamicApi **179/179**、AssetManagement **29/29**、Procurement **29/29**、AuditLogging **58/58**。原生 publish/link/run 门禁六套全绿：Authorization **1/1**（36s）、CapabilityEndpoint **13/13**（1m29s）、GeneratedCrud **28/28**（1m43s，`CREST_GENERATED_CRUD_TEST_PG_CONNECTION` 指向 `cc-s1-pg`）、TicketHttpProjection **7/7**（3m34s）、AssetManagement **3/3**（4m28s）、Procurement **9/9**（2m24s）。
- **#55-5 SaaSHelpdesk.Web 原生 run 边界**：`-p:CrestCreatesPublishMode=aot` publish/link 成功（EXIT 0，114MB 原生二进制；告警仅 EF Core/OpenIddict 既有 IL2026/IL3050/IL2104 债务）。原生启动冒烟（Development，DI 校验开启，`cc-s1-pg`）：**原 exit 134（`ServiceScopeFactoryPinnedReplacer` "The ServiceProvider implementation has changed"）消失，运行日志零 pinned 痕迹**；现阻断为既有 NativeAOT DI 组合限制——开放泛型仓储 `IRepository<T, Guid>`/`ICrestRepositoryBase<T, Guid>` 的 `Guid` 为值类型，`CallSiteFactory.VerifyOpenGenericAotCompatibility` 在 AOT 下无法为开放泛型生成 call site（`ValidateOnBuild` 与运行期解析同因）。该限制属 EF 全宿主原生链未验证边界，与 pinned scope 无关；开放泛型仓储注册（`EfCoreOrmModule`/`AddCrestWeb`）不在 #55 范围，未修复，需后续独立工作项（closed registration 或宿主组合改造）。
- **诚实边界**：六套原生门禁是既有 fixture 在 #55 改动后的复跑，不新增 NativeAOT 覆盖声明（linux-x64，仅已执行场景）；SaaSHelpdesk.Web 全宿主原生执行仍未验证（开放泛型 DI）；不推导其他 RID/Provider/认证链组合。

## 2026-12-03 — vNext 权限内核 R1：资源授权契约 + 冻结注册表 + 默认评估器（已提交 `72d22769`）

- **R1-1/2/3 契约与内核**：`ResourceRef`（`Domain.Shared.Permissions`）+ `ResourceDataScopeMode`（`Tenant`/`Owner`/`Acl`/`Policy`）、闭合决策码表（`Allowed`…`PolicyError`，数值 0–9 回归钉死）、`ResourceAuthorizationRequest`/`BatchRequest`/`Result`、`IResourceAuthorizationService`（单条 + 批量索引对齐）、`IResourceOwnerProvider`（null 即拒绝、异常不转 allow）、`ResourceAuthorizationDefinition`/`IResourceAuthorizationDefinitionProvider` 落 `CrestCreates.Authorization.Abstractions`；`ResourceAuthorizationRegistry`（singleton，组合期聚合、Ordinal 去重即启动失败、只读 `Find`、无运行时注册/无反射）与 `ResourceAuthorizationService`（scoped，帧唯一主体来源）落 `CrestCreates.Authorization`。评估顺序：未认证 → 超管旁路（留痕）→ 未注册类型 → 租户失配（双 null 宿主放行）→ 动作权限（L1 前置防御纵深，provider 不调用）→ 模式（`Tenant` 允许 / `Owner` provider 与帧 SubjectId 比对 / `Acl`/`Policy` 固定 fail-closed）。`AddCrestAuthorization()` 注册 registry + service；宿主经 `AddResourceAuthorizationDefinitionProvider<T>()` 声明。审计复用 `IPermissionDecisionAuditSink`，事件 additive 增 `ResourceType`/`ResourceId`/`ResourceDecisionCode`；允许不记录、拒绝/bypass 单条记录、批量聚合一条（bypass 优先）、sink 故障不翻转决策。
- **R1-4/5 回归与守卫**：单元 27/27（registry 8 + service 19，含决策码闭表、批量对齐/单审计、sink 故障、provider 异常传播、无权限不调 provider）；架构守卫 RES01–RES04（`ResourceAuthorizationArchitectureTests`：owner provider 单消费点、service 单实现、registry 冻结无变更面、定义仅经 Abstractions 构造）。R1 串行回归（SDK 10.0.114，`cc-s1-pg` + `cc-s1-rabbitmq`，一次一个套件）：构建 0 错误；Application **394/394**、DependencyBoundaries **317/317**、Capability **189/189**、DynamicApi **179/179**、SaaSHelpdesk **329/329**、IntegrationTests **101/101**（排除 HealthConnectivity——环境缺 Redis）、Asset E2E **148 + 2 opt-in skip**、AssetManagement **29/29**、ErpManagement **11/11**。
- **诚实边界**：R1 未进入原生执行链，不新增 NativeAOT 覆盖（AOT 兼容性仅为设计约束，未验证）；R1 交付时 `Acl`/`Policy` 模式只有契约与固定拒绝（ACL 已由 R2 落地，见下一条；R3 未开始）；`AuthorizeManyAsync` 的批量存储查询在 R1 未实现（R2 已补 Acl 模式分组预取）；业务 Handler 接入不在 R1。实施细节见 spec §20。

## 2026-12-03 — vNext 权限内核 R2：ACL 存储 + 管理面 + Acl 模式评估（本地完成，未提交）

- **R2-1..R2-4 契约/存储/端口/评估**：`ResourceAclEffect`（Allow=1/Deny=2，0 未定义）落 Domain.Shared；`ResourceAclRecord`（结构守卫：资源/权限/主体非空、效果已定义、**Deny 仅 User**）与 `ResourceAclValidationException`（`ACL_PERMISSION_NOT_DEFINED`/`ACL_TENANT_CONTEXT_REQUIRED`，派生 InvalidOperationException → 线上 `Crest.Operation.Invalid`）落 Authorization.Abstractions；`ResourceAclEntry : Entity<Guid>` 落 Domain.Permission，`IResourceAclRepository` + EF `ResourceAclRepository` 落领域/持久层；`CrestCreatesDbContext` 增 `ResourceAclEntries` 表（六列唯一索引、枚举 int），即宿主目录库。`ResourceAclCanonicality` 统一行可见性：全部身份列规范拼写才可见（含非 User Deny 行不可见）；仓储在 DB 候选后做 Ordinal 复核 + canonical 过滤，`DeleteForResourceAsync` 按 tenant/resource 身份列清理（subject 非规范行也删除）。`IResourceAclManager`/`ResourceAclManager` 为唯一写路径：绑定租户=目标租户（宿主上下文拒绝、超管不例外）、权限名必须在冻结目录、幂等 upsert、审计事件 `ResourceAclAuditEvent`（Upserted/Removed/Cleared + actor）经 `IResourceAclAuditSink`（默认 Null）。`IResourceAclStore.GetEntriesAsync` 为评估读端口。Acl 分支评估：帧无租户 → `DeniedByAcl`；匹配主体（User=帧 SubjectId / Role=帧 RoleIds / ProviderRole=帧 ProviderRoleKeys）；匹配 User Deny 立即拒绝（与行序无关），任一 Allow → Allowed，否则拒绝；store 异常传播；批量按 resourceType 分组一次预取（无 N+1）。`Policy` 仍固定 `DeniedByPolicy`（R3）。
- **R2-5/R2-6 管理面与样例**：`IResourceAclAppService`（`/api/resource-acls`：POST entries / DELETE entries / GET entries / DELETE by-resource，`Context=Tenant`；读/写 = `PermissionManagement.Read`/`Manage`；`ResourceAclHttpProjectionAnchor` ExplicitHost 投影；`AddPermissionManagement` 注册服务）；DI：`AddCrestAuthorization` 增 Null audit sink + Scoped store/manager，`IResourceAclRepository` 由 ORM/平台预设/样例模块提供（与 grant 仓储同模式）。Helpdesk/ERP 宿主 DbContext 增 `DbSet` 与 `AddResourceAclEntries` 迁移（`20261203041102`/`20261203041157`，Helpdesk 迁移历史 4→5）；租户库模型守卫把 `ResourceAclEntries` 归入宿主表清单。
- **R2-7/R2-8 回归与真实 HTTP**：`ResourceAclManagerTests` 13 条 + `ResourceAuthorizationServiceTests` 新增 11 条；架构守卫 RES05/RES06（`IResourceAclStore`/`IResourceAclRepository` 消费点白名单）。`DualTenantHttpAcceptanceTests` **12/12**（含 4 条 ACL 验收：宿主目录往返 + 幂等 Deny 更新 + 单行/批量删除；跨租户隔离含动态第三租户；Deny+Role 400 `Crest.Request.InvalidArgument`、未定义权限 400 `Crest.Operation.Invalid`、零行副作用；无租户头宿主 403 `Crest.Auth.Forbidden`（CAPABILITY_CONTEXT_REQUIRED 线上码）与无授予普通用户 403）。宿主上下文澄清：seed 创建名为 "host" 的真实租户行，`X-Tenant-Id: host` 为宿主租户绑定上下文，未绑定上下文才被能力上下文契约拒绝。
- **R2-9 串行回归**（`~/.dotnet` SDK 10.0.114，`cc-s1-pg` + `cc-s1-rabbitmq`，linux-x64，一次一个套件）：构建 0 错误；SaaSHelpdesk **333/333**、Application **418/418**（R1 394 + ACL 新增 24）、DependencyBoundaries **319/319**（R1 317 + RES05/RES06）、OrmProviders **411/411**、Runtime.Persistence.PostgreSql **499/499**、Capability **189/189**、DynamicApi **179/179**、IntegrationTests **101/101**（排除环境缺 Redis 的 HealthConnectivity）、Asset E2E **148 + 2 opt-in skip**、AssetManagement **29/29**、ErpManagement **11/11**；因 AssetHostModule 改动复跑既存 Asset 原生门禁（AotFixture 真实 publish/link/run）**3/3** 通过，不扩大任何 NativeAOT 声明。
- **测试基础设施修复**：长驻 PG `max_connections` 容量竞态——套件按测试方法级重建 schema 工厂，Npgsql 默认 300s 空闲寿命使连接跨测试累计触及上限（首跑 208 失败、重跑 24 失败，全部为 1ms 夹具初始化拒连，无产品断言失败）；`ExternalTestServices.RequiredConnectionString` 收紧池参数 `ConnectionIdleLifetime=10`/`ConnectionPruningInterval=2`（纯测试环境调参），且该调参只应用于可解析的 Npgsql 连接串——AMQP URL/Redis 端点原样透传（否则 ERP 夹具在构造期把 AMQP URI 当连接串解析即抛 Format 错误）；`AuthorizationStartupTests` 最小宿主补 `Mock.Of<IResourceAclRepository>()` 叶子（与既有 grant/user/role 仓储同模式）；Asset 宿主补 `AssetResourceAclRepository`（内存 ACL 仓储，Ordinal 身份、canonical 可见性与 `DeleteForResourceAsync` 清理语义与 EF 实现一致）并在 `AssetHostModule` 注册——R2 DI 新增后最小授权宿主需要 ACL 仓储叶子。
- **诚实边界**：R2 未新增原生执行链，不新增 NativeAOT 覆盖（AssetHostModule 改动仅按既存 AotFixture 门禁复验 **3/3**，linux-x64，不构成新覆盖）；ACL 存储仅 EF Core + PostgreSQL（Helpdesk/ERP 宿主目录库）验证，HTTP 验收在 JIT 宿主；Asset 的 ACL 仓储是样例内存实现（非 EF）；判定仅按 `(tenant, resource, permission, subject)`，无继承/条件/动作级 Deny；批量预取只对 Acl 模式按类型分组。R3（策略 + `PolicyError` + 冻结守卫 + 原生覆盖）未开始；业务 Handler 接入不在 R2。实施细节见 spec §21。

## 2026-12-03 — vNext 权限内核 R3：ABAC 策略贡献 + 资源属性端口 + Policy 模式 + 原生门禁（本地完成，未提交）

- **R3-1/R3-2 契约与评估**：`IResourceAuthorizationPolicy`（`EvaluateAsync(ResourcePolicyContext)`）、闭合判决表 `ResourcePolicyVerdict`（Deny=0/Allow=1）、`ResourcePolicyContext`（帧 SubjectId/TenantId/权限/ResourceRef/帧 RoleIds/ProviderRoleKeys/`object?` 资源快照）、`IResourceAttributeProvider`（`FindSnapshotAsync`，每类型声明一次、DI 解析，null 交策略裁量）落 `Authorization.Abstractions`；策略是代码，无 DSL/外部 PDP/运行时注册。定义构建：`ResourceAuthorizationDefinition` 增 `AttributeProviderType`/`Policies`（`ResourcePolicyRegistration` 权限名+类型，构造强制实现接口）；`WithPolicy<TPolicy>(permission)`/`WithAttributeProvider<TProvider>()` 仅 Policy 模式合法（非 Policy 携带即 Build 失败），同 `(权限, 策略类型)` 重复即 Build 失败，同权限多策略按声明序评估。DI：`AddResourceAuthorizationPolicy<T>()`/`AddResourceAttributeProvider<T>()`（scoped、`PublicConstructors` 注解）。评估（`EvaluatePolicyAsync`，前置阶梯不变）：无注册策略 → `DeniedByPolicy`；属性端口/策略异常、未定义判决、非调用方取消 → `PolicyError`（调用方取消传播）；任一策略 Deny 立即拒绝（Deny 优先），任一 Allow 且无 Deny → `Allowed`，全 Deny → `DeniedByPolicy`。注册冻结 + 编译期闭合。
- **R3-3 单元与守卫**：`ResourcePolicyEvaluationTests` 场景覆盖（Allow/Deny 优先/多策略次序/快照传递/端口异常/策略异常/未定义判决/取消语义/定义构建拒绝）+ `ResourceAuthorizationRegistryTests` 扩充（+8）；Application **443/443**（R2 418 + 25）。架构守卫 RES07（`ResourceAuthorizationArchitectureTests`）：`IResourceAuthorizationPolicy`/`IResourceAttributeProvider` 消费点白名单钉死四文件（契约/定义/内核/DI），`new ResourcePolicyRegistration(` 仅定义文件，Authorization 源码禁 `Activator.CreateInstance`/`Assembly.GetTypes`/`Assembly.Load`/`Type.GetType(`——§11 守卫⑦（资源类型/策略注册冻结且编译期闭合）自此闭环。RES05/RES06 白名单补入 Asset 内存 ACL 仓储两文件（R2 回归遗留守卫缺口修复）。
- **R3-4 原生门禁（linux-x64，NativeAOT-verified 新增）**：`tests/Framework/Infrastructure/CrestCreates.Authorization.AotHost`（`PublishAot=true`，真实 registry + service，仅替换帧访问器/审计 sink/服务提供者/ACL store/owner/属性端口/策略叶子）+ `CrestCreates.Authorization.AotFixture.Tests` 门禁（linux-x64 skip 守卫）。真实 publish/link/run **11 场景 12 sentinel**（TENANT/OWNER/ACL/POLICY_ALLOW/POLICY_DENY/POLICY_MISSING/POLICY_ERROR/DENY_PRIORITY/BATCH/SUPERADMIN_BYPASS/BASELINE_FAIL_CLOSED + 总 NATIVE_OK）+ 三条组合冻结负控（重复策略/非 Policy 携带策略/非 Policy 携带属性端口）exit 1 + `NEGATIVE_CONTROL_CAUGHT` 无成功 sentinel + 未知控制 exit 2。IL 警告断言只针对 fixture 自身源码路径（csproj tag 路径含 fixture 目录名会误匹配依赖告警）；`WarningsAsErrors` 只含 `SYSLIB1034`（Ticket 先例，Caching/Redis 既有 IL2026/IL3050 属闭包债务、fixture 不触达 Redis）。两新项目已登记 `CrestCreates.slnx` 与 `solutions/CrestCreates.All.slnx`。
- **R3-5 串行回归**（`~/.dotnet` SDK 10.0.114，linux-x64，一次一个套件）：根解决方案（含新项目）构建 0 错误；Application **443/443**；DependencyBoundaries **320/320**（注 `CREST_RUNTIME_PG_CONNECTION` 指向 `cc-s1-pg` 5497；缺参时 3 个 ControlPlane 用例按环境缺参失败）；Authorization 原生门禁 **1/1（35s）**。R3 为纯 additive 内核变更，R2-9 宿主/样例矩阵不重跑。
- **诚实边界**：NativeAOT 声明只覆盖该 fixture 实际执行的 11 场景/12 sentinel（linux-x64，SDK 10.0.114 + ILCompiler 10.0.14），不推导 EF/PG ACL 存储、管理 HTTP、真实认证/租户链、其他 RID；Policy 无批量属性预取（`AuthorizeManyAsync` 逐条评估）；业务 Handler 接入（「只能编辑自己的工单」样例）不在 R 轨道；R 轨道 R1–R3 至此全部落地实施细节见 spec §22。

## 2026-12-03 — vNext 权限内核 B5：语料收尾 + 证据同步 + 全量回归（已提交 `4d00d1e9`）

- **B5-1 语料收尾与守卫映射**：active `src/`/`samples/` 无归档权限类型引用（`PermissionSync*` 仅存陈旧 `obj/` 产物）；`TenantBoundaryMiddleware` 仅作为 ADM01 反向断言存在；`is_super_admin` 仅存在于发证 claim、`CurrentUser` 无帧回退与 OpenIddict claim 再签发（非决策点）；`TenantName` 仅展示/日志/DTO。§11 八件映射：① 租户 schema 模型守卫（Helpdesk/ERP）+ B2-5/B4 归档守卫；②③④ `PermissionIdentityArchitectureTests` + `AdmissionDecisionPointArchitectureTests` ADM01–06；⑤⑧ 目录/授予校验与 Ticket 元数据负控；⑥⑦ 归 R 轨道。
- **B5 回归暴露并修复的宿主/夹具缺口（非内核缺陷）**：`ExecutionFrameMiddleware`/`UseExecutionFrame` 从 `src/Platform/CrestCreates.Web/Authorization/` 迁入 `src/Framework/Web/CrestCreates.AspNetCore/Authorization/`（namespace `CrestCreates.AspNetCore.Authorization`，+MultiTenancy.Abstract 引用），Asset AOT 宿主链不引入 Platform/OpenIddict，`UseCrestWeb`/ADM02–04 白名单/`ExecutionFrameMiddlewareTests` 同步新路径。Asset 非 HTTP 派发在 B3 帧化后无帧 dispatch 被 `AuthorizationMiddleware` fail-closed（outbox 派发 `apply-maintenance` 返回 `UNAUTHORIZED`，维护完成链 30s 轮询超时）：`AssetGoldenExecutionFrame` 改委托执行契约 `RunAsync(...)`——AsyncLocal 帧在辅助方法 `await` 之后的设置不会回流到调用方（最小 repro 验证），帧发布与实际动作必须同处一个向下传播的 scope；outbox 消费者经 scoped `AssetExecutionFrameScope` 执行（规避 CCOCA004 的 IServiceProvider 构造禁令），但 `IExecutionFrameResolver`/`IExecutionFrameAccessor`/`.Change(` 仍只出现在 ADM03/ADM04 白名单文件；golden scenario 拆 MCP/Agent 两个 scope（保留 exit code 13 语义）。Database.Migrations 冒烟夹具三处修复（玩具迁移 `MigrationsAssembly`、忽略 `PendingModelChangesWarning`、`sqlite_master` 计数改 `SqlQueryRaw<int>`）。
- **B5 gate 全量串行回归（SDK 10.0.114，长驻 PG16 `cc-s1-pg` + RabbitMQ `cc-s1-rabbitmq`，linux-x64，阶段 1–6 严格串行）**：解决方案构建 0 错误；**91 套件全部 EXIT 0**——Application **367**、CodeGenerator **488**、Runtime.Persistence.PostgreSql **499**、OrmProviders **411**、Agent.ControlPlane **636**、Agent.Tools **408**、SaaSHelpdesk **329**、DependencyBoundaries **313**、Capability **189**、DynamicApi **179**、Workflow 124、Local 集成 121、Asset E2E **148（+2 opt-in skip）**、IntegrationTests 101（排除 HealthConnectivity——环境缺 Redis）、ErpManagement 11 等；16 个原生 publish/link/run 门禁全部通过（GeneratedCrud 28、**CapabilityEndpoint 13**（§11 复跑要求）、Ticket 7、Asset AotFixture **3**、Procurement 9、PostgreSql 1、RabbitMQ 2、Mcp 1/1、ControlPlane JSON 11、Core 2、Data.Abstractions 1、TenantTarget 1、Local 1、Agent.Memory.Tools 1、Agent.Tools 1）。诚实边界：仅 linux-x64；HealthConnectivity 排除为环境缺 Redis、非产品结论；NativeAOT 支持声明不因 B5 扩大；B5 本地完成、未提交（等待审查）。实施细节见 spec §19。

## 2026-12-03 — vNext 权限内核 B4：宿主切换 + 租户库 schema 分离（已提交 `05917c16`）

- **B4-1/3 宿主目录绑定**：Helpdesk `HelpdeskHostDirectory`（原 `HelpdeskPermissionDirectory` 更名）与 ERP `ErpHostDirectory` 为宿主 `ConnectionStrings:Default` 构建的 scoped 目录上下文（`EfCoreDbContextAdapter`，不经请求租户路由）；`services.Replace` 把 `IPermissionGrantRepository`/`IUserRepository`/`IRoleRepository`/`IUserRoleRepository`/`IRefreshTokenRepository`/`IIdentitySecurityLogRepository`/`ITenantRepository` 绑定到目录上下文，`IAuditLogRepository` 保持租户绑定。Helpdesk provisioning 三件（`HelpdeskPermissionSeeder`/`HelpdeskTenantPortalGrantContributor`/`HelpdeskDirectoryPermissionBackfill`）与 ERP `ErpDataSeeder` 授权播种只读写宿主目录库。
- **B4-2/3 租户库 schema 分离**：`HelpdeskDbContext`/`ErpManagementDbContext` 保留宿主全模型；租户库 context 业务-only——`HelpdeskBusinessDbContext`（抽象）+ `HelpdeskTenantDbContext`、`ErpBusinessModelConfiguration.Configure(ModelBuilder)` + `ErpTenantDbContext`，独立 `TenantSchema/Migrations`；ERP 租户目标与宿主目标（Host lowercase + Port + Database 全等）相同时共享宿主全上下文。`TenantDbContextFactorySourceGenerator` 跳过抽象 DbContext 模型基类；生成器测试桩 `DbContextOptions<T> : DbContextOptions` 对齐真实 EF 层次。
- **Agent 创建改写**：`AgentAppService` 去 `[UnitOfWorkMo]`/手搭工厂，身份行创建经 `UserAppService` 身份主链（逐写自动保存、`Users.Manage` 前置零副作用），仓储注入宿主绑定；目录 UoW 草稿归档 `99_RecycleBin/issue-vnext-permission-kernel-b4-directory-uow/`（框架身份流内租户绑定 Feature 读取与宿主连接窗口冲突，内核逻辑资源守卫确定性拒绝属正确行为）。
- **模型守卫与双租户 HTTP（B4 gate）**：`TenantSchemaModelGuardTests`（Helpdesk/ERP）断言租户模型无 `Users`/`Roles`/`UserRoles`/`PermissionGrants`/`RefreshTokens`/`IdentitySecurityLogs`/`Tenants`/`TenantConnectionStrings`/`TenantInitializationRecords` 且含业务表 + Setting/Feature/AuditLog；`DualTenantHttpAcceptanceTests` 8/8（Agent 创建落宿主目录且租户库无 `Users`、回填不建租户授权表、撤销不复活、门户授予/撤销走宿主目录、租户管理员不可达 Global scope）。归档结论：每租户库播种内核已于 B2-5 归档，B4 无新增文件级归档（原位分离），active 树无归档引用，Boundary 归档守卫通过。
- **B4 回归（串行，SDK 10.0.114，长驻 PG16 + RabbitMQ）**：构建 0 错误；Application **367/367**、SaaSHelpdesk **329/329**、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **313/313**、DynamicApi **179/179**、Capability **189/189**、IntegrationTests **101/101**（ERP 环境变量注入；排除 HealthConnectivity——环境缺 Redis）、ErpManagement **11/11**、AssetManagement **29/29**、CodeGenerator **440/440** + MSBuild **48/48**、TicketHttpProjection **7/7**（1 JIT + 6 原生 publish/link/run linux-x64；证据 JSON 重写：矩阵 gateExit 0 + 15 场景/总 sentinel，五负控 1/1/1/134 非零无 sentinel）。诚实边界：pre-B4 租户库不迁移（无兼容期）；Helpdesk/ERP 上下文仍承载宿主全模型（目录库）；身份写为逐写自动保存、无目录事务；B4 未新增原生门禁。实施细节见 spec §18。

## 2026-12-02 — vNext 权限内核 B3：准入帧 + 超管事实（已提交 `1f5039b4`）

- **B3-1/2 执行帧与帧化内核**：`ExecutionFrame`（immutable：IsAuthenticated/IsSuperAdmin/SubjectId/TenantId/SubjectTenantId/AuthenticationProvider/RoleNames/RoleIds/ProviderRoleKeys/Permissions，`CreateAnonymous`）与 `IExecutionFrameAccessor`/`ExecutionFrameAccessor`（AsyncLocal，`TryAddSingleton`；子 DI scope 如 requiresNew UoW 读同一帧）落 `CrestCreates.Authorization`；`ExecutionFrameResolver` 是唯一 claim 入口与唯一消费点。解析语义：匿名 → 匿名帧；非 provider 主体经 `IUserRepository.FindIdentityRecordAsync`（绕过租户过滤）取目录身份，缺失/停用即拒绝；超管只认目录 `IsSuperAdmin`，`is_super_admin` claim 不参与；provider 主体（`cc:auth_provider` claim）不查身份记录、永不超管、仅按 provider role keys 读授予。`PermissionChecker` 只做帧集合判断，无帧/匿名帧 fail-closed；超管旁路与拒绝经 `IPermissionDecisionAuditSink` 留痕（`SuperAdminBypass`/`Denied`，sink 故障只记日志、绝不翻转决策）。`CurrentUser.IsSuperAdmin` 读帧，claim 回退仅服务重做期无帧非 HTTP 调用方。`SystemSubject` 帧与审计未实现（后续切片）。
- **B3-3 超管事实目录化**：`TenantBootstrapper` 创建租户管理员为普通主体（不设 `IsSuperAdmin`）；`BootstrapBasicPermissionsAsync` 与 `TenantBootstrapOptions.BootstrapAdminRole`/`BootstrapBasicPermissions`/`BasicPermissions` 删除；超管只经宿主 `HostIdentityDataSeeder`。
- **B3-4 准入中间件收敛**：`ExecutionFrameMiddleware` + `UseExecutionFrame`（UseAuthentication 后、UseAuthorization 前）为唯一准入点，只调用解析器并经访问器发布帧，不做租户/权限判断；拒绝落 401 `{Code:401,"身份未激活或不存在"}` / 403 `{Code:403,"当前用户无权访问该租户上下文"}`（source-generated STJ）。`TenantBoundaryMiddleware`/`UseTenantBoundary` 归档至 `99_RecycleBin/issue-vnext-permission-kernel-b3-admission-frame/`（README + 源码/测试快照）。`ContextRequirementMiddleware` 帧优先，ambient `ICurrentTenant`/`ICurrentUser`/`ITenantContext` 仅服务无帧非 HTTP capability fixture（`CAPABILITY_CONTEXT_REQUIRED`/`UNAUTHORIZED`）。守卫 `AdmissionDecisionPointArchitectureTests` ADM01–ADM06；`TenantIdentityArchitectureTests` TI_C01s 仍由解析器两个 `TenantId.From` 出口满足（provider claim 为第三出口，终端名 `Value`）。
- **B3-5 回归暴露并修复的准入缺口（provider 主体绑定）**：B3-4 初版对 provider 主体取空绑定，API-key 主体因此可进入任意租户上下文（Helpdesk 真实 HTTP 回归暴露：错误从准入 403 变为下游能力授权 403）。修复：provider 主体绑定取认证处理器断言的 `tenantid` claim（与退役中间件比较的 `currentUser.TenantId` 同源），租户上下文要求非空匹配；新增 3 条解析器回归（claim 匹配准入 / 失配拒绝 / 无 claim 拒绝）。超管豁免边界与退役中间件 `currentUser.IsSuperAdmin` 直接放行语义一致。
- **真实 HTTP 证据（B3 gate，SaaSHelpdesk 双租户全量，长驻 PG16）**：匿名 → 401；无权 → 403；跨租户 → 403（帧拒绝消息）；租户无关端点（`/health` 无租户）放行；租户管理员非超管且不能到达 Global 授权（`Tenant_admin_cannot_reach_global_scope_grants`、Agent 创建复合权限用例）；宿主管理员跨租户操作目录库行。**诚实边界**：伪造 `is_super_admin` claim 的拒绝是单元级证据（`ExecutionFrameResolverTests`：claim=true+目录=false 判非超管，claim=false+目录=true 判超管），真实 OpenIddict 签发链不提供伪造 claim 入口，故无真实 HTTP 伪造证据；存储不可用 fail-closed 沿用既有内核语义，B3 未新增真实 HTTP 故障注入证据。
- **B3-5 回归暴露并修复的管理面/夹具缺口（非内核缺陷）**：`PermissionGrantAppService.FindHostUserAsync` 宿主上下文用户存在性校验从租户过滤的 `GetAsync` 改为 `FindIdentityRecordAsync`（生成租户过滤 `currentTenant.Id != null && ...` 在宿主上下文隐藏全部用户，`POST /api/permission-grants/user/{id}` 对目录真实用户误报 400「用户不存在」；单测 `GrantToUserAsync_InHostContext_RejectsUnknownUserBeforeManager` 同步改用目录记录契约）。ERP 补 `DropPermissionsMirrorTable` 迁移（B2-4 退役镜像表后 `ErpManagementDbContext` 快照漂移，`MigrateAsync` 触发 `PendingModelChangesWarning` 使 ERP 夹具启动失败）。契约变更后的验收测试对齐：租户管理员 `IsSuperAdmin=false`、跨租户头改判 403、Setting/Feature 租户管理员改经正式 HTTP 授权链（超管宿主上下文授予 Tenant scope）取得 `SettingManagement.Manage`/`FeatureManagement.Read`；`PermissionCacheConsistency` 注入故障仓库改为宿主启动完成后再武装（启动播种 `ErpDataSeeder.ReconcileRoleGrantsAsync` 会先经真实读路径）。
- **B3 回归（串行，SDK 10.0.114，长驻 PG16 + RabbitMQ）**：解决方案构建 0 错误；Application **367/367**、SaaSHelpdesk **328/328**、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **313/313**、DynamicApi **179/179**、Capability **189/189**、IntegrationTests **101/101**（ERP 夹具，`xUnit.MaxParallelThreads=1`；排除 HealthConnectivity——本环境未提供其专属 PG/Redis 连接）、ErpManagement **10/10**、AssetManagement **29/29**、TicketHttpProjection **7/7**（含原生门禁真实 publish/link/run linux-x64，证据 JSON 于本次回归重写、负控非零退出且无 sentinel）。诚实边界：IntegrationTests 并行类夹具曾造成大批瞬时失败（资源打满，非产品缺陷），统计只在串行配置下有效；NativeAOT 声明仍只覆盖 Ticket 门禁实际执行的场景与 RID。

## 2026-12-02 — vNext 权限内核 B2：目录库授权存储 + 目录 + 性能基线（已随 `597bc42e` 提交）

- **B2-1/2 目录与授予校验**：`PermissionCatalog` + `PermissionAssignableScopes` 落 `CrestCreates.Authorization`；`PermissionGrantManager.ValidateDefinition` 在授予写入前校验目录存在（`NotDefined`）、范围可授予（`ScopeNotAssignable`）与到期合法（UTC 未来，`InvalidExpiry`），撤销故意跳过目录校验（定义下架后仍可清理）。`PermissionGrant.ExpiresAt` 落库，`PermissionGrantStore` 读侧 `IsActive` 过滤到期行；`PermissionGrantScopeMatcher` 保持 Global 任意租户匹配、Tenant 精确 `TenantId` 匹配。新增 `IPermissionGrantPurgeService`（`PermissionGrantPurgeService`）与 `IPermissionGrantAuditSink`（默认内部 `NullPermissionGrantAuditSink` TryAddSingleton；Audit Logging 实体 sink 不在 B2 范围）。目录列表 HTTP 面 `PermissionCatalogAppService` + `PermissionCatalogHttpProjectionAnchor`（`CrestCreates.Web.PlatformManagement`，样例经 `AddCrestPlatformManagementHttp()` 装配）。
- **B2-3 评估缓存与撤销失效**：`PermissionEvaluationCache` 进程内 `ConcurrentDictionary`，写入带 epoch 防护（失效前并发在途结果不得复活），`InvalidateAll` 整体失效；授予/撤销本地写入后立即失效，审计投递不阻断失效；条目寿命 = min(now + 30s, 最近贡献授予到期)，「到期后缓存不越期」有回归。键 = `tenant|subject|identity|sorted-roles`（provider 主体 `|provider|sorted-keys`）；角色名解析在缓存外。边界：单实例语义，跨实例失效延迟不在 B2 承诺。
- **B2-4 镜像/同步退役**：`Permissions` 镜像模型（`Permission`/`IPermissionRepository`/`PermissionRepository`/DbSet 映射）、同步链（`PermissionSyncService`/`HostedService`/`Options`/`ServiceCollectionExtensions`、`IPermissionSyncService`、`EntityPermissionsManifest`）、`ScanEntityPermissions` BuildTask 与 props/targets 接线及对应测试归档至 `99_RecycleBin/issue-vnext-permission-kernel-b2-mirror-retirement/`。无数据迁移；`Permissions` 表可残留为历史痕迹，活动代码不得再读写。
- **B2-5 provisioning 迁入目录库**：`HelpdeskTenantPermissionSeeder`/`HelpdeskTenantPermissionUpgrade`（每租户库授权播种/升级）归档至 `99_RecycleBin/issue-vnext-permission-kernel-b2-provisioning/`；替代为 `HelpdeskPermissionDirectory`（宿主目录上下文）、`HelpdeskPermissionSeeder`/`HelpdeskPermissionDefaults`（目录 provisioning，保留 S5 provenance 语义）、`HelpdeskTenantPortalGrantContributor`（租户创建写宿主目录）、`HelpdeskDirectoryPermissionBackfill`（启动回填，按租户隔离失败）。B2-5 回归暴露并修复迁移基线缺陷：`ILegacyDatabaseMigrationBaseline` 原实现 4 迁移只盖 2 戳导致 PostgreSQL 42701（`DatabaseTargetKey` 重复列），改为逐迁移盖戳（初始完整性只校验 `InitialCreate`，旧库 `Permissions` 表存在性决定 `RemoveLegacy`）。每租户库身份/授权 schema 删除与宿主切换按裁定归 B4。
- **性能基线（spec §11）**：kernel JIT 门禁 `PermissionKernelPerformanceBaselineTests`（Category=Performance）——缓存命中 mean 9.8 µs/次（预算 250 µs，断言目录零读）、冷评估 mean 21.5 µs/次（预算 2 ms，断言目录读 = 2×迭代）、撤销后下一检查 mean 23.6 µs / p99 35.2 µs（预算 5 ms，200 循环，撤销后必须 false）。真实 PG 目录门禁 `PermissionKernelDirectoryLatencyTests`（SaaSHelpdesk，需 `CREST_HELPDESK_TEST_PG_CONNECTION`）——冷评估 mean 508.2 µs / p99 1075.0 µs（预算 20 ms）。均为 JIT 宿主，不构成 AOT 性能声明。
- **B2 回归（串行，SDK 10.0.114，长驻 PG16 5497）**：解决方案构建 0 错误（8 个预存 IL2026 在未修改的 `SettingValueTypeConverter.cs`）；Application **348/348**、SaaSHelpdesk **327/327**、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **307/307**、DynamicApi **179/179**、Capability **190/190**、TicketHttpProjection **7/7**、AssetManagement **29/29**、ErpManagement **10/10**。gate 覆盖：撤销 → `PermissionRevocationSymmetryTests` + 性能撤销事实；缓存失效/到期（含不越期）/目录拒绝/fail-closed → `PermissionGrantManagerTests`；清理 → `PermissionGrantPurgeServiceTests`；目录定义 → `PermissionCatalogTests`。实施细节见 spec §16。B1+B2 均本地完成、未提交。

## 2026-11-30 / 2026-12-01 — SaaSHelpdesk 独立宿主权限与配置收口（本地完成）

- **业务权限**：Helpdesk 全部正式 ExplicitHost 动作统一使用强类型权限常量并进入 Permission Management 目录；客户启停、分类移动/排序、知识库发布、坐席停用等写动作改用品义正确的写权限，并在服务层保留同一门禁。`Administrators` 默认授权为 host 租户 Tenant scope；门户授权使用独立 `AuthenticationProviderRole` provider，API Key 不读取身份 User/Role 授权，普通身份角色即使与最终 provider key 同名也不能继承门户权限。Permission Management 新增认证 provider 角色的正式授予、撤销和读取 HTTP 动作，租户 scoped provider 授权不再错误查找普通身份角色；`/me` 按当前 principal 的 roles 与 `cc:auth_provider` claim 计算有效权限，`/effective/{userId}` 明确拒绝 provider subject。门户撤权回归通过该入口执行。坐席创建不能越权授予角色，API Key 角色不得分配给普通坐席。创建工单强制客户存在、活跃且租户匹配，门户请求体 CustomerId 不能覆盖身份。
- **持久授权与升级**：host 默认权限以 SettingValue 标记只播种一次；安装状态 seeder 在宿主身份 seeder 前记录真实基线（已有用户 = Existing，空库 = Fresh），不依赖从未写入的 `Host.V1` 标记。Existing 安装没有持久化的“从未授予/已撤销”区分，因此 V2 升级不恢复任何管理员基线授权，只保留既有授权并补门户 provider 授权；Fresh 安装获得全部默认权限。权限授予与完成标记处于同一事务，PostgreSQL advisory transaction lock 串行化同数据库并发播种，外层宿主事务存在时复用该事务。门户授权改用每数据库唯一的 `PortalStateKey`，授权存在性查询按实际 provider type 判定，普通 Role 授权不会冒充 provider 授权或提前写入完成标记；host 与每租户独立数据库播种共用同一标记语义，首次租户初始化不会恢复已撤销的全局门户授权。租户初始化贡献者在进入租户上下文后解析 DbContext；启动时 `HelpdeskTenantPermissionUpgrade` 独立回填已标记 `Initialized` 的活跃租户数据库，不重新执行正常初始化，重复运行为幂等 no-op；重新启用已初始化租户时先补门户授权再激活。单租户缺连接或数据库不可达按租户隔离失败，返回结构化失败汇总并继续其他租户，日志不输出连接串或 provider 异常正文。
- **租户数据库边界**：SaaSHelpdesk 租户上下文缺少独立数据库连接，或受管 PostgreSQL endpoint/schema 与默认宿主目标一致时 fail-closed（宿主租户本身除外），不再回退默认库。目标键取 PostgreSQL `pg_control_system().system_identifier` + database + 显式 schema，不信任文本 Host 别名；SearchPath 必须恰好一个 schema，缺省 `public`、多 schema 与 `$user` 均拒绝，空连接不参与活跃目标冲突判断。启动目标校验先于租户权限回填；正式租户仓储在 Insert/Update 同一写入中维护 shadow `DatabaseTargetKey`，宿主目录唯一索引在数据库层原子拒绝重复占用，停用租户即使移除连接也保留原目标预约。请求连接打开前由 EF interceptor 复核宿主目录预约与权威租户连接串，并在打开前把连接目标的 database+schema 与预约键做结构绑定（改连接串未重新预约即被拒）；打开后在同一真实会话上用 `pg_control_system().system_identifier + current_database() + current_schema()` 再比对，同步与异步开连接路径同受约束，租户 schema 迁移与权限升级期间由 `ITenantMigrationTargetGuard` lease 持有同一目标锁；宿主目录连接在租户帧内仍按宿主目标放行，租户连接不依赖 Npgsql 打开后已移除的密码。该守卫不替代共享库行级 TenantId 隔离，也不承诺跨宿主目录的分布式协调。
- **数据库升级主链**：新增 `InitialCreate` 与增量 `AddTenantDatabaseTargetKey` 正式迁移；旧宿主库只有在完整旧结构且无迁移历史时才基线认可 `InitialCreate`，当前模型无历史则同时认可两个迁移，部分建库不会被误标已迁移。空租户库由正式 `EfCoreTenantSchemaMigrator` 建表后再播种；增量迁移后回填受管目标键，重复目标在保存前报出租户身份并 fail-closed。宿主与租户迁移器共用可选 `ILegacyDatabaseMigrationBaseline` 端口，示例不另起迁移执行面。
- **宿主配置**：`HelpdeskHostOptionsValidator` 在最终配置装配后、迁移/seeder 前 fail-closed 校验连接串、种子身份、Identity、OpenIddict 与日志配置；错误只输出配置键，不输出连接串、密码或证书路径。种子租户/角色/用户名限制 64 字符、邮箱限制 256 字符，与数据库列一致；Issuer 必须配置并通过绝对 HTTPS URI 校验。手写 key-aware 标量解析避免配置绑定器回显非法值；复用正式密码策略并拒绝保留种子角色和首尾空白密码。文件日志路径、Seq/SQL Server 连接和证书仅在对应功能启用时要求；开发临时密钥仅允许 Development。OpenIddict 预检读取最终 `IOptionsMonitor`，Identity 运行时选项单独校验，不再构造缺省 HostOptions 误报其他配置缺失。
- **设置与登录**：Setting Management 的 SettingDefinition 增加可选整数 Minimum/Maximum（保留原构造/AddDefinition 签名），SettingManager 在 culture-aware 类型转换后、持久化前执行业务范围校验；Helpdesk 自动关闭天数与 SLA 时限允许 `0` 表示禁用，附件大小仍至少为 1 MB，定义 DTO 同步暴露边界。`SaaSHelpdesk.AutoCloseTicketsDays` 目前只有定义与范围校验，示例内没有运行时消费者（未接调度作业），不得按已交付的自动关闭能力宣传；`SaaSHelpdesk.DefaultSLAResponseHours` 已由工单指派链消费。登录锁定阈值与时长改用 IdentityAuthenticationOptions，知识库未发布文章不能经浏览计数入口读取或变更。坐席创建复用正式 `IUserAppService.CreateAsync`，因此 `UsersManage`、用户创建 Feature、密码策略、唯一性与安全日志均不能被示例旁路；角色分配仍显式要求 `UsersManage` 并拒绝保留门户角色。
- **真实编排修复**：`EfCoreTenantInitializationStore` 的状态迁移裸 SQL 原使用未加引号的 PostgreSQL 标识符，会被折成小写并查找失败；正式 store 的五处迁移 SQL 已统一为带引号的框架表名/列名，由 SaaSHelpdesk 双租户 HTTP 回归覆盖。
- **复审修复**：租户仓储目录查询改用 `ExecutionContext.SuppressFlow` + 独立 scope 读取宿主目录，避免继承调用方租户帧或 UoW 连接；目录读取的有效取消令牌由正式 `ICurrentUnitOfWorkExecutionTokenAccessor`（Data.EFCore 实现，MultiTenancy.Abstract 定义端口）与调用方令牌组合，隔离宿主读仍保留 deadline 取消，不回退反射或服务定位器；Permission Management 的 User/Role/provider-role 授予读取统一限制为 Global 与当前租户（宿主上下文按既有策略读取全部存储授予，属治理面视图，不改变写入/评估的租户过滤）；`/me` 把空白 `cc:auth_provider` 归一化为 null 走身份权限路径；Agent 创建与停用都声明并复用 `Users.Manage` 复合门禁，停用改走正式 `IUserAppService.SetActiveAsync`，因此超管保护、租户可操作性与身份审计不能被示例旁路；迁移基线补验全部 EF 必需唯一索引（按 `indnkeyatts` 忽略 INCLUDE 列、表达式索引按必需名拒绝、无关表达式索引不阻断），只查询模型要求的索引名；分类创建/移动通过正式仓储过滤钩子沿完整祖先链拒绝缺失、软删除或成环的父节点，避免产生孤立关系；`Ticket`  assignment 在无活跃 SLA 策略时消费正式 Setting Management 的 `SaaSHelpdesk.DefaultSLAResponseHours`，默认值只来自 SettingDefinition（代码不再重复硬编码），值为 `0` 表示禁用回退到期时间；设置项名收敛为 `HelpdeskSettingNames` 常量供定义方与消费方共用。各项均补聚焦回归。
- **第二轮复审修复（2026-12-01）**：门户 provider 授权从 Global 改为按租户 Tenant scope，`PortalStateKey` 升为 `Helpdesk.PermissionDefaults.Portal.V2` 并在升级时移除遗留 Global provider 行，租户管理员可撤销本租户门户授权、已签发 API Key 下一次请求即 403（真实双租户 HTTP 回归）；宿主种子公共口令改为 `SeedIdentity:Password` 空值 + Development 专用值，非 Development 环境出现公共 bootstrap 口令即按配置键拒绝启动且错误不泄露口令；目标回填把宿主默认连接纳入同一 advisory 事务锁内的冲突声明，先校验后提交，冲突消息点名宿主库且不保存任何预约；新增框架端口 `ITenantMigrationTargetGuard`（`CrestCreates.Data.EFCore/MultiTenancy`），`EfCoreTenantSchemaMigrator` 与示例 `HelpdeskTenantPermissionUpgrade` 在 baseline/migrate/授权升级前后取放 lease，示例实现持有宿主目录事务与目标锁；EF 连接拦截器补齐同步 `ConnectionOpening/ConnectionOpened` 与异步两路，开前做「连接串 database+schema 与预约键」的结构绑定（改连接串未重新预约在打开前即被拒），开后在真实会话上取 `pg_control_system().system_identifier + current_database() + current_schema()` 与预约键比对，堵住宿主/集群换绑；开连接前解析出的预约键按连接实例传递给开后校验，每次开连接只读一次宿主目录；日志选项在 sink 构造前统一校验「显式启用即必需配置」，缺失 `Seq:ServerUrl` / `SqlServer:ConnectionString` / 表名改为按配置键 fail-closed，不再静默跳过已启用的 sink，`LogLevel.None` 同样按键拒绝；OpenIddict 最终传输安全开关经 `ValidateOnStart` 限定仅 Development 可禁用；`IPasswordPolicyValidator` 改为 singleton 注册以匹配其无状态选项依赖并满足启动期解析；`EfCoreRepository` 默认过滤后保留原查询构建器的链节点身份，权限/租户过滤不再丢失贡献链；删除框架内无人消费的 `JwtOptions` 绑定（类型归档 `99_RecycleBin/issue-helpdesk-review-20261201/jwt-dead-contract/`）并移除 SaaSHelpdesk / ErpManagement appsettings 里看似凭据的 `Jwt` 节，正式认证链唯一真相来源仍是 OpenIddict。
- **vNext 权限内核裁定（2026-12-02，已批准；修订 2 同日：破坏性变更获授权）**：连续三轮「修复→复审」实证同一缺陷类在相邻站点反复出现（空上下文分支、登录链 OrdinalIgnoreCase、V2 标志跳过清理），判定为不变量级债务而非站点缺陷——用户裁定「权限管理是框架基础，设计有问题则修补无济于事」正确。裁定落 `docs/superpowers/specs/2026-12-02-vnext-permission-kernel-design.md`，三条不变量：①**授权真相只在宿主目录库**（租户库只放业务数据；跨库授权写从设计上消灭而非路由；角色授予键改 RoleId，撤销语义单实例下一请求生效、跨实例为声明边界）；②**身份全部类型化**（`TenantId/SubjectId/RoleId/ProviderRoleKey` 构造即归一，字符串只在 wire 解析入口与已归一持久列）；③**准入在边界一次解析**（单一准入中间件产出不可变 ExecutionFrame，五层决策折叠为一层；ambient `ICurrentTenant` 保留为重做期回填，收敛属后续去 ambient 裁定）。**修订 2（用户同日裁定框架未投产、允许破坏性变更）**：交付由 strangler 并行建造改为**原位直接重做**——端口直接重签名为类型化键，旧内核与每租户库授权播种/升级直接删除归档，hoist 数据迁移整节删除（无生产数据），无兼容 shim/无双轨；历史 GUID 拼写兼容类测试退役（类型化身份在解析入口 parse-or-reject）。修订 2026-12-01 裁定二「授权存储经目录路由」条款（权限域不再路由，S4 权限部分被取代；D2 与本裁定解耦为通用升级能力）。切片 B0–B5：B1 类型内核+端口重签名先行，B2 目录存储/B3 准入帧并行，B4 单切片完成替换+归档，B5 全量回归。守卫三件随切片落地：租户库无授权存储、内核边界无字符串身份、准入决策点唯一。AGENTS「授权单一真相」条文随 B4 落地改写。**重设计（修订 3，同日）**：权限元数据全链核对确认五层结构（定义/编译期描述符/授权行/`Permissions` 镜像/派生+provenance），只有授权行是真相；实锤新增根因——定义层无消费者（授予不校验权限名）、`Permissions` 表/`PermissionSyncService`/`EntityPermissionsManifest` 未接线、评估 OrdinalIgnoreCase 与存储精确 trimmed 分叉、`is_super_admin` 由 Checker 直读 claim 且 `TenantBootstrapper` 给租户管理员置超管、平台权限无 grant 播种且 `BootstrapBasicPermissions` 为死选项。不变量扩为五条：④**权限目录单一真相**（`PermissionCatalog` = providers + 生成贡献，启动冻结；授予名不在目录即 `PERMISSION_NOT_DEFINED` 拒绝；`Permissions` 表/同步服务/manifest 镜像与 `PermissionDefinition.Properties/IsEnabledByDefault` 死元数据退役归档）；⑤**系统身份与播种契约**（超管只能是宿主目录库身份事实，租户引导永不产生超管；系统/平台权限只作定义不播种 grant；S5 provenance 语义保留但存储迁目录库，每租户库授权播种退役；租户管理员降为普通主体 + 目录校验默认授予）。`PermissionName` 纳入类型化（Ordinal 单一大小写语义，GUID 拼写候选集删除）。守卫扩为五件（新增内核无 OrdinalIgnoreCase 比较、授予名必须在目录）。切片内容相应调整：B2 增目录/校验/镜像退役，B4 增租户库身份 schema 删除与租户管理员非超管切换。**资源级授权细化（修订 4，同日）**：确认现有 ACL 仅为动作级 RBAC + 用户直授（F7：无资源实例、属性条件、显式拒绝；仓储租户过滤是数据范围不是授权）。不变量扩为六条——⑥**授权模型三层**：L1 动作级准入不变；L2 实例级 `IResourceAuthorizationService` + `ResourceAuthorizationDefinition` 数据范围模式（Tenant 默认/Owner/Acl/Policy），资源类型启动冻结；L3 ABAC 为代码注册 `IResourceAuthorizationPolicy`（按 ResourceType×PermissionName 冻结、无 DSL/反射，异常 fail-closed `POLICY_ERROR`）。Deny 优先：显式 User Deny > 策略 Deny > User/角色 Allow ∪ 策略 Allow ∪ Tenant 回退 > 默认拒绝；宿主超管旁路留痕。`ResourceAclEntry`（目录库、typed 键、Effect=Allow/Deny、行级 Tenant 作用域）为实例授权真相；资源删除经 `DeleteForResourceAsync` 清理（无跨库 FK）；用户独立权限 = 动作级 User 授予（加性，v1 无动作级 Deny）+ 实例级 User ACL Allow/Deny。动作级 Deny、运行时规则 DSL/外部 PDP、分组/组织继承 ACL 不在 v1。守卫扩为七件（新增：资源决策唯一入口、资源类型/策略注册冻结且编译期闭合）。新增 R1–R3 轨道：R1 契约+默认 RBAC 评估器+Tenant/Owner 模式（B3 后可并行 B4/B5）、R2 ACL 存储+管理面+Acl 模式、R3 ABAC 策略/属性端口+Policy 模式+原生覆盖声明；`ResourceTypeRef` 在 B1 一次定型，R 轨道不阻塞内核收口。**内核完备性补强（修订 5，同日）**：八项契约并入——①权限定义 `AssignableScopes`（HostOnly/Tenant/Both，平台/系统权限仅宿主可授）；②非人类主体与系统执行（`SubjectRef` = User/Role/ProviderRole；后台作业用显式 SystemSubject 帧、禁超管、审计 actor=system）；③授权实体删除清理端口（`PurgeSubject/Role/Tenant`，软删除不认证，同名重建不继承旧授权）；④`ResourceId` 只由资源类型 canonicalizer 产出；⑤grant nullable `ExpiresAt`（帧解析过滤，缓存有效期受最近到期约束）；⑥授权变更/拒绝/bypass 审计事件接 Audit Logging；⑦声明侧目录闭合（描述符权限名启动校验、重复定义失败、命名语法、名称不可重命名）；⑧授权存储故障 fail-closed（拒绝/503 + readiness）。守卫扩为八件（新增可授予范围与声明侧闭合），R2 增 `AuthorizeManyAsync`。B1 起步范围：类型化身份内核、端口重签名、字符串身份/比较语义守卫与语料改写。
- **B1 类型化身份内核落地（2026-12-02，已随 `597bc42e` 提交）**：按修订 5 §13/§15 执行。身份类型落 `src/Framework/Ddd/CrestCreates.Domain.Shared/Permissions/`（`SubjectRef`/`SubjectId`/`RoleId`（Guid-only Parse，角色名结构性拒绝）/`TenantId`/`ProviderRoleKey`/`ResourceTypeRef`/`ResourceId`/`IdentityCanonicalizer`；`PermissionName` 留 `Core.Abstractions.Identity`；Domain 契约可消费是落位理由）。端口重签名（`IPermissionChecker`/`IPermissionGrantManager`/`IPermissionGrantStore`/`IPermissionGrantRepository`/`PermissionGrantInfo`）：无字符串身份参数；`GetEffectivePermissionsAsync` 双 overload（`RoleId` 集合 vs `ProviderRoleKey` 集合，provider 路径只读 provider-role 授予）；角色名唯一入口 `IPermissionRoleResolver`（`RoleRepositoryPermissionRoleResolver` 宿主上下文返回 null → 名称型授予 fail-closed）；`PermissionChecker` 超管 claim 旁路保留至 B3。canonical-only 读语义：EF 查询后按 Ordinal 复核（DB collation 可过匹配），非 canonical 历史 GUID 拼写对授权不可见。新增守卫 `tests/Boundary/.../PermissionIdentityArchitectureTests`（两件：端口无字符串身份参数、内核源码无身份类 OrdinalIgnoreCase 比较；含变更敏感性控制证明判别力，覆盖下限 40 文件 + 8 预期文件点名）。归档至 `99_RecycleBin/issue-20261202-vnext-permission-kernel-b1/`：`IPermissionStore`/`InMemoryPermissionStore`（tracked-but-CompileRemove、零消费者、字符串键 OrdinalIgnoreCase 语义）；`TenantIdentityArchitectureTests.TI_C01g` 重指向 Infrastructure `Logging/**` 的 live Compile Remove 夹具。回归暴露并修复的夹具缺口（均属 S3/S6 语义对齐，非内核缺陷）：SaaSHelpdesk `AuthorizationStartupTests` 最小宿主补 `IRoleRepository` 叶子 mock；IntegrationTests 读者用户以租户 GUID 建立请求上下文（S3 租户边界在权限检查前拒绝空上下文租户绑定用户）；OpenIddict 会话夹具改 Development 环境 + 平台开关 `OpenIddict:EnableDevelopmentHttpTransport`（替代直接 `DisableTransportSecurityRequirement()`，后者被 S6 最终值守卫拒绝）并 `RemoveAll<IIdentitySecurityLogWriter>`（Development 的 ValidateOnBuild 暴露重复注册）；Asset 宿主 `AssetPermissionRoleResolver` 注册移到 `AddCrestAuthorization()` 之前（TryAdd 默认实现先注册则 ValidateOnBuild 因缺 `IRoleRepository` 失败）；OrmProviders `IdentityHostManagementEfCombinationTests` Moq 匹配器迁 `PermissionName`。证据（串行，SDK ~/.dotnet 10.0.114，隔离 PG16 `cc-s1-pg` 127.0.0.1:5497 + 新建隔离 broker `cc-s1-rabbitmq` 127.0.0.1:5672，全解决方案构建 0 警告 0 错误）：Boundary **303/303**（含 PG 环境注入）、SaaSHelpdesk **328/328**、Application **312/312**、IntegrationTests **101/101**（排除 `HealthConnectivityIntegrationTests`：需 PG17+Redis，环境未提供）、OrmProviders **411/411**、Capability **190/190**、Agent Memory.Tools E2E **1/1**、MCP E2E **28/28**、Asset E2E **148/148 + 2 跳过**（live-eval opt-in）。边界：本轮只跑上述切片相关套件，未全解决方案全量复跑；B2–B5 未开始；非 canonical 演写不可见属设计语义；窗口内草稿 `ExpiresAt` 延后 B2；守卫为有限模式文本扫描（含敏感性控制），不是通用安全分析器。
- **B1 审查修复（2026-12-02，已随 `597bc42e` 提交）**：独立复审 2×P1 + 5×P2 + 2×P3 全部落地。P1-1 评估/撤销不一致 → 共享 `PermissionGrantCanonicality.IsCanonical` 可见性判定，EF 与样例内存仓储的评估、列举、撤销一致只认可经规范解析器往返的存储行。P1-2 租户失配可写入 → `TenantPermissionScopeValidator` 重写为绑定租户决定一切 Tenant 作用域写入（超管亦然），宿主上下文保留跨租户/超管越权；实体构造防火墙拒绝空 `TenantId` 的 Tenant 行。P2 大小写语义 → claims 双源角色名 Ordinal 去重、解析器 Ordinal 复核、管理面先准入后角色解析（停用角色可管理/撤销，评估仍 active-only）；P2/P3 类型防火墙 → `SubjectRef` 工厂空值即抛、`ProviderRoleKey.IsEmpty`、`PermissionGrant` 构造域校验、`ResourceId.FromCanonical` 唯一入口。P2 守卫盲区（#88）→ `TenantId.From(value)` 工厂参数槽与 `TenantId(value)` 构造槽注册为敏感端口；`TenantBoundaryMiddleware` 两侧 `TenantId.From(...)` 比较被双槽观测（TI_C01s）；合成（TI_N12 工厂/构造/比较三路注入）与真实源码变异（TI_M11 比较侧换名）双向证明判别力，干净对照零违规。P3 文档 → AGENTS「授权单一真相」条文改写到 B1 事实（`PermissionGrantNormalizer` 不再是现行真相；本文件保留其 S3 历史记录不改写）。回归（串行，SDK 10.0.114，隔离 PG16 `cc-s1-pg` + `cc-s1-rabbitmq`；修复后 Boundary 由 303→**306/306**，Application 由 312→**321/321**）：解决方案构建 0 错误；SaaSHelpdesk **328/328**、IntegrationTests **101/101**（含 ERP 夹具；首跑 91 红为 ERP 环境变量缺失的夹具构造期快速失败，补 `CREST_ERP_TEST_*` 后全绿）、OrmProviders **411/411**、Capability **190/190**、Agent Memory.Tools E2E **1/1**、MCP E2E **28/28**、Asset E2E **148/148 + 2 跳过**（live-eval opt-in）、Ticket 原生门禁 **6/6**（真实 publish/link/run linux-x64，3m23s，证据 JSON passed）、ErpManagement.Tests **10/10**。边界：`HealthConnectivityIntegrationTests` 仍排除（需 PG17+Redis）；B2–B5 未开始；守卫扩槽仍是有限模式守卫，不是通用数据流分析器；未提交、未合并。
- **第三轮审查与架构裁定（2026-12-01）**：review-only 复审给出 P1×6（连接校验失败后连接仍可用、租户目标改绑越过迁移租约、空租户上下文授权与数据访问分叉、跨库门户撤权假成功、旧种子口令哈希存活、Ticket 门禁回归）与 P2 簇。归因为五个框架级缺口：每租户一库不是平台能力（预约目录/目标键/拦截器全部样例本地）、租户上下文无单一权威绑定（中间件/权限/DbContext 各自 fail-open）、播种无 reconciliation 契约、启动校验无统一管线、fixture 组合与正式链分叉。裁定草案获用户批准（「认可，按你的做」），落 `docs/superpowers/specs/2026-12-01-tenant-database-target-platform-capability-design.md`：裁定一目标目录/租约/受验证连接升格平台能力（修订「预约规则留在消费方」现行条文，S1/S2 落地时同步改 AGENTS）、裁定二能力上下文契约 + 删 PermissionChecker token 回退、裁定三播种 provenance、裁定四启动管线；切片 S0–S6，S1 是 S2/S4 前置，S3/S5/S6 可并行。其余 P1/P2 本轮未修，按切片推进；pinned-scope 原生阻断仍独立跟进（任务 #55）。
- **S0 fixture 回归正式链（2026-12-01，已执行）**：审查实跑修复前树 Ticket 门禁 **3/6**——`TicketAppService` 新增 `ISettingProvider` 后 fixture 手注册组合缺依赖，JIT 在 DI 验证失败、原生 create 400 `PIPELINE_ERROR`，此前「Ticket 6/6」声明在该树不再成立。修复：`TicketFixtureComposition` 消费正式 `AddSettingManagement()` + `AddSettingDefinitionProvider<HelpdeskSettingDefinitionProvider>()`（与真实宿主 Program 同链），仅替换 `MemorySettingRepository`/`FixtureUserRepository` 持久化叶子与宿主上下文/值保护 seam，正式注册保持完整供 JIT `ValidateOnBuild` 全链校验。**复跑 6/6**（含 NativeAOT publish/link/run，linux-x64，~/.dotnet 10.0.114，3m23s，exit 0）。证据边界：原生矩阵仍为内存持久化 + fixture seam；无活跃 SLA 策略的 Setting 默认回退断言在 JIT SaaSHelpdesk 回归（TicketApiTests/TicketWireBaselineTests），不由原生矩阵计账；不外推真实认证/租户/EF/其他 RID。
- **S1 平台目标目录/租约/受验证连接（2026-12-01，本地完成）**：裁定一落地。协议核心独立项目 `src/Persistence/CrestCreates.Data.TenantTarget`（EF-free，只消费关系原语；CapabilityMap §3 准入 + 双 slnx 登记）：`ITenantDatabaseTargetDirectory`（`ReserveAsync` 唯一变更入口、共享方言目录锁、冲突拒绝、停用 sticky）、`ITenantDatabaseDialect`（结构键/受管键/目录锁/会话身份，`current_schema()` 取原值不得二次归一）、`ITenantDatabaseDirectoryContextFactory`、`TenantDatabaseTargetGuard`（单目录连接承载事务+锁+读，try 边界先于取锁，失败路径全释放，租约释放顺序事务→目录连接→自有目标连接）、`TenantDatabaseConnectionProtocol`（开前结构绑定 database|schema、开后失配/异常/取消先 Close 再抛、重开重验）。Data.EFCore 单向引用并供薄转发适配器 `EfCoreTenantMigrationTargetGuard`（`ITenantMigrationTargetGuard` DbContext 入口）与 `TenantDatabaseConnectionInterceptor`（EF 拦截器四路转发）；`ITenantMigrationTargetGuard` 端口形状不变。**架构裁定**：首版落 Data.EFCore 内导致原生门禁把 EF Core 反射/动态路径（IL2026/IL3050、migrations）拉进编译图、ilc 失败；按原语边界拆独立 EF-free 项目后通过——EF Core 无原生执行证据，协议核心必须可独立进原生图。证据（~/.dotnet 10.0.114 + 本轮专用隔离 PG16 `cc-s1-pg` 127.0.0.1:5497，串行）：JIT 协议套件 **17/17**（OrmProviders.Tests/TenantTargetProtocolTests，Sqlite + scripted dialect）；原生门禁 `CrestCreates.Data.TenantTarget.AotFixture.Tests` **1/1** 真实 publish/link/run（linux-x64）：7 sentinel（LEASE/INTERCEPTOR/CLOSE_ON_FAILURE/REBIND_MUTEX/QUOTED_SCHEMA/PREOPEN_BINDING/NATIVE_OK）+ no-close/second-connection 两负控 exit 1 带 CAUGHT 无总 sentinel + 未知控制名 setup 前 exit 2 + publish 无 IL2026/IL3050。门禁脚本修正：每场景独立 schema（sticky 预约下共享 schema 会触发冲突拒绝，属协议正确行为）。#123 矩阵 §2.1 新行 + §五记录已登记；AGENTS.md「租户数据库目标与执行令牌端口」条文已按裁定修订。边界：仅协议核心原语路径；DbContext/EF 适配器 JIT 覆盖；方言/目录为 fixture 实现，不推导 Helpdesk/ERP 迁移后组合；S2（消费迁移 + 样例归档 + 边界守卫）未开始。
- **S3 能力上下文契约与授权单一真相（2026-12-01，本地完成，并行切片 cc-s3）**：裁定二落地。`CapabilityContextRequirement`（Host/Tenant/Anonymous）与 `CapabilityIdentityRequirement`（None/Authenticated）落 `Metadata.Abstractions.DescriptorCapability`；`AppServiceHttpActionAttribute.Context` 经 HttpProjectionGeneration 投影为 CapabilityDescriptor 契约字段（Unspecified→Host；Tenant 同时派生 Authenticated；Anonymous+权限在生成期拒绝）；`ContextRequirementMiddleware` 在授权前 fail-closed（Tenant 空上下文 `CAPABILITY_CONTEXT_REQUIRED`、Authenticated 匿名 `UNAUTHORIZED`），进入正式 `AddCapabilityPipeline` 与 Ticket fixture 组合。canonical hash profile 升 `capability-contract-hash-v2` / `capability-definition-hash-v3`（ContextRequirement Order 40 / IdentityRequirement Order 41），stable-hash 覆盖策略与 DraftContracts `CapabilityContractSpec` 同批分类（两字段 `AgentDraftUnsupported`：准入契约由源声明+生成器投影，不可草稿编辑；ADP002 门禁）。授权单一真相：`PermissionGrantNormalizer`（GUID 形键归一 lowercase D、非 GUID 保留 trimmed 拼写、`TenantIdsEqual` ordinal）贯穿 PermissionChecker/GrantManager/GrantStore/ScopeValidator/PermissionGrantRepository；PermissionChecker 租户只取 `ICurrentTenant.Id`（删 token claim 回退），`cc:auth_provider` claim 存在时过滤 User provider 授予；MultiTenancyMiddleware 对租户绑定用户空上下文返回 403。证据（主工作区集成后串行）：Application **301/301**、Capability **187/187**、Metadata **480/480**、Web **179/179**、CodeGenerator **435/435 + MSBuild 48/48**。边界：上下文契约只约束能力管线入口，不替代共享库行级隔离；hash 升版使全部能力描述符哈希变化，无检入字面哈希期望受影响。
- **S5 播种 provenance 与凭据策略（2026-12-01，本地完成，并行切片 cc-s5）**：裁定三落地。每授予一条 SettingValue provenance（`Helpdesk.PermissionDefaults.Grant|{providerType}|{providerKey}|{scope}|{tenantId}|{permission}`，`1`=已签发/`0`=运维撤销，Global scope 行、无 schema 迁移）；`ReconcileAdministratorGrantsAsync`/`ReconcilePortalGrantsAsync` 语义：有记录→永不触碰、现存无记录→收养并记 `1`、遗留 Global 门户行→迁移 Tenant scope、曾 provisioning 但缺行→记 `0` 不恢复、零证据→新授予。宿主种子口令 origin 记录（`CrestCreates.DataSeed.HostIdentity.PasswordOrigin|{tenantId}|{userName}`）：轮换仅当 stored==origin 且配置口令不同；无 origin 的旧库只在 `VerifyPassword` 证明匹配时收养，否则不触碰运维改过的口令；错误/日志只点名 `SeedIdentity:Password` 配置键。`CustomerEligibilityChecker`（Domain/Services）统一 staff 与门户创建入口的客户存在/活跃/租户匹配不变量（host 上下文无租户约束，租户入口必须自带上下文）。证据：集成后 SaaSHelpdesk **307/307**、Ticket 原生门禁 **6/6**（真实 publish/link/run，集成 fixture）、ERP **10/10**（共享 HostIdentityDataSeeder 兼容）。边界：provenance 是播种 reconciliation 契约，不是授权评估真相；口令策略不承诺跨宿主目录协调。
- **S6 宿主启动管线与 options 语义（2026-12-01，本地完成，并行切片 cc-s6）**：裁定四落地。`HelpdeskStartupValidationService` 改消费 `IOptionsMonitor<HelpdeskHostOptions>.CurrentValue`（与迁移/seeder 同一 DI IConfiguration，经 PostConfigure 与最终校验），issuer 比对改 `AbsoluteUri` ordinal（保留 fragment 语义）；Program 以 `Configure<IConfiguration>` 绑定最终配置。`IdentityAuthenticationOptions` 改 `AddOptions + Configure<IConfiguration>` + change token + named validator skip。日志：SQL Server sink 改延迟激活——logger 构造期只挂 `DeferredSqlServerSink`（≤10000 事件缓冲、溢出 SelfLog 计数丢弃），真实 sink 与 AutoCreateSqlTable DDL 在 `IHostedLifecycleService.StartedAsync`（全部 StartAsync/ValidateOnStart 之后）构建，异常传播出宿主启动 fail-closed；`AddCrestLogging` 同样绑定最终 DI IConfiguration + change token。OpenIddict 最终值守卫防 PostConfigure 绕过（issuer HTTPS/无 query/fragment；lifetime 正值且 **expiry 可表示为 DateTimeOffset**——修正 int.MaxValue TotalDays 上限仍放过 TimeSpan.MaxValue 溢出的缺陷）；预检解析 AspNetCore options monitor；全部错误点名配置键。证据：Web OpenIddict **42/42**、Infrastructure **34/34**、Logging **25/27**、HelpdeskHostConfigurationTests 计入 SaaSHelpdesk 307。**环境裁定（用户 2026-12-01）：测试环境不使用 MSSQL，统一单一 PostgreSQL**；两条真实 SQL Server DDL 时序负控/正控（`SqlServerSinkDdlTimingTests`，opt-in `CREST_LOGGING_TEST_SQLSERVER_CONNECTION`）保持确定性跳过，**真实 DDL 时序未验证**，激活生命周期语义由 25 条 JIT 用例覆盖。
- **S3/S5/S6 集成与跨切片回归（2026-12-01，主工作区）**：三并行 worktree 文件级集成（各 worktree = 公共基线 + 切片；S1 已改文件保留主工作区版本）。跨切片冲突修复三处：`TicketFixtureComposition` 同时承载 S3 `ContextRequirementMiddleware` 与 S5 客户 DI/eligibility；S3 把 Ticket fixture 改为绑定单一租户后，S5 `MemoryCustomerRepository` 种子客户租户从 `Guid.Empty` 改为 fixture 绑定租户（否则 eligibility 拒绝全部 create）；`CapabilityContractSpec` 补两字段 `AgentDraftUnsupported` 分类（ADP002）。跨切片回归（串行，~/.dotnet 10.0.114 + 单一隔离 PG16 `cc-s1-pg` 127.0.0.1:5497）：Application 301/301、Capability 187/187、Metadata 480/480、Web 179/179、Infrastructure 34/34、Logging 25/27（2 MSSQL 跳过）、OrmProviders 402/402（含 S1 协议 17）、Ticket fixture 6/6（含原生 publish/link/run）、ERP 10/10、SaaSHelpdesk 307/307、Asset E2E 148/150（2 live opt-in 跳过）、CodeGenerator 435/435 + MSBuild 48/48；根解决方案 build 0 error。原生门禁集成树复验全绿（串行，`/tmp/main-native-gates.log`）：TenantTarget **1/1**（29s，7 sentinel + 2 负控 + 未知控制拒绝）、GeneratedCrud **28/28**（1m36s，含负控）、CapabilityEndpoint **13/13**（51s，loopback 断言 + 进程回收）、PostgreSql AotFixture **1/1**（2m39s，`/tmp/main-evidence-suites.log`）；记录入 #123 矩阵 §五。边界门禁 **301/301**（含 TenantIdentity/CapabilityMap 覆盖/证据账本；账本为跨套件门禁，需 Organization **223/223**、DescriptorDraft **132/132**、Runtime.Persistence.PostgreSql **497/497** 先行执行写入 executed tuples；首轮缺 `CREST_RUNTIME_PG_CONNECTION` 致 5 失败属环境遗漏，注入后复跑全绿）。`cc-s6-pg` 已移除，MSSQL 镜像拉取已停止；未启停共享 `crest-test-*` 服务。S2（消费迁移）/S4（授权目标路由）未开始。
- **集成后复审修复（2026-12-01）**：草稿和提议库存共用能力描述符快照，PostgreSQL source-generated codec 保留准入字段且旧文档仍按 Host/None 读入。HTTP 租户准入使用 `ICurrentTenant`，独立非 HTTP 宿主使用其已注册的 `ITenantContext`，租户无关健康端点显式允许无租户上下文的租户主体。EF 授权仓储兼容历史 GUID 拼写，撤销合并处理同一逻辑授权。管理员播种读取旧安装标记，现有安装缺失授予时记录撤销。宿主首次播种按 `SeedIdentity:Password` 要求显式注入并复用身份口令策略。Serilog 统一读取最终 `CrestLoggingOptions`，延迟 sink 在失败或释放后停止缓冲，并记录丢弃指标。租约尽力释放全部资源并保留原始操作异常。实跑原生门禁：TenantTarget **1/1**（7 成功 sentinel、三条独立负控、未知控制拒绝），PostgreSqlRuntime **1/1**（新增能力准入字段和 canonical hash 往返），均限 linux-x64 已执行场景。串行回归：DescriptorDraft 133/133、Capability 190/190、PostgreSql 499/499、OrmProviders 409/409、Application 307/307、Web 182/182、SaaSHelpdesk 324/324、ERP 单元 10/10、Ticket 门禁 6/6、Logging 32/34（2 条真实 SQL Server DDL 时序用例跳过，时序未验证）。
- **复审修复（2026-12-02）**：授权 provider key 按类型归一化（仅 User 折叠 GUID；Role/认证 provider role 保留名称拼写，历史 GUID 拼写兼容只作用于 User）；租户作用域授权的写操作要求目标租户等于当前绑定租户，跨库目标在 S4 前显式拒绝；EF 授权仓储的 SQL 候选过滤与规范化身份判定按 provider 类型一致。门户 reconciliation 删除该 provider 的全部遗留 Global 行（含租户替换或 provenance 已存在时），并新增共存回归。新增 Host 侧旧库公共 bootstrap 口令轮换 seeder（仅当无 origin 且哈希可由公共候选证明时轮换；运维口令不动）。Helpdesk 预检要求生效选项与执行侧 `IConfiguration` 的 `ConnectionStrings:Default`/`SeedIdentity:*` 一致，PostConfigure 分叉 fail-closed；`TenantDatabaseConnectionProtocol` 关闭失败不再覆盖原始验证异常，并补同步/异步回归。日志：文件限额始终绑定、按最终启用标志校验，启用 SQL sink 的连接串按格式前置校验，`ICrestLoggingReadiness` + `UseCrestLoggingReadiness` 在激活完成前对非 `/health` 请求返回 503；能力兼容性规则把准入上下文/身份变更记为 SecuritySensitive，默认失败映射补 `CAPABILITY_CONTEXT_REQUIRED` → 403；`EfCoreTenantSchemaMigrator` 恢复双参数构造；TenantTarget 原生测试父进程跟踪并清理三个 schema。串行证据（同一隔离 PG16 + SDK 10.0.114）：Application 310/310、Metadata 482/482、DynamicApi 177/177、Web 182/182、Capability 190/190、Logging 35/37（2 跳过）、OrmProviders 411/411、SaaSHelpdesk 328/328；原生租户目标与架构守卫见本轮执行记录。真实 SQL Server DDL 时序仍未验证。
- **证据（JIT，linux-x64，~/.dotnet 10.0.114 + 本轮专用隔离 PG16）**：SaaSHelpdesk **276/276**；Application **294/294**；DynamicApi **176/176**；Infrastructure 共享配置套件 **31/31**（其中 Identity options **20/20**）；Logging **14/14**；OpenIddict Web 配置 **32/32**。测试服务为本轮专用隔离实例，未启停共享 `crest-test-*` 服务。WebApplicationFactory 已删除 AsyncLocal 启动绕过，使用最终配置与正式租户 schema 迁移器；issuer 不一致负例断言精确错误且迁移调用计数为 0。
- **第二轮证据（JIT，linux-x64，~/.dotnet 10.0.114 + 本轮专用隔离 PG16 127.0.0.1:5491，串行）**：SaaSHelpdesk **287/287**；Application **295/295**；DynamicApi **176/176**；CompatibilityProjection E2E **20/20**；Web **170/170**；OrmProviders **385/385**；Infrastructure 共享配置套件 **31/31**；Logging **18/18**；根解决方案 build **0 error**（仅未改动的 Boundary 测试 `CS8714/CS8621` 与既有 IL 警告）。Boundary **299/301**，两条红为 ControlPlane reference data 证据台账门禁（`C01..V05` 组合元组需 DescriptorDraft/Organization/PostgreSQL 等套件的执行记录），属既有全方案环境限制，本轮未执行那些套件，不视为本改动引入的回归；C07/O15 在提供 PG 后转绿。容器与库为本轮专用，未启停共享 `crest-test-*` 服务。
- **第二轮 Trim/NativeAOT 复验（linux-x64，2026-12-01，最终代码）**：Trim publish **exit 0 / 0 error / IL2104 47 条**（完整重建共 200 条 IL 分析警告），产物从自身发布目录连隔离 PG16 空库完成正式迁移与播种，`/health` 返回 `Healthy`、门户匿名请求 `401`、工单生成路由按动词返回 `405`，且宿主目录播种出的授权行全部为 `Scope=Tenant`（30 条 Role + 2 条 `AuthenticationProviderRole` 门户行），证明 V2 门户授权范围在发布产物内成立。NativeAOT publish/link **exit 0 / 0 error / IL2104 13 条（共 322 条 IL 分析警告）**并产出 x86-64 ELF，但进程仍在 `WebApplication.Build()` 被 `DependencyInjection.StaticAccessor.Hosting 10.0.0` 的 `ServiceScopeFactoryPinnedReplacer` 以 “The ServiceProvider implementation has changed” 中止（exit 134），未进入迁移或业务 HTTP。SaaSHelpdesk 仍不得声明 `NativeAOT-verified`。本轮专用 PG16 容器、库与发布产物在验证后已全部删除，未启停共享 `crest-test-*` 服务。租户目标拦截器的证据边界：开连接前的结构绑定与同步/异步拦截由针对**真实 `HelpdeskDbContext` 工厂 + 拦截器**的回归覆盖；开后真实会话身份比对目前只被异步路径的专用 fixture 断言（同步 `ConnectionOpened` 复用同一验证方法，但无独立的“仅开后失配”用例）。
- **Trim/NativeAOT 复验（linux-x64，~/.dotnet 10.0.114，2026-11-30）**：复审修复后最终代码 Trim publish **exit 0 / 0 error / 259 条 IL 分析警告（其中 IL2104 47 条）**，产物从自身发布目录连接隔离 PostgreSQL 空库完成正式迁移/播种且 `/health` 返回 `Healthy`。NativeAOT 已收口此前 `CrestCreates.Data.EFCore` 的生成边界：通用 EF 项目不再尝试无 provider 的 `OptimizeDbContext`，Helpdesk 派生 `HelpdeskDbContext` 改为由消费方项目生成 compiled model；`Category` 默认过滤移到正式仓储的默认过滤钩子，避免 EF compiled model 不支持 query filter，同时保留软删除可见性语义。开启 EF query precompile 时，通用仓储与查询组合暴露大量 `Dynamic LINQ queries are not supported` 诊断；关闭 query precompile 后复审修复最终代码 NativeAOT publish/link **exit 0 / 0 error / 321 条 IL 分析警告（其中 IL2104 13 条）**并产出 x86-64 ELF，但进程在 `WebApplication.Build()` 阶段被 `DependencyInjection.StaticAccessor.Hosting 10.0.0` 的 `ServiceScopeFactoryPinnedReplacer` 以 “The ServiceProvider implementation has changed” 中止（exit 134），未进入应用启动、迁移或业务 HTTP 场景。SaaSHelpdesk 因此仍不得声明 `NativeAOT-verified`；现有证据限 JIT 业务矩阵与 Trim 启动/健康路径。
- **最终配置、认证与日志语义**：API Key 只在 `/api/customer-portal/*` 路径参与默认认证选择，后台 API 与 OpenIddict authorization 保持身份方案；真实 HTTP 回归验证门户 Key 访问后台得到 401，并确认带 Key 的 authorization-code 请求与匿名请求同样到达认证入口并返回相同 `401`，不再被客户端请求预校验提前旁路。Development 配置补必需 Issuer。共享 Identity 注册拒绝显式空白标量并校验密码长度/锁定阈值正值；OpenIddict 最终 issuer 与宿主配置按规范化 URI 比较。日志 Overrides 合并内置默认值；文件大小/保留数显式 JSON `null` 表示无限制且键比较大小写不敏感；sink 不再重复施加全局最低级别，实际发事件测试验证 category override 可以低于全局阈值；SQL sink 恢复自动建表，避免缺表静默丢日志；显式启用的 Seq/SQL Server sink 缺少自身必需配置时在 logger 构造期按配置键 fail-closed，不再静默跳过，已知 DDL 发生于 logger 构造期、早于宿主 preflight（该顺序限制保留，未声明已消除）。
- **边界**：Trim 仅证明该宿主的发布与隔离 PG 启动/健康路径，不证明完整业务矩阵；完整 SaaSHelpdesk 无 NativeAOT publish/link/run 证据。NativeAOT 剩余缺口目前观察到两项独立问题：EF query precompile 不接受当前通用动态 LINQ 仓储，以及 `CrestCreates.Web` 在 host 上安装的 `UsePinnedScopeServiceProvider`（`DependencyInjection.StaticAccessor.Hosting 10.0.0`）在原生 Build() 期以 “The ServiceProvider implementation has changed” 中止。本轮曾尝试把该包当作死依赖移除，结果 `CrestCreates.Web` 与缓存行为测试直接编译失败：`PermissionMoAttribute` 明确把 pinned Rougamo scope 作为「框架自有目标未暴露 provider」时的回退解析路径，因此它不是可随手删除的依赖；要在原生链上收口，需要先把 AOP/权限/审计 interceptors 的 provider 解析统一到 `IServiceProviderAccessor` 契约并逐项验证，属独立框架议题，不在本轮示例收口范围内。上述两项为「当前观察到的阻断」，不构成原生缺件的穷尽证明。Ticket 原生证据限内存持久化与 fixture identity/permission seam 的已执行场景，不外推真实认证、租户、EF/PostgreSQL、整个 SaaSHelpdesk 或其他 RID；#195 Aspire AppHost、资源映射、双宿主验收与运维接线未纳入。

## 2026-11-25 — Issue #57 Activation 契约拆分（本地完成，待 PR）

- **边界裁定**：Issue 建议的 `ControlPlane.Abstractions → Activation.Abstractions` 会与 Activation 对根 `AgentToolResult<T>` / `AgentToolInvocationContext` 的依赖形成循环；实际唯一方向为 `ControlPlane.Activation.Abstractions → ControlPlane.Abstractions`。24 个 Activation 契约文件（含根命名空间的 5 个 DTO）迁入新项目，完整 `IAgentControlPlaneToolService`、`IActivationControlPlaneTools` 与 activation readiness 方法一并归激活程序集；CLR 命名空间不变，无 TypeForwardedTo、重复 DTO 或兼容壳。
- **JSON 所有权**：根 `AgentControlPlaneToolJsonSerializerContext` 只覆盖 read/draft/review/package-preview；新 `AgentControlPlaneActivationJsonSerializerContext` 覆盖完整 32 工具门面、Activation DTO、`DescriptorActivationReviewDecision` 与 `CanonicalHash` 显式根。决策 parser 与 runtime-state contributor 改消费激活 context。
- **消费方与治理**：具体 ControlPlane、ControlPlane.Tests、JSON AotFixture、Boundary、DescriptorControlPlane、AssetManagement Host/E2E 显式引用新项目；五个 `.slnx`、CapabilityMap 准入/索引、依赖边界、公共 API、Tool DTO/JSON manifest 测试与 Active 文档同步更新。共享工具名/权限字符串保留根命名空间，不构成 Activation 模型依赖。
- **串行证据（~/.dotnet 10.0.114，2026-11-26 复验）**：根解决方案 build **0 error / 46 warning**（warning 均位于未改动的既有 AOP/Caching/EF/Plugin/Boundary 文件，新项目 0 warning）；ControlPlane **636/636**；Boundary 本轮聚焦 **53/53**（此前完整 **301/301**）；DescriptorControlPlane Samples **37/37**；ControlPlane JsonContracts NativeAOT **11/11**（真实 publish/link/run，根/激活 context 各自代表性 DTO 字段值断言、Activation-only 请求与七个不同 hash 槽位、公开工厂的旧 wire/ContextPack 两种截断计数/ActivationReadiness 响应、根拒绝 Activation、9 个 authoring 负控与未知控制名）。
- **审查修复**：默认 DI 为三个窄工具接口分别注册未 keyed 的 transient 独立转发器，构造时直接注入并缓存一个门面；宿主前置/后置 singleton、scoped、transient 覆盖均解析到当前门面，keyed-only 注册保持独立，转发器不接管门面释放，scoped 依赖可由 `ValidateOnBuild` 在启动期拒绝；接口间强转不再可达，不能绕过宿主窄接口覆盖。JSON manifest 测试从接口签名独立推导精确 surface roots；根与 Activation `CreateDefault()` 均保留旧 PascalCase/保留 null wire，`CreateContextAligned()` 显式对齐生成 context；固定拆分前根/Activation 载荷、原生精确根 wire 与 Activation 旧载荷、跨接口隔离及 fresh transient facade 释放纳入回归。`MetadataContextPackSummary.TruncatedAtCount` 为可省略 nullable 属性。使用指南修正 schema DTO、完整 JSON 示例与 nullable policy 示例；六个 payload 示例按生成 DTO/spec 重写并实际编译验证零诊断，§1.3/§4.2 补全导入别名与可空结果处理，自我审批示例按正式服务的 ActorId 比较及策略快照回退顺序对齐。`LegacyFactoryWireFormats` 纳入原生绿色运行逐场景通过标记，漏调该场景也会失败。激活提交示例改为从持久化 review artifact 的原始 hash input、report input stable hashes 与 package/evidence preview 构造绑定，并明确 ToolService 从 `GovernanceMaxDecision` 覆盖治理决策；Patch 示例与测试模式改为子 Patch 的完整 `Payload` + 强类型 `ChangedFields`，Workflow 清空字段修正为 `VariableSchema`。§1.3/§3.1/§3.3/§4.2/§9.5/§14.1 均通过当前程序集 Roslyn 编译探针（测试属性引用版本提示除外，零代码诊断）。本轮不新增生产执行语义。
- **Evidence 环境**：为完整 Boundary 使用专用一次性 PG16（127.0.0.1:55432）串行补跑 DescriptorDraft **132/132**、Organization **223/223**、PostgreSQL **497/497**、PostgreSQL AotFixture **1/1**，evidence **573/581 → 581/581**；容器与卷已删除，未触碰共享 `crest-test-*` 服务。首次全 Boundary 的 5 红为缺 PG/evidence，第二次 2 红为 C07/O15 在 gate 后写文件的既有顺序问题，持久 evidence 补齐后全绿。
- **状态**：实现提交为 `50f88617`（`refactor: split activation contracts from control plane`），审查修复补齐 DI/JSON/AOT/文档回归并纳入同一分支；[PR #196](https://github.com/OrchesAdam/CrestCreates/pull/196) 的合并已获维护者明确授权；不自动关闭 Issue。支持声明不变，未新增生产执行语义。

## 2026-11-25 — PR #194 Boundary CI 内存终止修复（未合并）

- **失败定位**：远端 CI run `45520522296` 的 `Test — Dependency Boundaries` 在约 174 秒后以 exit 143 终止，日志无断言失败。本地复现旧实现时 testhost RSS 超过 24 GB；根因是租户身份守卫为每个项目重复装载相同程序集元数据，并常驻全部 Roslyn compilation context。
- **修复**：`TenantIdentityProjectInventory` 按完整程序集路径共享 `MetadataReference`；`TenantIdentityAnalyzer` 在项目间释放编译上下文，并把跨项目 helper 查询缓存限制为最多 2 个上下文。新增两条确定性回归：重复项目加载必须复用同一 metadata reference 实例；全仓扫描峰值缓存上下文数不得超过 2。没有放宽 TenantId 规则或覆盖范围。
- **串行证据（~/.dotnet 10.0.114 + 一次性 PG16）**：单次全仓租户扫描 **1/1**，最大 RSS **891856 KB**，仍枚举 152 个项目 / 2827 文件 / 104 个编译项目 / 1415 个身份出口，0 诊断；完整 Boundary **284/284**，证据闭包 **14/14**；根解决方案 build **0 error / 37 个既有 trimming warning**。一次性容器与卷已删除，未启停共享服务。
- **状态**：修复随 PR #194 分支 `feat/agent-modes-business-evolution` 推送，使用后台 watcher 跟踪完整 CI；未合并。支持声明与生产代码均未变化。

## 2026-11-24 — PR #194 审查修复（已提交/推送，本地 CI 全绿，未合并）

- **治理入口**：`AssetProductionEvolutionOperator` 拆为 `ProposeAsync` 与 `ApproveAsync`；提案只创建待审 activation request，CLI 必须输入精确 `APPROVE <approver>` 才以独立人类身份完成 HumanTask，拒绝自审批。该入口仍是本地确定性样例（DevelopmentDefaults + InMemory Control Plane stubs），不宣称生产认证或 durable activation。
- **Workflow 可靠恢复**：acceptance 的 `RunOperationId` 固定复用持久化 `CompletionEventId`；新增 V019 `runtime_workflow_continuation_resume_claims`，以 outbox lease/fence 做原子恢复 claim，绑定精确 `WorkflowToRevision`。活跃 claim 阻止并发重放，失败/取消释放并让 Outbox 返回 Retry，成功保留完成标记；旧 acceptance 在后续 revision 上不再恢复。初始执行与重放共用同一 claim 路径，不再吞掉 post-resume 异常。独立复审后又修正 PostgreSQL「先锁 workflow、再读 claim」的首次插入竞态，以及 InMemory claim 深拷贝/ambient 回滚语义，并补两会话竞态与回滚回归。InMemory 与 PostgreSQL 主链同契约。
- **其余审查修复**：Plan 保护所有已启动步骤（不只前缀）；legacy discussion 仅允许空集合幂等重开；DynamicApi fallback 按 transport-neutral failure facts 映射 400/401/403/404/409/428/499/504；Asset 完成走正式 CapabilityEndpoint，校验租户/资产/task 关联，未知或跨租户 task 返回 404，完成后回读权威资产状态。
- **串行证据（~/.dotnet 10.0.114 + 一次性 PG16）**：Workflow **124/124**；PostgreSQL 新增 claim 聚焦 **3/3**（含两会话首次插入竞态）；Agent.Orchestration **30/30**；DynamicApi **172/172**；Asset 治理/审批聚焦 **5/5**；Asset E2E **148/148 + 2 live opt-in skip**；PostgreSQL 全量首轮 **495/496**，唯一失败为未同步 V019 表清单，修正后该迁移用例 **1/1** 复跑通过（覆盖合计 496）；PostgreSQL NativeAOT fixture **1/1**（真实 publish/link/run，最终竞态修正后 1m59s），新增 `CRESTCREATES_WORKFLOW_CONTINUATION_RESUME_NATIVE_OK`，断言稳定 operation identity 与完成后拒绝重放。
- **最终构建**：`CrestCreates.slnx` 全方案 `dotnet build --no-restore -m:1 -p:UseSharedCompilation=false` **0 error / 11 个既有依赖 trimming warning**，本轮修复文件无新增 warning。
- **提交状态**：审查修复已提交为 `0c88e62e945daf06306c39763d118e310705a03f`（`fix: harden agent orchestration and workflow recovery`），本地 CI 回归修复为 `d364b68e0cbad25071cbca296f603923708cf256`（`fix: sanitize capability failures and stabilize registration`），均随 PR #194 分支 `feat/agent-modes-business-evolution` 推送；未合并。
- **本地 CI JIT（.NET 10.0.114）**：结构化失败映射未知分支改为脱敏可序列化 ProblemDetails，无 facts fallback 不再输出原始消息；静态 result-contract 注册改为 lock + 快照并补确定性 Reset 竞态回归；CodeGenerator camelCase 基线断言兼容后续 STJ 选项。串行结果：DynamicApi **176/176**、GeneratedCrud JIT **25/25**、CodeGenerator 首轮 **475/476**（唯一断言修复后聚焦 **1/1**，合计覆盖 476）、Workflow **124/124**、PostgreSQL **497/497**、PostgreSQL AotFixture **1/1**、Integration **103/103**（含 Health 故障注入）、CAP **38/38**、Boundary **283/283 + 证据门禁 14/14**、Phase9c **2/2**、Asset E2E **148/148 + 2 live opt-in skip**。
- **远端 CI 跟进（`d677760f`）**：Integration 权限用例在已认证请求被 Presenter 改判为 403 后仍沿用“当前请求未认证。”消息；修复为状态、错误码与脱敏消息同步改判为 Forbidden，并覆盖匿名 401/已认证 403 两种 wire。Web **161/161**、原失败用例 **1/1**、完整 Integration **103/103**、根解决方案 build **0 error**；临时服务已清理，未合并。
- **本地 NativeAOT（实现提交 `d364b68e`）**：按 `ci.yml` 串行完成 12 个 publish/link/run 门禁，共 **39/39**：CapabilityEndpoint **10/10**、Core **2/2**、GeneratedCrud **3/3**、Ticket **5/5**、MCP **1/1**、Agent.Tools **1/1**、UnitOfWork **1/1**、LocalEvent **1/1**、RabbitMQ trim + NativeAOT **2/2**、Memory.Tools **1/1**、Mcp.Memory **1/1**、ControlPlane JsonContracts **11/11**；GeneratedCrud 的 15 场景与两类负控、RabbitMQ 双模式均真实执行。
- **本地 CI 环境边界**：共享 `crest-test-*` 容器/卷未启停；普通验证使用默认 Podman 命名空间中的一次性 PG/Rabbit，CAP/Health 使用独立 root/runroot 命名空间中的一次性同名 Compose 服务。发现 `ci.yml` 的 CAP `--no-build` 步骤依赖根 `CrestCreates.slnx`，但该项目此前仅在 `solutions/CrestCreates.All.slnx`；已补入根解决方案，根 restore/build **0 error** 后 CAP `--no-build --list-tests` 入口成功，完整 CAP 套件 **38/38**。未修改 CI 工作流。
- **边界**：原生新增断言覆盖 PostgreSQL + linux-x64 的正式 continuation 完成/拒绝重放路径；跨 provider 原子 claim、失败释放、旧 revision 拒绝由 JIT PostgreSQL 回归证明。lease 到期后的崩溃恢复不承诺分布式 exactly-once，真实认证/权限/租户、其他 ORM/RID 与生产治理 activation 不外推。

## 2026-11-24 — 八模式 PostgreSQL NativeAOT 场景、重启负控与 crash-window 恢复

- **P0 八模式原生场景**：PostgreSQL AotHost 的 `AgentOrchestrationNativeScenario` 逐模式输出 sentinel：ReAct、Plan-and-Execute、Sequential、Parallel、Supervisor、Handoff、GroupChat、HITL。使用 scripted model/worker 与真实 V018 PostgreSQL 状态；Parallel 以 barrier 验证两个隔离 child 并发，Sequential/Plan 验证仅显式前一输出接续，GroupChat 验证轮内发布顺序，Handoff/HITL 分别验证 epoch fence 与 durable event resume。
- **P1 重启与负控**：Plan、Parallel、Handoff、HITL 均以全新 `ServiceProvider` 重放，已完成 child/事件/交接不重复派发或写入。七个独立负控子进程覆盖旧 epoch、跨租户事件、重复派发、迟到结果、JSON 身份篡改、revision 篡改、未知 selector；每个预期拒绝退出 31 且不输出总 sentinel，意外成功退出 32。专用预期异常区分「守卫正确拒绝」与「负控意外成功」。
- **P2 真实 crash-window**：复用同一原生可执行文件的子进程 commit→kill→fresh-provider 恢复，覆盖 handoff accept、event resume、parallel claim。Parallel 保持既有 fail-closed 语义：崩溃后重放拒绝重复派发，必须以持久化确认结果对账，确认后才重放结果；不自动重跑 worker，也不声称 exactly-once。
- **执行证据（~/.dotnet 10.0.114，一次性 PostgreSQL 16，linux-x64）**：完整 JIT AotHost 主链退出 0；Orchestration JIT **18/18**；标准 PostgreSQL NativeAOT fixture **1/1**（真实 publish/link/run，2m03s），断言 8 个模式、4 个重启、7 个负控、3 个 crash-window 与各自汇总 sentinel。一次性容器已删除，未启动/停止共享服务。
- **边界**：新增原生覆盖仅限 scripted model/worker + PostgreSQL V018 + linux-x64 的已执行场景；不外推真实模型、认证/租户/权限、其他 ORM/RID、生产 SLA 或自动 exactly-once 恢复。

## 2026-11-24 — 八种 Agent 模式核对与真实模型 live 8/8

- **模式映射（与最初期望一致）**：ReAct=`AgentReActRunner.RunAsync`；Plan-and-Execute=`AgentRunCoordinator.SetPlanAsync` + `AgentTeamRunner.RunPlanAsync`；Sequential=`RunSequentialAsync`；Parallel=`RunParallelAsync`；Supervisor=`DelegateAsync`；Handoff/Swarm=`OfferHandoffAsync` + `AcceptHandoffAsync`；Group Chat=`RunDiscussionAsync`；Human-in-the-Loop=`WaitForEventAsync` + `ResumeAsync`。正式入口均在 `CrestCreates.Agent.Orchestration`，不是 sample 特例，也不是 runtime reflection fallback。
- **三份跨模式契约**：① 调用因果：Plan/Sequential/Parallel/Supervisor 走 `ChildCall` 父子调用；Handoff 保持同 RunId、epoch+1、旧 owner 失效且不产生 `ChildCall`；HITL 走 `Wait`/`Resumptions`，不与 handoff 混用。② 上下文隔离：Sequential 只显式传递前一输出；Parallel 两个 child 独立 tools/inputs 且 transport barrier 实测 2 并发；GroupChat 只发布轮内 artifact，私有未发布内容不进入 prompt；Handoff recipient 只见 offer 输入，旧 epoch 收据仍由持久层保留但公共读取隐藏；模型/工具预算逐 run Reserve/Settle。③ 完成语义：每个 live 模式都断言 root `AgentRunResult.Returned`，同时 `Workflows`/`Capabilities` 为空，Agent 返回不与 Workflow 完成或 Capability 承诺混同；真实业务 Workflow/Capability 组合仍由 Asset E2E 另行证明。
- **真实模型 live（2026-11-24，单次串行，~/.dotnet 10.0.114）**：`CREST_AGENT_LIVE_EVAL=1` + 本机 `DEEPSEEK_API_KEY`（未打印/未入库），`Microsoft.Agents.AI` 1.9.0 + `Microsoft.Extensions.AI.OpenAI` 10.5.1 仅在测试边缘构造真实 `IChatClient`，重试关闭，默认 4096 输出预算。`AgentCoordinationLiveEvaluationTests` **8/8 通过**：ReAct 2 calls、Plan 3、Sequential 2、Parallel 2、Supervisor 2、Handoff 2、GroupChat 2、HITL 2；全部 HTTP 200 / `stop`，观测模型 `deepseek-flash`，逐调用有 usage，工件落 `/tmp/crest-agent-live-eval/`（含 HTTP、prompt/response hash、usage、facts 与完整快照，不含凭据）。
- **新增适配与离线回归**：sample 边缘新增 `MicrosoftAgentCoordinationModel`、`MicrosoftAgentReActModelExecutor`、`MicrosoftAgentRunWorker`，提示序列化走 source-generated JSON（Release 0 warning/0 error）；预算与终态仍由 CrestCreates coordinator/runner 裁决。MicrosoftAgent 离线 **25/25 + 8 live skip**（未设开关时不计费）；Orchestration JIT **18/18**。live 使用 JIT + `InMemoryAgentExecutionStore`，不新增 NativeAOT/PostgreSQL/真实认证租户权限/生产 SLA 声明；Handoff/HITL 的控制事件是 fixture 生成，模型决策与恢复后的模型应答为真实调用。
- **本轮回归**：全方案 build 0 error（44 个既有 trimming warning，新 MicrosoftAgent 项目 0 warning）；Asset E2E **145/147**（2 live opt-in 跳过，一次性 PG16）；DependencyBoundaries **297/297**（一次性 PG16，含能力地图覆盖与 TenantId 守卫）。一次性容器已删除，未启动/停止共享服务。
- **状态**：八种模式与最初设计一致，真实模型覆盖已补齐并实跑；本次变更纳入功能分支提交。真实模型单次运行不作可重复性声明，其他模型/RID/持久化组合未验证。

## 2026-11-20 — 智能体运行模式与 AI 驱动业务演进（2026-11-23 审计修补后复验）

- **目标**：按已确认设计补全 CrestCreates 原生八种 Agent 运行模式，并用 AssetManagement 关键设备维修后复产放行这一真实业务变更验证 Metadata 发现 → 提案 → 确定性验证 → 人工审批 → 治理激活 → 正式宿主生效。Microsoft Agent Framework 作为隔离 harness 接入同一契约。
- **原生运行内核**：`src/Runtime/Agent/CrestCreates.Agent.Orchestration` 新增 `AgentRunCoordinator`、`AgentReActRunner`、`AgentTeamRunner`，契约落在既有 `Agent.Abstractions/AgentRunContracts.cs`。父子调用、控制权交接、事件恢复分别记录；并行预算原子预留；Agent/Workflow/Capability 三类成功事实分开。审计修补（2026-11-23）：交接后公共 `ReadRunAsync` 只暴露当前 epoch 历史，跨 epoch 收据由持久层保留供恢复与事件去重（原生门禁断言已改为「持久收据保留 + 当前 epoch 视图」双查）；团队派遣在 store 内原子 claim，未确认派遣要求 reconciliation；worker 接 deadline 令牌，迟到结果拒绝。编排 JIT 回归 18/18。
- **持久化**：`PostgreSqlAgentExecutionStore` + V018 `agent_executions` 迁移，source-generated JSON，租户/host 分区与 revision CAS。PostgreSQL 集成 4/4、迁移/兼容 40/40；原生 AotHost 的 `CRESTCREATES_AGENT_ORCHESTRATION_NATIVE_OK` 场景在修补后于 10.0.114 重新 publish/link/run 通过（linux-x64）。
- **Workflow**：新增显式 `WorkflowVersion` 启动选择与 `AllPriorHumanTasksApproved` 条件，`WorkflowStepResult.HumanTaskOutcome` 持久化逐步审批证据。Workflow 套件 116/116。
- **业务纵切**：AssetManagement 新增关键设备复产链路（v3 Workflow：主管初审 → MES 试运行证据 → 独立质量签批），独立 MES 样例宿主（SQLite 持久锁/证据/幂等回执），`AssetProductionRelease` 签名批准工件与正式宿主装载，`AssetProductionReleaseHandler` 经 Capability 管道执行 MES 复产。审计修补（2026-11-23）：HTTP 正常入口按租户与资产类别选择版本（未批准租户、普通资产、在途实例保留既有版本 pin），进程丢失后按持久 pending HumanTask 恢复并经 MES 幂等 Register + CAS 重写生产锁；试运行证据改为 MES pending-events feed + ack worker 的事件驱动接续，移除进程内等待；验收断言改为同时收敛「资产 Available」与「Workflow Completed」两个持久事实，消除投递竞态（修补后 Asset E2E 连跑 4 次全绿）。`AssetProductionReleaseAcceptanceTests` 4/4：完整闭环、缺证据/同审批人拒绝、路由与锁恢复、MAF 专家计量子运行。
- **AI 演进治理链（审计修补后新增）**：`AssetProductionEvolutionService` 以 Control Plane `BuildMetadataContextPack` 发现编译基线并校验逐描述符 hash → 可选专家建议 → 真实 `IDescriptorAuthoringAgent`（`8a.v1`）提案 → v3 形态守卫先于 `CreateDescriptorDraft` → 确定性评审/包证据/绑定 hash → `SubmitActivationRequest` 强制人工评审；激活 admission 装饰器在评审任务创建前拒绝畸形生产草稿，直投路径同点失败。`AssetProductionEvolutionTests` 8/8（含显式 unsupported 零副作用、缺基线零模型调用、权限拒绝、包不一致、批准后可签发回执读回）。
- **Microsoft Agent Framework**：`Microsoft.Agents.AI` 1.9.0 隔离在样例适配项目。`MicrosoftAgentAssetExpert` 经原生 `Reserve/Settle` 对模型回合与工具调用计量：provider 必须返回合法 `TotalTokenCount` 否则拒绝并保留预留，工具授权与预算以持久 run 为准而非提示视图；`MicrosoftAgentAuthoringModelClient` 驱动同一治理链产生提案→审批→激活→回执的 E2E 用例。互操作 E2E 断言 child run 收据全结算、预算 22/1 与重放零额外模型调用。适配测试共 21/21。
- **验证证据（~/.dotnet 10.0.114，串行；一次性 PG 容器 crest_verify + 长驻 crest-test-pg16）**：编排 JIT 18/18；Workflow 116/116；PG AgentExecutionStore 集成 4/4 + 迁移/兼容 40/40；PostgreSQL NativeAOT fixture 1/1（真实 publish/link/run，含 `CRESTCREATES_AGENT_ORCHESTRATION_NATIVE_OK`）；MES HTTP 7/7；MicrosoftAgent 适配 21/21；Asset E2E 全量 145/147（2 跳过为 DeepSeek live opt-in 入口，离线运行不计凭据路径；含演进 8 例与 v2 批准发布验收）×4 连跑稳定；**DeepSeek live 类 2/2 已带真实凭据执行（2026-11-23）**；Asset 单元 29/29；Asset AotFixture 3/3；Organization 223/223；DescriptorDraft 132/132；PostgreSql.Tests 493/493；DependencyBoundaries 297/297（含能力地图覆盖与 TenantId 守卫，全量方案 restore --force + build 后执行）。
- **状态**：演进链、样例宿主与 MAF harness 实施完成并复验；提交状态见 Git 历史。真实模型 live 评测已执行两条（2026-11-23，`DEEPSEEK_API_KEY` 来自本机 shell、未打印/未入库；单次运行，默认 4096 输出预算）：受支持维修意图 → HTTP 200/`stop`、`observedModel=deepseek-flash`（prompt 2410 / completion 1135 tokens）、提案 1 个 `HumanTask` Create 草稿、确定性评审 Valid/Materialized、语义判定 `HumanTaskDraftReviewed`；不支持意图 → HTTP 200/`stop`、解析为 `UnsupportedIntent` + 2 条 `AUTHORING_INTENT_UNSUPPORTED`、零草稿/零评审工件、oracle 判 `ExplicitUnsupportedResult`，部署未变、未伪造能力。边界：单次 live 不作可重复性声明；`NeedsClarification` 终态的真实模型 live 仍未执行，不得写成三终态均已 live 覆盖；live 在 JIT 宿主内运行，不新增原生覆盖。支持声明限 PostgreSQL 持久化与原生 linux-x64 已执行组合，不外推其他 RID/ORM。

## 2026-11-20 — PR #190 合并记录（ERP 可靠性 + Testcontainers 退出 + SaaSHelpdesk 20 红修复）

- **合并**：PR #190 于 2026-11-20 以 merge commit `976ec0fa` 合并（master `8f3157df` → `976ec0fa`），
  四提交：`3a893fa1`（ERP 可靠性基线）→ `13397296`（Testcontainers 全面退出 → 长驻测试服务）→
  `51e8ccf8`（nullable 标量共享 JSON root + SaaSHelpdesk 20 红清零）→ `7cb4fdb2`（审查发现全量修复：
  收货投递租户隔离+死信受控重投、审计 canonical sink 租户投影、RabbitMQ 并发停机截止、
  nullable 底层等价校验、retention 显式装配、用户创建租户权威、测试设施租约/CLI/资源所有权、CAP 瞬态 57P01 加固）。
- **合并前验证（串行，~/.dotnet 10.0.114 + 长驻 PG16/RabbitMQ4）**：ERP 集成 103/103、SaaSHelpdesk 166/166、
  DynamicApi 159/159、Application 275/275、OrmProviders 385/385、Boundary 297/297、Mongo 91/91、
  RabbitMQ 单元 58/58 + 集成 37/37、Kafka 27/27、CAP 38/38（含专属停启故障注入）；原生门禁
  GeneratedCrud 28/28、CapabilityEndpoint 13/13、Ticket 6/6、PostgreSql 1/1、RabbitMQ AotHost 2/2
  （均真实 publish/link/run，linux-x64）；浏览器操作重试 2/2。CodeGenerator 449 通过/0 失败
  （CrudBuild MSBuild 子集受本机时长截断，单类 20/0 含全部 emitter 基线）。
- **跟进项**：FeatureAuditRecorder 的 feature 变更明细审计缺口（未处理）；AssetManagement/Procurement
  两个原生门禁仍在升级前工具链证据（见 #123 矩阵 2026-11-20 追加行）；ERP 完整业务链浏览器验收需真实
  交付栈（本轮离线操作重试回归 2/2）。

## 2026-11-19 — Testcontainers 全面退出：长驻测试服务改造（全项目）

- **范围与装配**：全项目测试从 Testcontainers per-run 容器改为环境变量注入的长驻服务连接；
  `Directory.Packages.props` 与各测试 csproj 的 Testcontainers 包引用全部移除（残留仅 3 处刻意文本：
  TestServiceControl 注释、ExternalTestServices 报错提示、边界守卫断言共享测试项目**不得**引用 Testcontainers）。
  缺 env 直接报错退出（fail-fast，无静默回退）。预置入口：`infra/docker-compose.test-services.yml` +
  `infra/README.md`（**新文件，未跟踪未提交**；RabbitMQ 暴露 127.0.0.1:5672/15672，凭据经
  `CREST_RABBITMQ_USER/PASSWORD` 注入，管理 API 用于 vhost 预置/清理）。
- **共享工具** `tests/Shared/CrestCreates.TestServices`：`ExternalTestServices`（Required* fail-fast、
  一次性隔离库 CREATE/DROP DATABASE WITH (FORCE)、identifier-safe 前缀校验）+ `TestServiceControl`
  （故障注入按用户裁定走**专属实例 + podman/docker CLI 停启**，不再经 Testcontainers exec 通道）。
  `DropDatabaseAsync` 对 57P01/55006 重试（≤5 次、500ms）：PG16 DROP FORCE 与残留 Npgsql 池连接竞争时
  会以 57P01 中断自身会话、库未删成（CAP fixture 实测 4 个孤儿库），重试后 38/38 exit 0 零孤儿。
- **隔离策略**：per-test `itest_{guid}` schema 不变；PG 集成 fixture 改每 fixture 一次性隔离库
  （`erp_*`/`capit_*` 等前缀）；RabbitMQ 每 fixture 一次性 vhost（`erp_it_{guid:N}` 经 rabbitmqctl，
  itest vhost 经管理 HTTP API）；fixture 程序集内串行，避免共享长驻服务上的跨类干扰。
- **生产修复（本次唯一 src 改动）**：`RabbitMqConsumer.StopAsync` 并发停机单 owner 门
  （Interlocked `_stopStarted` + `_stopCompleted` TCS）：WebApplicationFactory 双重 shutdown 并发调用
  StopAsync 曾 NRE 于 channel dispose 并跳过清理；现第二调用方等待 owner 完成
  settlement 门 → BasicCancel → 有界 drain → channel 关闭的既有顺序后再 base.StopAsync。
- **测试侧修复**：IntegrationTests host 管理帧去掉 `X-Tenant-Id`（host 名称解析进租户实体帧导致
  Tenant!=null，管理操作要求 host 帧，与 FeatureManagement 先例一致）；Feature 变更审计断言迁移到正式主链
  （UseCrestWeb 终态 observer → IAuditSink；旧 AuditContext→AuditLogs 路径已死，**FeatureAuditRecorder
  的 feature 变更明细审计是未处理平台缺口**，本次未修）；AuditLog 结算重放测试改专用种子库存
  （共享种子被其他用例消耗导致顺序依赖 Insufficient stock）；RabbitMQ.Tests.Integration 凭据 env 化。
- **HEAD 既有破损修复（与转换无关，但阻断门禁）**：
  ① GeneratedCrud/Ticket 两个 AotFixture 的内存 UoW 补实现 `IUnitOfWorkAbandonable`
  （内核 fail-closed 检查 255cd9d7 于 11-11 加入，晚于 10-16 的 fixture 能力声明 → HEAD 上
  GeneratedCrud.AotFixture 12 红、Ticket 同源潜伏；修复后 28/28 含原生门禁重链接）。
  ② 边界守卫迁移：OpenIddict 覆盖控制 + 2 个 Accountability 样例守卫从已删除的
  samples/LibraryManagement 迁到 ErpManagement.Web（断言 `UseCrestWeb()` 委托、禁手拼管线）；
  Core.AotHost fixture 语义字面量加文档化 `semantic-string-guard: allow` 标记。
  ③ TI 守卫需全量方案构建产物：`dotnet restore CrestCreates.slnx --force`（TypeForwardLegacyConsumer
  assets 缺失时普通 restore 误报 up-to-date）+ build 后通过。
  ④ EvidenceLedger 门禁（581 必需 tuples）要求生产者套件先行：补跑 Organization.Tests 223/223、
  DescriptorDraft.Tests 132/132（PostgreSql 系列与边界自身 Architecture 类同轮已记账）后 297/297 全绿；
  ledger 为 gitignored 本地累积，CI 按独立命令顺序运行生产者与门禁。
- **串行验证矩阵（~/.dotnet 10.0.114，长驻 PG16/RabbitMQ4/Kafka/Mongo，日志 /tmp/crest-verify-*.log）**：
  IntegrationTests 96/96；RabbitMQ 单元 58/58 + 集成 37/37；PostgreSql.Tests 489/489（7m25s）；
  PostgreSql.AotFixture 1/1（原生 publish/link/run）；LocalEvent 集成 121/121；Organization 223/223；
  DescriptorDraft 132/132；DependencyBoundaries 297/297；CAP 集成 38/38（含 CLI 故障注入，清理零失败）；
  Kafka 集成 27/27；MongoDB 76/76；GeneratedCrud.AotFixture 28/28（原生二进制当日重链接 + 2 负控）；
  SaaSHelpdesk 145/165。除两个原生 fixture 外均为 JIT/linux-x64 证据，无新增 NativeAOT 声明。
- **SaaSHelpdesk 20 红全部为 HEAD 既有（归因链）**：工作树唯一 src 改动 RabbitMqConsumer 不被
  SaaSHelpdesk 任何 csproj 引用；全部失败测试文件零改动；纯 HEAD worktree 对照因 Testcontainers
  挂起（27min 零输出，已知 podman exec 通道问题）中止，改静态归因。分类：
  15×TicketApiTests `POST /api/user` 404（#129 §14.6 已记录平台 HTTP surface 缺口）+
  1×AuthorizationStartupTests 缺 `ITenantProvider`（已记录）——此 16 条对应旧记录；
  **新增 4 条较新 HEAD 回归**：2×TicketWireBaselineTests 对 `$.data.status` 仍 `GetInt32`
  （正式 wire 已是 string enum，断言过期）+ 2×AuditRetentionHttpAdmissionTests 宿主启动 fail-closed
  （必需 JSON root `Nullable<Int32>`、owner `CrestCreates.Web` `GetListAsync` 被 SaaSHelpdesk
  HttpProjection context 应答，私有 root 归属冲突；10 月 r314 曾 2/2，属 11 月合并后回归）。
  旧基线「154/165（11 红）」过期，**当前 HEAD 基线 145/165（20 红）**；4 条新回归已于同日修复，见下节。
- **状态**：转换与验证完成；已随 PR #190 提交。跟进项：FeatureAuditRecorder 明细审计缺口
  （retention JSON root / string-enum 断言 / 平台用户面三项已于同日修复，见下节）。

## 2026-11-19 — SaaSHelpdesk 20 红修复（PR #190 分支，用户裁定修复）

- **框架修复（唯一 src 改动）**：`CapabilityEndpointRegistryBootstrapper` 的 host-shared JSON root
  判定补齐 **nullable 框架标量**（`IsHostSharedJsonRoot`：`Nullable.GetUnderlyingType` 落在既有
  标量表内即共享）。依据与既有标量共享相同：STJ 对 nullable 标量在每个 source-generated context
  发射同一 canonical 元数据形状，nullable 查询输入（如 retention `GetListAsync` 的 `int?` 分页过滤）
  不可能是 feature-private。共享路径仍要求应答者是**已激活的 contributed context** 或契约等价
  resolver；私有 DTO root 的 owning-context 规则不变，反射永不作数 —— 不是放宽校验。
- **判别性回归（DynamicApi.Tests，5 条新用例 + 探针 contexts）**：
  ① nullable root 被另一 contributed context 首先应答 → map 通过（retention 缺陷形状，外部
  contribution 带自己的必需 root 以真正进入 hostContexts）；② 非 contributed canonical context
  首先应答 → 契约等价通过；③ 自定义转换器改 wire 的 runtime 元数据 → 拒绝；④ 反射 resolver → 拒绝；
  ⑤ 私有 DTO root 被另一 contributed context 首先应答 → 仍按 feature-private 拒绝。
  探针事实：STJ source-gen 的 nullable 元数据从**查询方 options** 解析底层转换器，context 自带
  转换器不会改变外部 options 下的 wire，故改 wire 负例必须走显式 runtime 元数据（同 ReviewS3 Guid 形状）。
- **样例宿主**：SaaSHelpdesk.Web/Program.cs 开通 `AddCrestPlatformManagementHttp()`（G-09 正式平台
  管理面，opt-in；与 ERP 宿主同形）。#129 §14.6 记录的「平台 HTTP surface 缺口」就此在 Helpdesk
  宿主闭合：用户/角色/权限/租户/Feature/Setting/审计面全部经正式 ExplicitHost 投影发布。
- **测试迁移（不改业务语义）**：BaseTest.CreateUserAsync 走 `POST /api/users`（正式复数路由），
  去掉 DTO 不存在的 role 字段，租户名先经 `db.Tenants` 解析为实体 Guid 再入 payload
  （UserAppService 原样存储 TenantId，名称不得直接落库）；Helpers.TicketDto 与 TicketApiTests
  断言对齐 string-enum wire（`nameof` 名称断言；数字输入 payload 保留，wire 接受整数输入）；
  TicketWireBaselineTests 两处 `GetInt32` → `GetString`（"Closed"/"InProgress"）；
  AuthorizationStartupTests 最小宿主补 `Mock.Of<ITenantProvider>()` 叶子（ITenantProvider 归
  MultiTenancy 装配入口所有，框架不得注册第二真相来源）。
- **验证**：SaaSHelpdesk **165/165**（20 红清零，46s）；DynamicApi.Tests **157/157**（含 5 条新回归）。
  bootstrapper 改动波及门禁串行复跑：IntegrationTests(ERP) **96/96**、GeneratedCrud.AotFixture
  **28/28**（含原生）、CapabilityEndpoint.AotFixture **13/13**（含原生）、PostgreSql.AotFixture
  **1/1**（含原生）、DependencyBoundaries **297/297**。
- **复跑中新发现（HEAD 既有潜伏，非本次改动引入）**：TicketHttpProjection 原生门禁 resolve/close
  场景仍 `GetInt32` 读 string-enum wire（与 TicketWireBaselineTests 同源过期；转换轮验证矩阵未含
  该 fixture 故未暴露），失败级联使 delete 用旧 stamp → 409。修复 `TicketNativeGate.cs` 两处断言为
  `GetString`（"Resolved"/"Closed"），语义不变，原生门禁重跑 **6/6 全绿**（重新 publish/link/run + 负控）。
- **状态**：修复完成，随 PR #190 分支提交；不合并（待用户批准）。

## 2026-11-19 — PR #190 审查修复（用户「修复这些问题」，全部发现在本地修复）

- **范围**：针对上一轮审查的 3×P1 / 12×P2 / 1×P3 全部落地（62 文件）。未提交、未推送、未合并。
- **ERP 收货与投递**：`PostCoreAsync` 在受管 EF UoW 内按权威 `TenantId`+收货 ID `FOR UPDATE` 行锁后再读，
  同单并发与顺序重放复用已过账结果；`delivery-status` 入口先校验租户归属，Outbox/Inbox 查询同租户约束
  （跨租户 404）；新增 `POST /api/goods-receipts/{id}/retry-delivery`（复用 `GoodsReceipt.Post` 权限）——
  只接受以 `ATTEMPT_BUDGET_EXHAUSTED` / `DELIVERY_ATTEMPT_BUDGET_EXHAUSTED` 终结且无活跃租约的死信，
  原子重置预算并保留原消息 ID/载荷/完整性/fencing token，库存零写入；非可重投 409
  `ERP_RECEIPT_DELIVERY_NOT_RETRYABLE`。`ErpDeliveryStatusReader` 改用受管事务连接并要求固定同库。
- **ERP 审计与就绪**：`ErpHttpAuditSink` 改为装饰 `PostgreSqlAuditSink`（唯一持久 sink）：非 HTTP 事实不再
  假 Accepted 而是真实落 PG；HTTP 终态按记录中的 `TenantId` 经 `ITenantProvider` 解析权威 Id、显式
  `currentTenant.Change(tenant)` 打开正确租户库（host 帧解析 + 租户帧投影），PK 冲突按同 ID 判重复。
  `/health/ready` 增 `erp-postgresql`（业务库 `CanConnectAsync`）与 `erp-approval-runtime`
  （Workflow/HumanTask store 读探针），与既有 broker 订阅探针并列。
- **RabbitMQ 并发停机**：`StopAsync` 首个调用者独占清理，其余调用者只等待且**按自身截止时间**
  返回；取消/排空/关通道/回收统一 `ShutdownBrokerTimeout`（5s）上限，排空 15s；`TryBeginDelivery`
  在锁内拒绝停机后的新投递；启动未完成时停机有界退出并关闭通道。
- **ERP 前端**：待确认操作（`operationId`+原参数）改存 `localStorage` 并带心跳租约，跨刷新/跨标签页
  同单未确认操作只发送一次（`storage` 事件同步）；请求同时校验 JWT 用户与租户；收货页区分六种投递状态、
  展示失败码并对预算耗尽死信提供「重新投递」；`test:e2e` / `test:e2e:restart` / `test:e2e:retry` 拆分。
- **JSON 契约**：nullable 共享根不再无条件信任 contributed 应答者或仅比外层 `NullableConverter<T>`；
  现在 wrapper 与底层标量元数据都必须契约等价（反射与改 wire 均拒绝），正负控各四种模式。
- **Helpdesk 投影**：`ActivateSeparately` 属性 + emitter 拆分激活后，`AddCrestPlatformManagementHttp` 只发布
  用户/角色/权限/租户/Feature/Setting/审计查询，`AddCrestAuditRetentionHttp` 在**内核与 store 均已注册**时
  才发布 retention（否则确定性拒绝），`AddAuditLogging` 不再隐式注册 retention app service。
- **用户创建**：`UserAppService.CreateAsync` 经 `ITenantProvider` 解析并只持久化权威 Id；未知 Id 或名称
  零写入拒绝（SuperAdmin 不再能写不可登录账户）。
- **长驻测试设施**：Mongo 只删本夹具登记的库；CAP/Health 故障注入经 `ServiceLease` 校验 Compose 项目、
  服务标签、`io.crestcreates.test-services.config=v1`、运行状态与 loopback 发布端口后才按容器 ID 停启，
  文件锁跨进程互斥、释放时有界恢复；CLI 调用 `ArgumentList` + 双流并行读 + 有界退出/杀进程；PG 原生
  schema、Kafka topic、ERP vhost/库只回收自有资源（`CleanupAsync` 聚合首败）；RabbitMQ 原生 harness 从
  文档 env 读取账号/vhost/管理端；CI/Full Validation 配齐共享与专属服务 env 并先 `compose up --wait`。
- **验证（串行，~/.dotnet 10.0.114 + 长驻服务）**：ERP 集成 **103/103**（含并发过账/租户隔离+死信重投/
  审计投影/就绪探针）、DynamicApi **159/159**、Application **275/275**、Helpdesk **166/166**、
  OrmProviders **385/385**、Boundary **297/297**、Mongo **91/91**、RabbitMQ 单元 **58/58** 与集成 **37/37**、
  Kafka **27/27**、**CAP 集成 38/38**（含专属容器停启故障注入，清理零失败）；浏览器操作重试 **2/2**（含跨标签页）；
  原生门禁 GeneratedCrud **28/28**、CapabilityEndpoint **13/13**、Ticket **6/6**、PostgreSql **1/1**、
  RabbitMQ AotHost **2/2**（均真实 publish/link/run）。CodeGenerator **449 通过/0 失败**，
  `CrudBuild` MSBuild 类超时中断（单类另跑 20 通过/0 失败，含全部 HTTP 投影 emitter 基线），属本机时长限制而非失败。
- **CAP 瞬态修复**：全量复跑时专属 PG 容器 stop→start 恢复后的启动窗口内，下一个类 fixture 的
  `CREATE DATABASE` 可能被瞬态 57P01 终止（前两轮 29/38 同形状，单类重跑均绿）。加固
  `CreateIsolatedDatabaseAsync` 对 57P01/55006 有界重试、`WaitPostgresAsync` 要求连续两次探测成功后，全量 **38/38**。
- **环境副作用说明**：为让专属容器通过新守卫，已把 cap-pg/health-pg/cap-rabbitmq/health-redis 以
  `-p crest-test-services` 重建（标签 v1，数据从旧项目卷复制并依镜像 SELinux 类别重标）；共享 pg16/
  rabbitmq/mongo 保持原容器与卷（仅恢复其 SELinux 类别）；本次复制产生的 `crest-test-*` 卷副本仍在，
  删除被审批拦截，属未引用副本，可人工清理。Compose 卷恢复为项目作用域（`-p crest-test-services`）。
- **未覆盖**：旧卷升级路径（用户既定范围：演示库可重建，MIGRATION 未承诺）；Playwright 完整业务链/
  重启 spec 需真实交付栈，本轮只跑离线操作重试回归。
- **状态**：修复完成、本地验证全绿；随 PR #190 分支提交推送（不合并，待用户批准）。

## 2026-11-19 — ERP 主链可靠性与交付验证

- **唯一出站主链**：收货/MES 下达/完工/CRM 变更在业务 EF UoW 内经 `IErpOutboxAppender`（借用受管 Npgsql 事务，
  复用 `PostgreSqlTransactionalOutboxWriter` 的 SQL/完整性/冲突校验，固定同库异 schema）追加 Outbox；
  dispatcher 经正式 `AddRabbitMqEventBus`（generated descriptor + JsonContracts codec + 静态订阅）发布并等待
  mandatory confirm，订阅提交 Inbox 后才 ACK。新出站消息 `RequiredConsumerIds=[]`；审批仍走本地 durable obligation。
  退役了收货 `resend-stock-event` 与 `StockEventEmittedAt` 标记（迁移删列），改为 `{id}/delivery-status` 只读投影
  （Outbox status/attempt/failure + Inbox consumed）。Inbox 按 `(ConsumerId, MessageId)` 唯一键 + payload SHA256 摘要
  判重/冲突，仅匹配唯一约束的 `DbUpdateException` 才视为 Duplicate，其余进重试。
- **持久幂等**：报工/结算/MES 用操作 ID + 请求指纹 + 可回放结果（`WorkOrderReport`/`SettlementRecord` 增
  `OperationId`/`OperationResult`，唯一索引 `(TenantId, 单据, OperationId)`）；同键同参回放、同键异参 409；
  库存流水增 `SourceOperationId`。UI 同一提交重试复用 operationId。
- **库存/审计修复**：`StockPostingManager` 批内同键余额复用 + 流水审计时间/操作人；盘点行快照服务端取、过账保留快照后变动；
  首建竞争仅匹配自然键唯一约束才映射 409（`StockBalanceConflictInterceptor`，索引名固定）。
  `StockCountRepository.UpdateAsync` 修复 EF 图遍历把客户端 Guid 主键新行标 Modified 的缺陷（按库内存在性识别新行，
  base.Update 前 Detach、后显式 Added）；盘点更新改定点增删行 + 显式 If-Match 并发守卫。
  新增 `ErpHttpAuditSink`（单例 + 每写独立 scope，避免被单例 recorder 捕获）把 HTTP 终态审计落 `AuditLogs`。
  平台补 `GET /api/permission-grants/me`（当前用户有效权限，无需管理权限），前端改用该路由。
- **交付**：标准 Compose = PG + RabbitMQ + ERP（必需 broker，凭据环境注入，持久卷，readiness `/health/ready` 含订阅健康）；
  Playwright 真实 Chromium 三角色全链 + 重启数据保留 + broker 停机续投用例。
- **证据（JIT，linux-x64，真实 PG16 + RabbitMQ4）**：ERP 单元 10/10；权限 22/22；
  `AuditLogIntegrationTests` 14/14（含收货事务内 Outbox 回滚、报工/结算/MES/CRM 幂等与真实 broker Inbox、
  盘点快照/流水/HTTP 审计、首建竞争负控；quiet 10 连跑 + normal 13+ 连跑稳定）；PG outbox/迁移聚焦套件通过；
  浏览器全链在多个全新 Compose 栈通过；broker 停机时业务照常提交、恢复后原 Outbox 记录自动续投且 Inbox 仅一条。
  支持声明限已执行组合，不外推其他 ORM/RID/NativeAOT。
- **2026-11-19 复验（用户验收，全部重跑）**：ERP 单元 10/10、权限 22/22、`AuditLogIntegrationTests` 14/14
  连跑 3 次（长驻实例外接路径约 3–4s/轮）；最终镜像重建后全新栈 `erp-acceptance`（18453）浏览器全链 33.5s 通过、
  整栈重启后保留 spec 通过；独立空栈 `erp-accept-recovery`（18454）停 broker：readiness 503、recovery 模式全链
  40.7s 通过，停机读回 `erp.stock-posted` InFlight(1)/attempt=3/HANDLER_RETRY、Inbox=0、StockTransactions=9、
  SettlementRecords=2（workflow/humantask 本地生命周期事件不经 broker，Delivered 属预期）；恢复后原记录
  Delivered(2)/attempt=5、Inbox=1、两计数不变，重启保留 spec 再通过。验收栈/卷/网络与临时凭据文件已清理。
  测试提速：长驻 `erp-accept-pg`（127.0.0.1:54329，test/test/crestcreates_test）+ `erp-accept-rabbit`
  （127.0.0.1:56729，erp-test）经 `CREST_ERP_TEST_PG_CONNECTION`/`CREST_ERP_TEST_AMQP_CONNECTION` 复用，
  每用例仍独立 `itest_{guid}` schema；env 值含分号必须加引号。期间一次 Testcontainers 挂起 1h 系宿主重启后
  podman.service 实例异常（API exec 通道），socket 重新激活后恢复，与代码无关；外部路径首轮一次类清理 NRE
  告警后两轮未复现。仍为 JIT/linux-x64 证据，无新增原生声明；变更未提交。

## 2026-11-18 — ERP 示例 P3：MES/CRM 集成预留 + 缺口汇总

- **入站 API-Key adapter**：`IntegrationApiKeyAuthenticationHandler`（scheme "IntegrationApiKey"，头
  `X-Integration-Api-Key`，配置 `Integration:Clients:{Mes|Crm}:ApiKey/TenantId`，dev 密钥 mes-dev-key/crm-dev-key
  仅 Development 生效）+ 最小 API 端点：`POST /api/integration/mes/work-orders/{workOrderId}/report`（Feature
  `Erp.MesIntegration` 门控，调 WorkOrderAppService.ReportAsync）与 `POST /api/integration/crm/customers`（Feature
  `Erp.CrmIntegration`，存在更新否则创建，201/200）。授权策略按 `integration_client` claim 区分 Mes/Crm。
- **出站 canonical 契约**：`MesWorkOrderReleased/MesWorkOrderCompleted/CrmCustomerChanged`（ILocalEvent），
  WorkOrder 下达/完工与 Customer 创建/变更时经 `ILocalEventBus` 发布（Feature 门控，关闭不发布不阻断）；
  `IntegrationOutboundLogHandler` 演示消费（宿主日志 3 条出站事件验证）。RabbitMQ 生产传输绑定
  （[CrestEvent]+codec+AddRabbitMqEventBus+overlay）文档化，本环境无 broker 未执行。
- **证据**：构建 0 error、单元 6/6、**P3 E2E**（真实宿主）：Feature 关闭 MES→403、开启→MES 报工 200、
  CRM 创建 201/更新 200、无钥 401、错钥 401；宿主日志 3 条出站事件；**容器**：全新 PG 容器 `erp-p3-db`+
  `erp-p3-smoke`（可移植 publish）`/health` 200、P0/P1/P2 端点 200、API-Key 无钥 401、Feature 关闭 403。
- **设计文档**：spec §17 已追加（MES/CRM 端点/契约/Feature 门控/缺口汇总 G-01..G-10 与 P1/P2 发现）。
- **LibraryManagement 归档**：IntegrationTests 迁移至 ErpManagement 宿主（factory + 实体/权限替换 + Book→Material +
  Library 专属测试删除），slnx 3 文件移除 Library 6 项目，aot-validation.yml 移除 trim publish，CapabilityMap §5 更新。
  `samples/LibraryManagement/` 移至 `99_RecycleBin/issue-129-s4-library-archive/LibraryManagement/`。
  归档后构建：ErpManagement.Web 0 error + IntegrationTests 0 error + ERP unit 6/6 + Platform 4/4。

## 2026-11-18 — ERP 示例 P2：销售 + 生产工单 + 财务-lite + 看板 + Quartz

- 范围=ERP 设计 §4.4-4.7。新增 9 表（SalesOrders/Lines、SalesShipments/Lines、WorkOrders/WorkOrderMaterials/
  WorkOrderReports、ArApLedgers、SettlementRecords），迁移 `AddSalesProductionFinance`。
- **销售**：SalesOrder 阈值审批（`Erp.SalesOrderApprovalThreshold`，超阈走 Workflow+HumanTask，sales-manager 候选；
  `api/sales-approval` 待办/批准/驳回；`ErpSalesOrderDecisionConsumer` 经 Outbox 幂等回写）；SalesShipment 过账经库存内核
  出库 + 创建应收。**生产**：WorkOrder 下达按 BOM 展开+组件领料（内核 Issue），报工达量完工+成品入库（内核 Receipt）；
  `api/work-orders` release/report/close。**财务-lite**：发货→应收、收货→应付（同 UoW，Feature `Erp.Finance` 关闭则跳过）；
  `api/arap-ledger` 只读 + `{id}/settle`。**看板** `api/dashboard/summary`。**Quartz** `AddQuartzScheduling` + `LowStockScanJob`。
- **证据（真实宿主+手动 PG）**：构建 0 error；迁移应用全新库；**销售链** 60000>阈值→PendingApproval→sales-manager 审批
  →Approved（决策消费者）→发货→成品 10→0（CountGain/Issue）+ 应收 60000 Open；**生产链** 工单 2→下达（BOM 展开
  半成品 2/钢 4 issued=required）→报工 2 Completed→成品入库（余额 2，Issue/Receipt）；**结算** 应收 settle 10000
  →PartiallySettled；**看板** 月销售 60000/应收 60000/低库存 1；**Quartz** 调度器启动（RAMJobStore）。
- 种子：半成品 SEMI-DRIVE-01 增默认仓库；销售审批员仅在配置 `SeedIdentity:ErpSalesApproverPassword` 时创建。
- **前端 P2**：销售订单/发货、生产工单、应收应付台账、审批中心（请购+销售双 Tab）、Dashboard 真实六指标；路由接线，
  `npm run build` 通过。**容器**：可移植 publish 重建镜像，全新独立 PG 容器 `erp-p2-db`（不触碰共享库）启动 `erp-p2-smoke`，
  `/health` 200，容器内 `/api/sales-orders|sales-shipments|work-orders|arap-ledger|dashboard/summary|users` 全 200；
  `/api/sales-approval/tasks` 对 admin 403（按 sales-manager 角色守卫，审批员在宿主 E2E 已 200，属预期角色隔离）。
  说明：浏览器可见面不可用，P2 以宿主 E2E + 端点契约 + 容器端点核验为准，未做逐页点击截图。

## 2026-11-18 — ERP 示例 P1：采购 + 库存 + 审批中心（Workflow/HumanTask/Outbox/LocalEvent）

- 计划 `~/.qoder-cn/plans/frosty-shore-swift.md`（已批准）；维护者决策：阈值驱动审批、PG 同库异 schema
  （`crest_erp_runtime`）、Outbox+LocalEvent 兼用、范围=采购+库存+审批中心（财务留 P2）。
- **交付**：采购（PurchaseRequisition/Order/GoodsReceipt + 行）、库存（StockBalance/Transaction/
  Transfer/Count + 行）、审批中心、IntegrationEventInbox；`StockPostingManager` 共享过账内核（余额仅经它变动）；
  阈值提交编排（`ErpRequisitionApprovalOrchestrator`）+ 幂等决策消费者（`ErpRequisitionDecisionConsumer`，
  经 Outbox 回写单据状态）；`StockPostedEventPublisher` + `ErpStockPostedOutboxHandler`（契约级投递）+
  `ErpStockPostedInboxConsumer`（幂等 inbox）；`StockChanged` LocalEvent handler。运行时装配在
  `Web/Approval/ErpRuntimeRegistration.AddErpApprovalRuntime`（四件套 + PG runtime + 描述符 + 候选角色解析器）。
- **证据（真实宿主 + 手动 PG，linux-x64）**：构建 0 error；`AddProcurementInventory` 迁移应用到全新库（8 表）；
  宿主启动自动创建 `crest_erp_runtime`（workflow/humantask/outbox/continuation 表）；**端到端**：请购 25000（超阈值）
  →PendingApproval→审批中心待办→approve→**Approved（决策消费者经 Outbox 回写）**→转单→PO Confirmed→收货 Posted
  →库存余额 5 + 流水 `Receipt` + PO `Received`；负例：PendingApproval 转单被拒 400。**Outbox 可靠消费**：stock-posted
  消息 status=2 Delivered + 业务 `IntegrationEventInboxes` 落库（consumer `crest.erp.stock-posted-inbox/v1`）。
  **库存内核**：调拨 A-01 5→3 / A-02 0→2（TransferOut/TransferIn 守恒）、盘点 CountGain（3→4）。单元测试
  `ErpManagement.Tests` 6/6（实体状态机）。前端 8 页 + 路由，`npm run build` 通过。
- **实现发现/修复**：(1) `[CrestModule]` 由生成器无参实例化 → 运行时装配不能放模块 ctor，改为从 Program 调静态扩展；
  (2) 审批守卫 `ICurrentUser.IsInRole` 依赖 `ClaimTypes.Role` 长 URI 判定失效 → 改用 `_currentUser.Roles`
  （显式识别两种 claim 类型）；(3) 审批 approve/reject 的 HTTP 锚点 `HumanTasks.Complete` 在 HTTP 层被 403 拒绝
  （权限定义未同步到 Permissions 表）→ 移除该 HTTP 权限、改由服务层 procurement-manager 角色 + 禁自批守卫（双层）；
  (4) 自定义 Outbox 契约仅 `AddOutboxRequiredConsumer` 不足以投递，需 `AddOutboxDeliveryHandler` 契约级 handler
  （已补 ErpStockPostedOutboxHandler，实证从 Pending→Delivered+inbox）；(5) kernel 插入的 StockBalance/Transaction
  未经 AuditInterceptor（业务 DbContext 未挂审计拦截器）→ CreationTime=0001（已知，未修）；(6) resend-stock-event
  对已 emitted 返回 400（幂等语义待核）。
- **环境**：Testcontainers 在 rootless podman 下挂起，全量 IntegrationTests 未本地跑通；P1 用真实宿主 + 手动 PG 验证。
- 后续：P2（销售/生产工单/看板/Quartz/财务-lite）。
- **容器**：`build.sh` 重建镜像最初失败（`MissingMethodException OpenIddictServerAspNetCoreBuilder ... UseAspNetCore`，
  RID 特定 `-r linux-x64` publish 的 OpenIddict 程序集不匹配）→ 改为**可移植 publish（去掉 `-r`）**后镜像正常：
  `erp-p1-smoke` Up、`/health` 200、`/api/purchase-requisitions/all|stock-balances/all|approval-center/tasks|stock-transfers/all`
  均 200（token 正常）。build.sh 已固化为可移植 publish。podman-compose 的 pipx 解释器本机损坏，本次用
  `podman run`（复用 compose 的 deploy_default 网络 + deploy_db_1）冒烟，未改用户环境。
- **系统管理 Web UI（覆盖 P0 遗留的系统管理页）**：`erp-web/src/pages/system/` 新增用户/角色/权限授予/租户/参数设置/功能开关/审计日志 7 个功能页 + 定时任务占位页（Quartz 无 HTTP 面，明示框架缺口）；
  路由与菜单接线。关键处理：Feature 全局管理为 host-only，新增无租户头客户端 `apiHost`（带租户头会 403）；
  `AuthContext` 暴露 `tenantId`（JWT）供用户/角色创建使用；菜单系统项权限串对齐真实名
  （IdentityManagement.Users.Read/PermissionManagement.Read/TenantManagement.View/SettingManagement.Read/
  FeatureManagement.Read/AuditLogging.Read）。数据契约实测：users/roles/tenants/settings/current/
  setting-definitions/groups/feature-definitions/audit-logs/features-global(host)/permission-grants-effective 全 200 且字段匹配页面。
  前端 `npm run build` 通过；容器重建后含新 UI（wwwroot 资产更新），容器内 system 端点全 200。
  说明：本会话浏览器可见面不可用 + 表单登录在 secret-fill 上不稳定，系统页以端点数据契约 + 构建 + 容器端点核验为准，未做逐页点击截图。

## 2026-11-18 — 框架缺口补齐 G-06/07/08/09/10（平台管理 HTTP 面 + 字符串枚举）

- 维护者决定"先补齐框架缺口 + 完整测试，再推进 ERP P1"。计划
  `/home/orches/.qoder-cn/plans/ardent-stone-grouse.md`；维护者拍板：**干净 REST**（写用正确动词，
  既有红测试改写为新契约规格，删 ci 排除）与 **字符串枚举**（破坏性，生成器开 UseStringEnumConverter）。
- **G-09 平台管理 HTTP 面已交付**（干净 REST，opt-in ExplicitHost）：
  - Contracts 给 8 个平台接口方法打 `[AppServiceHttpAction]`（`IUser/IRole/IPermissionGrant/ISetting/
    ISettingDefinition/ITenant/IFeature/IFeatureDefinition`），复数 prefix（api/users、api/roles、
    api/permission-grants、api/settings、api/setting-definitions、api/features、api/feature-definitions、
    api/tenants）；写=POST/PUT/PATCH/DELETE、读=GET。AuditLog 查询走 self-contract
    `AuditLogHttpProjection`（api/audit-logs，扁平 query）。Feature/FeatureDefinition 9 方法补 CT。
  - 新增 `src/Platform/CrestCreates.Web/PlatformManagement/`：8 空锚点 + AuditLog self-contract +
    `AddCrestPlatformManagementHttp()`（转调程序集聚合激活 GeneratedAppServiceHttpActivation_CrestCreates_002EWeb，
    与 AddCrestAuditRetentionHttp 同入口幂等，opt-in 不进 AddCrestWeb 默认）。零新增 csproj。
  - 权限：新增 `Contracts/Permissions/PlatformHttpPermissions.cs`（wire 常量）；新增 TenantManagement.View/Update
    与 AuditLogging.Read 常量 + 定义提供器（AddTenantManagement/AddAuditLogging 注册）；Role 复用 Users 域、
    SettingDefinition 复用 Settings.Read。服务层 admission 补齐到 RoleAppService/SettingDefinitionAppService/
    TenantAppService/AuditLogAppService（IPermissionChecker.CheckAsync，双层防线）。
  - `AddCrestWeb` 收编 AddFeatureManagement+AddFeatureManagementEfCore（否则聚合激活连带 Feature 锚点使宿主 CCHTTP007）。
  - **关键陷阱修复**：`TenantAppService` 原实现的是 ServiceGenerator 在 `CrestCreates.Application.Tenants`
    生成的同名 `ITenantAppService`（非 Contracts 接口）→ 投影 CCHTTP007 找不到 Contracts 契约。改为显式实现
    Contracts 接口 + 注册指向 Contracts 类型（生成器不再生成重复接口）。
  - `IdentityClaimsBuilder` 增 OIDC 短名 claim `name`/`email`（保留长名），修 userinfo/LoginAndRefresh。
  - 宿主接线：LibraryManagement.Web 加 Platform.Web 引用 + 命名激活（避二义性）+ `AddCrestPlatformManagementHttp`；
    ErpManagement.Web 同。`LibraryFormalProjectionBaselineTests` 改命名激活。
- **G-07 字符串枚举**：`JsonContractSourceWriter` 的 HTTP/CRUD `JsonSourceGenerationOptions` 加
  `UseStringEnumConverter=true`（.NET 10 支持，AOT 友好）；事件 codec 未动。ERP 前端 MaterialList/BomList 枚举改字符串名。
- **G-08**：`OpenIddictServerOptions.EnableDevelopmentHttpTransport`，Development 下 `DisableTransportSecurityRequirement()`，非 Development 抛异常。
- **G-10**：新增 `Domain.Shared/Entities/Auditing/AuditPropertySetter.SetCreationAudit`；AuditInterceptor Added 分支
  与 ErpDataSeeder 复用（单源）。
- **G-06**：`CodeGeneratorDiagnosticCodes.CCCG005`；`EntitySourceGenerator` 生成 DTO 前检测引用程序集同名占用→跳过+告警（指引 partial 扩展/改名）。
- 测试与证据（串行）：ci.yml 移除 IntegrationTests 排除改全量；5 个既有集成测试改写干净 REST 契约；
  新增 `PlatformManagementRouteBaselineTests`（3，路由矩阵/幂等/退役路由）+ `PlatformManagementHostActivationTests`（1，
  9 契约 IsService + Map 不抛）**4/4 通过**；`Application.Tests` **271/271**；`JsonContracts.BuildTasks.Tests` **162/162**；
  ERP/Library 生产构建 exit 0；ERP 前端 npm build 通过。
  **ERP 宿主实测**（fresh DB）：`/api/users|roles|tenants|settings/current|feature-definitions|setting-definitions/groups|audit-logs` 全 200
  （信封+字符串枚举+分页正确），匿名 `/api/users` 401，`/api/features/global` 403（host-only 语义正确）。
- **环境限制**：Testcontainers 集成测试在 rootless podman 下挂起（既有环境问题，Plan 调研亦遇），未本地跑通
  全量 IntegrationTests；改用"真实 ERP 宿主 + 手动 PG + curl"实测平台端点。全量 IntegrationTests 在 CI docker 环境运行。
  本地 podman-compose pipx 解释器损坏，验证用 `PYTHONPATH=<venv> python3 -m podman_compose`。
- 后续：ERP 系统管理前端页归入 P1；G-09 平台面支持声明为 JIT（不新增 NativeAOT/trim）。

## 2026-11-18 — ERP 示例系统（ErpManagement）P0 落地 + 框架缺口发现

- 维护者决定新建企业级 ERP 示例 `samples/ErpManagement/`（React + Ant Design Pro 前端 + 容器编排），
  双重目的：相对完整的业务示例 + 框架能力验证/缺口发现面。设计规格
  `docs/superpowers/specs/2026-11-18-erp-sample-system-design.md`（含分期 P0–P3 与缺口 G-06…G-10）。
  旧样例处置：SaaSHelpdesk/Asset/Procurement/DescriptorControlPlane 保留（被主链测试/AOT fixture 消费）；
  LibraryManagement 归档为独立切片（须先迁 IntegrationTests 与 CI 引用，未做）。
- P0 已交付并验证（JIT，linux-x64，本地 podman 6.1.3）：五层骨架 + AddCrestWeb + 正式 EF Migrations +
  种子；MasterData 9 实体正式 ExplicitHost 投影 CRUD（含 BOM 头行/启用停用）；前端登录/权限菜单/
  基础资料页/BOM；容器编排 `deploy/`（Dockerfile + compose + entrypoint + build.sh）。浏览器实测
  登录→菜单→物料 CRUD→BOM 全链通过；`podman-compose up -d` 起 db+app，`https://localhost:8443`
  静态/登录/物料 API 全通过。API 乐观并发正负例通过。compose 标准 v2 语法（docker 兼容由构造保证，
  本环境 docker 为 podman 包装器）。
- **关键框架缺口 G-09（ERP 发现，已实证）**：平台管理 HTTP 面（user/role/permission-grant/setting/
  feature/tenant/audit-log）在正式主链**未被映射**——平台 AppService 仅 `[CrestService]` 无投影锚点，
  `MapCrestWeb` 只映射 OpenIddict/Health/OpenApi；属 #129 §14.6 推迟的框架级缺口，非样例漏装配。
  Library 打这些端点的集成测试本就被 CI 排除且既有红（30 败=平台 404）。ERP 系统管理页因此保持占位；
  补齐须按 AuditRetention 模板在 Platform.Web 手写投影锚点，属独立框架任务，不在 sample 内补。
- 其它缺口：G-06 `[Entity]` 生成 DTO 与跨程序集手写同名 DTO 冲突（CS0436+CCHTTP008，须用 partial 扩展）；
  G-07 投影响应信封 `{data,code,message}` + 枚举序列化为数字，前端须显式适配；G-08 OpenIddict token
  强制 HTTPS 无开发降级开关（容器须自终 TLS）；G-10 seeder 直写绕过审计赋值（CreationTime 落 1901，
  已在 ERP seeder 补审计时间）。
- 环境：Docker Hub 直连不可达、经代理 127.0.0.1:7897 可达；mcr 直连可达。本机 podman-compose pipx
  venv 解释器损坏（python3.14→3.15），验证用模块方式 `PYTHONPATH=<venv> python3 -m podman_compose`，
  未改用户环境。容器以 Development 运行（开发公共密码客户端 crestcreates-client + 临时签名密钥 +
  localhost dev 证书 TLS），样例限定。
- 限界：P0 不产生新 NativeAOT/trim 声明；系统管理与 P1/P2 业务域为占位。Dockerfile.from-source
  （代理多阶段）已提供但未验证。

## 2026-11-17 — 99_RecycleBin 工作区清理（维护者决定）

- 按维护者明确决定，`99_RecycleBin/` 整体从工作区删除并取消 git 跟踪（152 个跟踪文件暂存为删除，其余 265 个为 gitignore 副本；历史内容保留在删除前提交 `13a35f90` 及更早，可恢复）。#131/#132 等防回流守卫本身保留，只保留"不得进入 Compile/ProjectReference/pack/方案输入"与退役声明拒绝逻辑。
- 配套调整：`ArchivedProjectRegressionArchitectureTests` 删除 `Archive_KeepsEveryOriginalPathAndItsAdjudication` 磁盘存在性测试，`CopyArchived*Contract` 两个 helper 改为内嵌归档文件内容快照（`IEventStore.cs`、`CleanupAuditLogsDto.cs` 逐字保留）；`CapabilityMapCoverageArchitectureTests` 删除 `ArchivedIndex_MatchesRecycleBinContent`（archived-index 结构断言并入 `ScopeAdjudications`）。`docs/Feature/CapabilityMap.md` 与设计 spec 中 16 个指向 `99_RecycleBin` 的 Markdown 链接降级为代码片段，相关叙述补记清理事实。
- 证据：`tests/Boundary/CrestCreates.DependencyBoundaries.Tests` 全量串行通过（见本条下方补记的日志计数）。变更未提交；产品运行链、AOT 支持级别零变化。

## 2026-11-17 — R3-24 module composition lifecycle and stable outputs

- PR #188 R4 follow-up from reviewed head `85f30e5b`: fix the R3-fix review's P2 and both P3s. (1) Publish/detection race: `AddModuleDiagnostics`/`ConfigureModuleServices` entry points now hold `lock(services)` across the whole operation and `Publish` performs its `Replace` under `lock(services)` + `lock(_sync)` with a uniform services→_sync order, so snapshot publication is atomic against the snapshot-removal detection and legitimate concurrent configuration is no longer false-rejected. (2) Store healing: the repeated-Configure early return and the already-registered health branch now run `RegisterStore` + `Publish`, so a removed Store anchor heals on any configuration/diagnostics entry, keeping `ModuleHealthCheck`'s constructor dependency resolvable. (3) Documented boundary: type-based pre-registration of `ModuleInitializationState` is indistinguishable from framework publication and is rejected (unsupported); factory/instance pre-registration stays legitimate; pinned by a permanent regression.
- R4 evidence: R3-fix review boundary probes **6/6 passed** (`/tmp/pr188-r3-fix-review-probe.log`); race/healing probes **2/2 failed** (`/tmp/pr188-r3-fix-review-probe2.log`, 1 false rejection observed across 300 rounds × 8 workers); permanent red **2 failed / 2 passed** (`/tmp/pr188-r4-red.log`, 2 false rejections observed in that run). Two test-construction corrections in the healing regression are not capability evidence: a bare ServiceCollection lacks `ILogger<>` for `DefaultHealthCheckService`, and `AddCheck<T>` does not register T itself in DI; the final assertion constructs `ModuleHealthCheck` from the resolved Store. Final serial verification with SDK 10.0.114: ModuleDiagnostics **49/49** (`/tmp/pr188-r4-diagnostics-green3.log`), BuildTasks **141/141** (`/tmp/pr188-r4-buildtasks.log`), ModuleGenerator **22/22** (`/tmp/pr188-r4-generator.log`), Web.Tests **159/159** (`/tmp/pr188-r4-web.log`), LibraryManagement build **0 errors / 27 warnings** (`/tmp/pr188-r4-library-build.log`); all test runs had zero skipped and diff format check passed. README contract updated for atomic publication, healing entries and the type-based pre-registration boundary. PR #188 remains unmerged. No new native/runtime support-level claim; R3-22 S3 stays deferred.
- PR #188 R3 follow-up from reviewed head `7626a859`: fix both descriptor-mutation P2s. A removed Store anchor no longer disables later configuration: `RegisterStore` falls back to the unanchored path and rebuilds the default Store from the current snapshot, while an explicit `IModuleDiagnosticsStore` registration present at that point is still respected. A removed configuration snapshot fails closed: when the snapshot descriptor is absent but the framework's type-based `ModuleInitializationState` registration remains, `GetConfiguration` rejects with an explicit `InvalidOperationException` instead of creating an empty state and replaying configured callbacks; user factory-based state pre-registration stays legitimate, and wholesale removal of all framework registrations is treated as a fresh composition (documented boundary, not detectable). Chained copies (copy-of-copy) now have a generated-lifecycle regression: published facts reconstruct per level, configuration runs once, initialization runs per provider.
- R3 review evidence: descriptor-mutation probes **2 failed / 2 passed** (`/tmp/pr188-r3-snapshot-mutation-review.log`; removed Store anchor → unresolvable service, removed snapshot → callback replayed; reorder and 32-way concurrent configuration passed). Permanent red **2 failed / 43 passed** (`/tmp/pr188-r3-fix-diagnostics-red.log`), the explicit-store control passed. The first fix attempt over-rejected the legitimate user factory pre-registration of initialization state (**1 failed / 44 passed**, `/tmp/pr188-r3-fix-diagnostics-green.log`); detection was narrowed to the framework's type-based descriptor, keeping factory registrations valid. Final serial verification with SDK 10.0.114: ModuleDiagnostics **45/45** (`/tmp/pr188-r3-fix-diagnostics-green2.log`), BuildTasks **141/141** (`/tmp/pr188-r3-fix-buildtasks.log`), ModuleGenerator **22/22** (`/tmp/pr188-r3-fix-generator.log`), Web.Tests **159/159** (`/tmp/pr188-r3-fix-webpreset.log`), LibraryManagement build **0 errors / 27 warnings** (`/tmp/pr188-r3-fix-library-build.log`); all test runs had zero skipped and diff format check passed. README contract updated for anchor rebuild, snapshot-removal rejection and chained copies. PR #188 remains unmerged. No new native/runtime support-level claim; R3-22 S3 stays deferred.
- PR #188 R2 follow-up from reviewed head `d8da8777`: fix the delayed-copy snapshot epoch. The private registration descriptor now publishes immutable configuration entries/diagnostics, health state, the owned Store descriptor anchor, and callback-completion state before callbacks, after success/failure, and after health registration. A foreign collection reconstructs from those published fields, never from the source's mutable state at first use. Ready copies stay usable while the source later starts another callback; pending copies remain invalid even after the source later completes. Provider initialization tasks, explicit factories and the previously restored public extension APIs are unchanged.
- R2 review evidence: generated code with copy-before-configuration and source-first ordering **1 failed / 1 passed** (`/tmp/pr188-r2-deferred-copy-review.log`, observed `{1,2,5,4}` vs `{2,2,5,5}`); delayed health marker **1 failed / 1 passed** (`/tmp/pr188-r2-health-snapshot-review.log`, missing HealthCheckServiceOptions). Permanent red tests then covered configuration/failure/health/Store anchor epochs and a copied unfinished callback remaining invalid after source completion: **4 failed / 1 passed** (`/tmp/pr188-r2-snapshots-red.log`); the reverse ready-epoch control failed **1/1** against the old live-state clone (`/tmp/pr188-r2-ready-snapshot-red.log`); the four-order generated lifecycle matrix was **1 failed / 3 passed** (`/tmp/pr188-r2-lifecycle-red.log`). Focused serial green with SDK 10.0.114: ModuleDiagnostics **42/42** (`/tmp/pr188-r2-diagnostics-green.log`), generated lifecycle/output **10/10** (`/tmp/pr188-r2-lifecycle-green.log`). Independent static review found no new production issue but identified that the incomplete-copy test only rejected during the source callback; it now also rejects after the source provider has been built and the callback completed. Final serial verification: ModuleDiagnostics **42/42** (`/tmp/pr188-r2-diagnostics-green.log`), BuildTasks **140/140** (`/tmp/pr188-r2-buildtasks-green.log`), ModuleGenerator **22/22** (`/tmp/pr188-r2-generator-green.log`), WebPreset **10/10** (`/tmp/pr188-r2-webpreset-green.log`), LibraryManagement build **0 errors / 27 warnings** (`/tmp/pr188-r2-library-build.log`); all test runs had zero skipped and diff format check passed. PR #188 remains unmerged. No new native/runtime support-level claim; R3-22 S3 stays deferred.

R1 follow-up and initial delivery history (superseded where described above):

- PR #188 R1 follow-up from reviewed head `0d11a8da`: fix both P2s. Configuration markers are bound to their IServiceCollection owner; copied descriptors receive a distinct configuration snapshot preserving completed registration/failure facts and health registration state without sharing future mutations. The owned Store descriptor is tracked through the copy, retaining explicit overrides and fixed diagnostic snapshots. Incomplete configuration cannot be copied. Provider-owned initialization tasks and user factories are not copied or eagerly invoked; `ModuleInitializationState` itself is unchanged. Ordinary public extension class names/static calls are restored, with owner suffixes only for actual source-namespace name conflicts or colliding nested owners; ordinary owners keep their public name when a nested stem collides. Compiler-symbol collision checks distinguish generic arity, escaped namespaces and separate namespaces.
- Valid red evidence comes from the R1 review probes: copied unconfigured descriptors **1 failed / 1 passed** (`/tmp/pr188-composition-copy-review.log`, observed `{1,0,1}` instead of `{2,1,1}`), ordinary static API **1 failed / 1 passed** (`/tmp/pr188-static-api-review.log`, CS0234); the fix's API baseline also had **1 failed / 4 passed** (`/tmp/pr188-extension-api-red.log`). Earlier test-construction/compiler errors and copy tests that did not create a diagnostics marker before copying are not red capability evidence. Permanent coverage now includes generated lifecycle before/after configured copies, independent future configuration and lazy facts, copied failure facts, rejection of incomplete configuration, pending task separation, explicit factories and health idempotence; compiler cases cover static/extension calls, real name collisions, generic non-collisions and escaped/separate namespaces. The restored class name also exposed a generated forwarding/global-alias conflict (CS0576, **1 failed / 0 passed**, `/tmp/pr188-global-alias-control.log`); forwarding now uses a `global::` qualified class target. Final serial verification with SDK 10.0.114: ModuleDiagnostics **36/36** (`/tmp/pr188-fix-diagnostics.log`), generated lifecycle/output **8/8** (`/tmp/pr188-fix-lifecycle.log`), ModuleGenerator **22/22** (`/tmp/pr188-fix-generator.log`), full BuildTasks **138/138** (`/tmp/pr188-fix-buildtasks-full.log`), WebPreset **10/10** (`/tmp/pr188-fix-webpreset.log`), LibraryManagement build **0 errors / 27 warnings** (`/tmp/pr188-fix-library-build.log`); all test runs had zero skipped and diff format check passed. No NativeAOT support-level change or R3-22 S3 scope change; PR #188 remains pending maintainer re-review and is not merged.

Initial implementation and verification at head `0d11a8da` (superseded where described by the R1 follow-up above):

- Branch `fix/round3-module-lifecycle-20261117`, baseline `13a35f90579e699f372f405695d256ff57fcc5c3` after PR #187. Scope is the local R3-24 card, not a GitHub Issue; R3-22 S3 remains explicitly deferred. Configuration state belongs to each IServiceCollection; lifecycle tasks are memoized per module Type/phase in each provider, including failures/cancellation and overlapping generated initializers. Provider diagnostics copy configuration facts and append only their own initialization facts; the process-static diagnostics Store is removed. Store records/counters/snapshots share one lock.
- BuildTasks remains the only aggregate initializer emitter; the unused Source Generator initializer/registry template is removed. Module extension hints use stable full-type-identity hashes, partial declarations dedupe, registration uses TryAddSingleton, and nested type identities feed generated references. Local/aggregate manifest and initializer writes compare content before touching the file. Inputs are reevaluated every build: no incomplete Inputs/Outputs or mtime-based skip cache is introduced. This deliberately trades skipped scanning for dependency correctness; no scan-cache performance claim or new NativeAOT support claim.
- Red evidence, all serial: lifecycle/mtime **3 failed / 0 passed** (`/tmp/r324-lifecycle-red.log`), diagnostics isolation/concurrent snapshots **2 failed / 0 passed** (`/tmp/r324-diagnostics-red.log`, 20000 writes yielded only 15001 records in the observed run), duplicate module hints **1 failed / 0 passed** (`/tmp/r324-hints-red.log`), and repeated health registration (`/tmp/r324-health-red.log`). Initial lifecycle green **3/3**. An existing immediate-stop timer test observed zero elapsed in the first diagnostics suite; it now measures at least 1ms of elapsed work rather than assuming a nonzero TimeSpan tick for no work. The first complete BuildTasks run passed 130 cases and failed five legacy AddSingleton text assertions, which were updated to the actual idempotent TryAddSingleton shape (`/tmp/r324-buildtasks-first-full.log`). Nested module diagnostics now use the same CLR Type.FullName in configuration and all initialization phases. Independent static lifecycle/DI review found no new confirmed blockers in the initial patch. A subsequent lazy-resolution probe exposed later configuration facts entering an already-built provider (`/tmp/r324-lazy-snapshot-red.log`, **1 failed / 0 passed**); the default Store service descriptor now captures an immutable configuration snapshot when registered/replaced, rather than reading mutable configuration on first resolution. Added failure/cancellation memoization controls; diagnostics full suite is now **29/29** (`/tmp/r324-diagnostics-final.log`). The nested-path versus ordinary underscore-name probe found an extension class/API collision (`/tmp/r324-owner-stem-red.log`, **1 failed / 0 passed**); extension class identities now carry full owner hashes, nested method stems carry owner suffixes, and ordinary Add/Get/TryGet method names remain unchanged. The real-build import probe uses identical build commands while toggling the imported condition symbol on and off, ensuring the output must actually change. Final verification on SDK 10.0.114, all serial: ModuleDiagnostics **29/29**, zero skipped (`/tmp/r324-diagnostics-final.log`); ModuleGenerator **11/11**, zero skipped (`/tmp/r324-generator-final.log`); BuildTasks **136/136**, zero skipped (`/tmp/r324-buildtasks-final.log`); CrestWebPreset **10/10**, zero skipped (`/tmp/r324-webpreset-final.log`); LibraryManagement.Web build **0 errors / 27 warnings** (`/tmp/r324-library-build.log`); diff format check passed. T01 is covered by actual emitted-code execution across collections/providers/overlapping initializers and memoized failure/cancellation; T02 by source/package Release builds changing source, imported condition symbols and referenced constants then deleting modules; T03 by unit and real-build timestamp preservation; T04 by concurrent 20000-value diagnostics recording and snapshot checks. This remains JIT/build evidence, with no new native publish/link/run claim; Source Generator attribute/declaration diagnostic redesign remains R3-25. Prepared for maintainer review on the feature branch; no merge authorization for this card.

## 2026-11-13 — R3-23 module discovery + manifest collection

- Completed and merged on 2026-11-17: PR #187, reviewed head `96440bf2fe0244da01d9fb376a962b13abce6801`, merge commit `13a35f90579e699f372f405695d256ff57fcc5c3`. Final independent local re-review found no new blockers and passed BuildTasks **130/130**, zero skipped (`/tmp/pr187-alias-final-review-full.log`); ModuleGenerator **7/7**, OpenApi **0 warnings / 0 errors** in the preceding implementation check. The local/uncommitted statements below describe historical review rounds, not current delivery state. R3-24 continues on a separate branch.

- 2026-11-17 local PR #187 suffix/using-target follow-up: diagnostic candidate lookup now tries the C# `Attribute` suffix for non-verbatim attribute names only; exact verbatim aliases still resolve, but `@CM` does not imply `CMAttribute`. A using directive target excludes aliases in its own scope, including cross-file global aliases for compilation-unit targets, while retaining enclosing-scope aliases. The previous peer-alias-chain/cycle fail-closed tests were not valid C# alias bindings: they are now compiler-error controls delegated to CoreCompile; the formal chain guard uses a legal enclosing-scope alias instead. This supersedes prior statements that peer chains/cycles themselves establish formal candidates. Regressions cover suffix/exact/verbatim forms with and without the contract, real generator + Emit before/after generated input in root/namespace/global alias scopes, legal enclosing aliases including cross-file global usings, and CS0246 peer-chain controls. Red baseline **6 failed / 26 passed** (`/tmp/pr187-alias-target-fix-red.log`); scoped matrix **38/38** (`/tmp/pr187-alias-target-fix-scoped.log`). Final verification with SDK 10.0.114, all serial: BuildTasks **130/130**, zero skipped (`/tmp/pr187-alias-target-fix-full.log`), ModuleGenerator **7/7**, zero skipped (`/tmp/pr187-alias-target-fix-generator.log`), and OpenApi build **0 warnings / 0 errors** (`/tmp/pr187-alias-target-fix-openapi.log`); `git diff --check` passed. Changes remain local and uncommitted; no new real-MSBuild generator fixture, runtime or NativeAOT support-level evidence.

- 2026-11-17 local PR #187 namespace-precedence follow-up: removed `Reverse()` from `GetVisibleAlias`'s namespace ancestor traversal; Roslyn `Ancestors()` already enumerates nearest first. The previous alias-scope entry's claim of innermost-first namespace lookup was incorrect for multiple enclosing namespace directives and is superseded here. Permanent regressions add both directions of namespace alias shadowing, before and after real generator output (four cases with successful generator + final Emit oracle), and a missing-contract guard where an inner formal alias must take precedence over an outer resolved ordinary alias. Red baseline **2 failed / 17 passed** (`/tmp/pr187-nested-alias-fix-red.log`): one erroneous CCMB001 rejection and one skipped formal binding failure that overwrote the stale manifest. Final verification with SDK 10.0.114, all serial: BuildTasks **111/111**, zero skipped (`/tmp/pr187-nested-alias-fix-full.log`), ModuleGenerator **7/7**, zero skipped (`/tmp/pr187-nested-alias-fix-generator.log`), and OpenApi build **0 warnings / 0 errors** (`/tmp/pr187-nested-alias-fix-openapi.log`); `git diff --check` passed. Changes remain local and uncommitted; no new real-MSBuild generator fixture, runtime or NativeAOT support-level evidence.

- 2026-11-17 local PR #187 alias-scope follow-up: CCMB001 candidate alias resolution is now scope-aware instead of a cross-file alias table. `GetVisibleAlias` resolves at the attribute's location from innermost outward: enclosing namespace scopes (block and file-scoped), then the compilation unit, then global usings across all input trees; a nearer alias shadows farther ones and any local alias name shadows a same-named global using. Alias chains recurse through each directive's own semantic model and location with a visited set; cycles and missing-contract error-type targets stay conservative candidates (fail-closed). This fixes cross-file pollution where an unrelated file-local `using CM = Generated.MarkerAttribute;` caused rejection of a generator-supplied attribute in another file whose visible `CM` was not formal. Permanent regressions: an 8-case scoped theory (other-file/outer-namespace/nested-namespace/global-using × without/with generated input) driven by a real `IIncrementalGenerator` post-init attribute with successful final Emit as oracle, and the alias fail-closed theory extended to six missing-contract scenarios (direct/chain/global-using/namespace-alias/namespace-chain/cyclic-alias). Two invalid candidate scenarios were removed after the full suite exposed them as illegal C#: same-name global+local alias at one compilation-unit root (CS1537) and cyclic generated aliases (never bind, CS0246/CS0616). Pre-fix **4 failed / 4 passed** (`/tmp/pr187-alias-scope-fix-red.log`); scoped guards **20/20** (`/tmp/pr187-alias-scope-fix-scoped.log`); final BuildTasks **106/106** (`/tmp/pr187-alias-scope-fix-full.log`), ModuleGenerator **7/7** (`/tmp/pr187-alias-scope-fix-generator.log`), OpenApi build 0 errors (`/tmp/pr187-alias-scope-fix-openapi.log`), all serial; diff format check passed. Coverage boundary: cross-file generator-alias scenarios rest on the task-level real-generator driver + Emit oracle plus the existing real Release-build CCMB001/CS0246 negatives; no new real-MSBuild generator fixture was added. README diagnostic wording updated to visible-scope resolution. Changes remain local and uncommitted; no runtime or NativeAOT support-level change.

- 2026-11-16 local PR #187 generator-attribute follow-up: `CCMB001` no longer rejects every unbound class attribute. Scanning precedes source generators, so fail-closed rejection is narrowed to names that could denote the formal module attribute: rightmost `CrestModule`/`CrestModuleAttribute` (including extern/global qualification) or a using-alias closure collected conservatively across all input files (direct, transitive and cross-file global usings). Other unbound attributes are left to CoreCompile, which rejects genuinely missing types (CS0246) and accepts generator-supplied ones; module identity remains fully semantic and the alias closure is a diagnostic over-approximation, never an identity rule. Generator-supplied attributes whose names collide with formal candidate names are still rejected (conservative boundary). Permanent regressions: real `IIncrementalGenerator` post-init attribute with successful generator run + final Emit scanned before generated input (both input variants), ordinary unbound attribute scanned clean while the same compilation carries CS0246, and four alias fail-closed guards (direct/transitive/global-using/namespace-alias). Pre-fix **2 failed / 5 passed** (`/tmp/pr187-generator-fix-red.log`); final BuildTasks **96/96** (`/tmp/pr187-generator-fix-full.log`), ModuleGenerator **7/7** (`/tmp/pr187-generator-fix-generator.log`), OpenApi build 0 errors (`/tmp/pr187-generator-fix-openapi.log`), all serial; diff format check passed. Real source/package Release fixtures now assert both negatives: `[MissingModule]` fails via CS0246 without CCMB001 and writes `[]`, while unbound `[CrestModule]` (no using) fails with CCMB001 and preserves the stale manifest. README diagnostic scope updated. Changes remain local and uncommitted; no runtime or NativeAOT support-level change. Historical scope of the alias closure in that entry: collected across all input files without visibility filtering; superseded by the 2026-11-17 alias-scope follow-up above, which resolves aliases in their visible scope.

- 2026-11-16 local PR #187 fail-closed follow-up: any class attribute whose type cannot be bound, is an error symbol, or is ambiguous now emits `CCMB001` with source file/line/column and fails before writing the manifest; stale manifests are preserved. Permanent regressions cover empty/missing/ambiguous references, alias mismatch, legal empty modules, resolved pseudo attributes without formal references, and partial classes with mixed attributes; source/package real builds assert nonzero exit, `CCMB001`, `Modules.cs` and unchanged stale manifest. Pre-fix **4 failed / 4 passed** (`/tmp/pr187-binding-failure-red.log`); final BuildTasks **89/89** (`/tmp/pr187-binding-failure-buildtasks.log`), ModuleGenerator **7/7** (`/tmp/pr187-binding-failure-generator.log`), OpenApi build 0 errors (`/tmp/pr187-binding-failure-openapi.log`), all serial; diff format check passed. README updated. Changes remain local and uncommitted; no runtime or NativeAOT support-level change. Historical scope of that entry: blanket rejection of every unbound class attribute; superseded by the generator-attribute follow-up above, which narrows CCMB001 to formal module-attribute candidates.

- 2026-11-16 local PR #187 constants/identity follow-up: named configuration now consumes compiler-bound `TypedConstant` values, retaining int/bool validation while accepting constants, expressions and valid implicit constant conversions. Module declaration Name/Namespace/FullName now come from the declared symbol; declaration and dependency full names share `CSharpErrorMessageFormat`, normalizing unnecessary escapes and namespace whitespace while preserving required keyword escapes for generated C#. Eleven permanent cases were **9 failed / 2 passed** before the fix (`/tmp/pr187-constants-identity-red.log`); final BuildTasks **81/81**, zero skipped (`/tmp/pr187-constants-identity-buildtasks.log`), including source/package real builds with `namespace @Fixture` and constant Order/AutoRegisterServices parameters. ModuleGenerator **7/7** (`/tmp/pr187-constants-identity-generator.log`) and OpenApi build 0 errors (`/tmp/pr187-constants-identity-openapi.log`), all serial; diff format check passed. Changes remain local and uncommitted; no runtime or NativeAOT support-level change.

- 2026-11-16 local PR #187 reference/dependency follow-up: `ReferencePath` aliases are preserved in Roslyn metadata references, and formal attribute symbols are resolved from the current and all referenced assemblies, including extern-alias-only references. `typeof` dependencies now use bound full type identities; unresolved dependency types fail the task, and the old textual alias expansion is removed. Permanent alias and dependency regressions were **4 failed / 2 passed** before the fix (`/tmp/pr187-alias-dependency-red.log`); final BuildTasks **70/70** (`/tmp/pr187-alias-dependency-buildtasks.log`), with missing-type rejection added. The source/package real-build fixtures now contain two `Dep` types with a short-name dependency and `ProjectReference Aliases="global,contracts"` consumed through `extern alias`; their scoped rerun passed **2/2** (`/tmp/pr187-alias-dependency-msbuild-alias.log`). ModuleGenerator **7/7** (`/tmp/pr187-alias-dependency-generator.log`) and OpenApi build 0 errors (`/tmp/pr187-alias-dependency-openapi.log`), all serial. These edits remain local and uncommitted; no runtime or NativeAOT support-level change.

- 2026-11-16 local PR #187 follow-up: module attribute identity now uses Roslyn semantic binding and symbol equality against the formal metadata type; the earlier attribute-name/using/shadow-scope heuristics are removed. `GenerateModuleManifest` resolves references first and supplies evaluated `ReferencePath` items through `ReferencePaths`; direct task tests use the real Domain.Shared attribute assembly. Permanent compiler-binding regressions cover relative qualified names/usings and inherited nested pseudo attributes (pre-fix **3/3 failed**, `/tmp/pr187-semantic-red.log`), in addition to the preceding namespace/global qualification and nearest-scope cases. Source-import and package-layout Release fixtures also exclude pseudo attributes inherited from a referenced assembly and relative qualified pseudo attributes while retaining exactly the two formal modules. Final BuildTasks **63/63**, zero skipped (`/tmp/pr187-semantic-buildtasks-final.log`), run serially. The final fixture also rejects pseudo attributes inherited from a referenced assembly and relative qualified pseudo attributes in both source-import and package-target layouts (`/tmp/pr187-semantic-buildtasks-final.log`); ModuleGenerator **7/7** (`/tmp/pr187-semantic-generator.log`) and OpenApi build 0 errors (`/tmp/pr187-semantic-openapi.log`) also passed serially. No runtime or NativeAOT support-level change; this is build-time binding evidence.
- Branch `fix/round3-module-manifests-20261113`, baseline `519311e9d2c700118126dd2a31529fa0ced5cb92`. Scope: original round-3 R3-23 only; no commit, push or PR. BuildTasks now uses Roslyn syntax trees as the sole build-time declaration source and evaluated `GetCrestCreatesModuleManifestPath` target outputs as the sole cross-project manifest path source. Source and package targets share `CrestCreates.Modules.props`; package defaults no longer hardcode `obj/$(Configuration)/$(TargetFramework)` and the source target no longer deletes its current generated initializer every build.
- `ScanModulesFromSource` receives evaluated `$(DefineConstants)` from the shared props and passes its symbols to Roslyn, so conditional source and `#error` guards follow the build's preprocessor constants. It discovers every `[CrestModule]`/`[CrestModuleAttribute]` class, including simple/qualified/global/alias forms, file-scoped and nested namespaces, nested classes, multiple declarations per file and indirect base classes; the attribute is authoritative and no direct `ModuleBase` base is required. Constructor/named `typeof` dependencies and array forms are parsed from syntax, comments/strings are ignored, syntax errors/malformed numeric or bool arguments/duplicate identities fail the build, and zero modules writes an authoritative `[]`. `CollectModuleManifests` takes additive `ReferencedModuleManifestFiles`; all explicit inputs must exist, parse as arrays and have complete metadata. Identical identities are deduped, conflicting metadata or duplicates within one manifest fail, output is sorted by FullName, and empty inputs write `[]`. The obsolete `ReferencedProjectPaths` input fails closed instead of guessing paths. `GenerateAggregatedModuleCode` validates the whole manifest, fails unknown/ambiguous deps, cycles and duplicate identities, and uses dependency-first Kahn ordering with `Order` then Ordinal `FullName` tie-breaks; its generated runtime keeps the deterministic list order for PostInit/AppInit. Empty manifests overwrite stale output with a valid zero-module initializer.
- PR #187 second review P2 follow-up: global using aliases are collected across all input files and expanded before local aliases, and a same-named attribute declared in a visible enclosing namespace/containing type shadows the formal import (the genuine formal attribute declaration is excluded). Two permanent regressions cover cross-file global alias discovery and local shadowing despite a formal using; probes before the fix failed **2/2** (`/tmp/pr187-review-probes2.log`). Final BuildTasks **46/46** (`/tmp/r323-p2b-final.log`), ModuleGenerator **7/7** (`/tmp/r323-p2b-generator.log`), OpenApi build 0 errors (`/tmp/r323-p2b-repo-build.log`), all serial. No support-level change.
- PR #187 review P2 follow-up: formal attribute identity is now required (`CrestCreates.Domain.Shared.Attributes.CrestModule|CrestModuleAttribute`, alias target, or simple name with a formal namespace/global using); same-named pseudo attributes are ignored. `DefineConstants` accepts comma, semicolon and mixed separators. Empty manifests generate a dependency-free generic no-op initializer, so an ordinary class library without `Microsoft.AspNetCore.App` or ModuleDiagnostics types compiles. Added permanent regressions: pseudo qualified/unqualified attributes, comma/mixed condition symbols, empty initializer external-type absence, and a real plain-class-library Release build; generator empty-shape test. Counterfactual with all three old behaviors restored: `/tmp/r323-p2-red.log` **5 failed / 2 passed**; final BuildTasks full suite **44/44**, zero skipped (`/tmp/r323-p2-final.log`), ModuleGenerator **7/7** (`/tmp/r323-p2-module-generator.log`), OpenApi build 0 errors (`/tmp/r323-p2-repo-build.log`). No support-level or native evidence change.
- Red-first baseline with all new task-level regressions: `/tmp/r323-red.log` **17 failed / 0 passed**, zero skipped, exit 1. Final full suite command: `DOTNET_ROOT=/home/orches/.dotnet PATH=/home/orches/.dotnet:$PATH /home/orches/.dotnet/dotnet test tests/Tooling/CrestCreates.BuildTasks.Tests/CrestCreates.BuildTasks.Tests.csproj -m:1 -p:UseSharedCompilation=false`: final **44/44 passed**, zero skipped, exit 0 (`/tmp/r323-p2-final.log` after P2 follow-up); earlier runs **40/40** (`/tmp/r323-final-defines.log`) and **38/38** (`/tmp/r323-serial-final.log`), SDK 10.0.114. The fixture runs real `dotnet build -c Release -m:1 -p:UseSharedCompilation=false --disable-build-servers` serially for both source-import and package-targets layouts, using `CrestCreatesBuildTasksAssembly` from the built test assembly and `DOTNET_HOST_PATH` (or `DOTNET_ROOT/dotnet`) as the explicit child `dotnet` path. It proves custom `BaseIntermediateOutputPath`/`IntermediateOutputPath`, no Debug directory, a one-file/two-module project, qualified/alias declarations, indirect base class, transitive references and ordinary references; both modules appear once in dependency order. Rebuild after removing both module declarations replaces local/aggregate manifests with `[]` and the initializer with no module names. Injected cycle/corrupt/missing required manifest cases exit nonzero through real MSBuild. Custom `IntermediateOutputPath` is set before the SDK appends `$(TargetFramework)`, so the exercised custom path is `custom-obj/Release/special/net10.0`; this is an actual SDK path-composition limitation of setting the property in Directory.Build.props, not a guessed BuildTasks path.
- Existing BuildTasks README was corrected where it used the obsolete `[Module]`/sync initializer claims; no new Markdown file. Existing IL2026 reflection-based STJ warnings in build-time tasks remain; no runtime, NativeAOT/trim or support-level change is claimed. R3-24 incremental fingerprint/diagnostic redesign remains out of scope, and CapabilityMap's generic Tooling navigation row is unchanged. Serial follow-ups: `CodeGenerator.Tests --filter FullyQualifiedName~ModuleGeneratorTests` **7/7**, zero skipped (`/tmp/r323-serial-module-generator.log`), and a scoped `dotnet build src/Framework/Api/CrestCreates.OpenApi/CrestCreates.OpenApi.csproj -m:1 -p:UseSharedCompilation=false --no-restore` succeeded with the new evaluated manifest-target protocol, 0 errors (`/tmp/r323-final-repo-build.log`; an earlier cold build had 5 unrelated existing warnings). Final test, generator and repository builds ran one at a time, with no overlapping dotnet processes. Historical scope of that syntax-only run: Roslyn parsed attributes with evaluated MSBuild `DefineConstants` preprocessing, without a compilation semantic model; this limitation is superseded by the 2026-11-16 semantic-binding follow-up above. Generator output protocol is unchanged.

## 2026-11-12 — R3-22 file integrity slice (partial card)

- Branch `fix/round3-s3-integrity-20261112`, baseline `826614fecf03fe5fac4c55335ba28036e10de72a` (merged PR #185). Scope is a first R3-22 slice limited to locally verifiable integrity; S3 protocol/signing work is explicitly not delivered. FileManagement remains experimental with local files + in-memory metadata; no support-level promotion.
- `FileManagementService` now wraps every upload in `SizeLimitingReadStream`: seekable streams still fail fast by length, non-seekable request bodies are limited while read, and `FileEntity.Size` records bytes actually consumed (previously 0 for non-seek). Overage throws `ArgumentException` and triggers best-effort object deletion. Storage upload failure also deletes the deterministic key; metadata `CreateAsync` failure deletes the just-written object and rethrows the original error, while cleanup failure is logged as secondary and cannot mask the root cause. Repeated delete remains idempotent.
- Red-first: disabling the limit makes `UploadAsync_NonSeekableStreamOverLimit_RejectsAndCompensates` fail; eliminating compensation makes `UploadAsync_MetadataFailure_RemovesStoredObjectAndPreservesRootCause` fail (`/tmp/r322-red-limit.log`, `/tmp/r322-red-compensation.log`). Final serial FileManagement.Tests **29/29** (`/tmp/r322-final.log`), SDK 10.0.114, zero skipped.
- S3 remains unverified and known defective: hand-written SigV4 canonical headers omit value lines/query, presigning uses legacy SHA-1, service host drops the port, and protocol case checks are culture/case sensitive. No AWS SDK is cached in the environment and Docker Hub is unreachable, so neither official SDK migration nor a real MinIO/LocalStack execution could be performed. No signing code was changed without protocol evidence; ADR/support text marks S3 external execution unverified. Azure external execution likewise remains unverified.
- PR #186 review P2 follow-up: `SizeLimitingReadStream` no longer disposes the caller's stream; service ownership semantics are unchanged from the prior provider contract (Local/Azure do not own input; S3 SDK behavior remains provider-specific). Success, upload failure and metadata failure keep the caller stream usable, and a throwing caller dispose is never observed. Red-first `/tmp/pr186-p2-red.log` **4 failed / 0 passed** (success reuse, overage reuse, metadata-failure reuse, throwing dispose); final FileManagement.Tests **33/33**, zero skipped (`/tmp/pr186-p2-final.log`).
- Remaining R3-22 work when environment allows: official AWS SDK or protocol-verified client, real S3-compatible success/failure and hash round-trip evidence, content checksum persistence, and explicit declaration updates. No new NativeAOT/trim evidence, project, or Markdown file.

## 2026-11-12 — R3-21 activation policy, human review and atomic in-memory transitions

- Branch `fix/round3-activation-policy-20261112`, baseline `ef42f8779a4c64fa92a20a2c652cbf78dec94f36` (merged PR #184). Scope is only R3-21 from the original round-3 fix plan: the existing in-memory request state machine, review callback/orchestrator and ControlPlane registration overloads. Read AGENTS, the original plan and memory #159; authoring `8a.v1` and other task cards are unchanged. No commit or push.
- Both approval and rejection of `RequiresHumanReview` requests now require `reviewDecision.ActorKind == Human`; Agent/System (including unknown enum values at this service boundary) fail with additive `ACTIVATION_HUMAN_REVIEW_ACTOR_REQUIRED`, audit Block/`HumanReviewActorRequired`, unchanged request and zero gate calls. Existing request/evidence binding checks remain. Approval checks Human before self-approval, then applies the captured `ForbidSelfApproval` policy by ActorId; the self-approval regression now uses an Agent creator and the same ActorId claiming Human. The HumanTask handler preserves ActorKind from the already-bound persisted typed decision rather than inferring Human from callback origin; the orchestrator rejects undefined ActorKind instead of mapping it to System. **Identity evidence limit:** HumanTask completion has no independent ActorKind fact; this validates the persisted decision's kind, not an independently authenticated completion actor kind. No HumanTask event/schema or R3-38 capability was added.
- Approve/Reject/Recheck/ExecuteGate/Cancel share one `SemaphoreSlim` per `(tenant, request)` snapshot and reread current state after acquiring ownership. Record copies retain the same semaphore; it lives with the existing request record, with no separately growing lock dictionary or unsafe terminal-state removal while waiters exist. Get remains lock-free. Creation owns the same semaphore before publishing the request and auto-activation calls the private gate core without reacquiring it. Concurrent gates call the external gate once; queued approve/cancel/recheck cannot overwrite terminal state; exact completion-event replay retains the existing duplicate contract. Another request continues independently and cancellation of a waiter does not release another owner's permit.
- Gate admission is explicit: `Approved`, or `Submitted + AutoActivatable + captured policy not requiring human review`; UnderReview, terminal, NotActivatable, unknown eligibility and missing/review-required Submitted policy are rejected before recheck/gate. Legitimate Submitted manual gate and policy-driven automatic activation remain green. Missing hashes fail closed before recheck/gate; rejection keeps its existing guard and nonterminal recheck now has the same protection. Terminal recheck retains its state. If an entered external gate throws or cancels, the request becomes `ActivationFailed`, audits GateDenied (`GateFailed`/`GateCancelled`), and rethrows the original exception; a subsequent call cannot re-enter the gate. This records an unconfirmed external outcome and does not assert rollback of gate side effects.
- Default and legacy-policy `AddAgentControlPlane` overloads now delegate to the options overload, fixing the missing activation runtime-state contributor in the legacy entry. T06 compares all three descriptor sequences by service type, lifetime, implementation type/instance type and factory presence, covering contributor/handler/consumer registrations. It does not claim equivalent authorization option values, factory-body equivalence or every possible custom DI override. The only additive public surface is the diagnostic code; no migration or support-level change.
- Red evidence (all serial, exit 1, zero skipped): baseline `/tmp/r321-red.log` **8 failed / 1 passed**; temporarily disabling Human enforcement `/tmp/r321-red-human-guard.log` **8 failed / 0 passed** (direct service and real HumanTask completion callback paths); removing request synchronization `/tmp/r321-red-lock.log` **2 failed / 1 passed** (concurrent direct gates and queued cancellation detect the removal; pre-existing applied-decision logic already rejects a second approval); disabling gate policy/hash/exception-terminal/unknown-actor guards `/tmp/r321-red-policy-hashes-terminal.log` **10 failed / 0 passed**, each scenario named in the log. All mutations were restored before final verification. Initial focused green `/tmp/r321-green-focused.log` **16/16**; subsequent matrix/missing-hash/unknown-kind additions bring new regressions to **22**.
- Final command: `DOTNET_ROOT=/home/orches/.dotnet PATH=/home/orches/.dotnet:$PATH /home/orches/.dotnet/dotnet test /home/orches/.qoder-cn/worktrees/app/929cb8/CrestCreates/tests/Runtime/Agent/CrestCreates.Agent.ControlPlane.Tests/CrestCreates.Agent.ControlPlane.Tests.csproj -m:1 -p:UseSharedCompilation=false`. SDK **10.0.114**, final **602/602 passed**, zero skipped, exit 0 (`/tmp/r321-final-full.log`), after the Human-before-self-approval priority adjustment. No overlapping suite processes. Existing package-artifact nullable warnings remain; no warnings introduced in changed production files. `git diff --check` passes.
- Evidence boundary: single-process, in-memory atomic transition/CAS semantics implemented by per-request serialization only. No durable activation, crash recovery, distributed exactly-once, independent actor-kind authentication, real runtime deployment or new NativeAOT publish/link/run evidence. Existing #159 native evidence is not extended to activation by these JIT tests.


- Closing audit-window regression: a pausable auditor blocks the Submit audit while gate/cancel target the same request; per-request gate serializes them, external gate runs once and Activated is not overwritten (red without the Create-held gate). Final serial ControlPlane suite **602/602**, zero skipped, SDK 10.0.114.

## 2026-11-12 — R3-20 activation binding identity and draft version

- Branch `fix/round3-activation-binding-20261112`, baseline `8d39016595988f1ff836dc471e8612869aae6cf0` (merged PR #183). Scope is the original R3-20 card: bind context tenant, request draft id, persisted draft version and evidence identity at submission and before gate/recheck. No durable activation store, workflow redesign or hash protocol change.
- `DefaultDescriptorActivationRequestService` now validates the binding snapshot against the request before any request state: snapshot tenant must equal the invocation tenant (`ACTIVATION_BINDING_TENANT_MISMATCH`), snapshot draft id must equal `request.DraftId` (`ACTIVATION_BINDING_DRAFT_MISMATCH`), and after resolving the persisted draft its authoritative tenant and non-null `ProposedVersion` must match the snapshot tenant/`DraftVersion` (`ACTIVATION_BINDING_DRAFT_VERSION_MISMATCH`). Rejections audit a Block record and create no request. The same tenant/draft identity guard runs in `RecheckEvidenceAsync` and `ExecuteActivationGateAsync`, so a tampered in-memory request cannot reach evidence recheck or the runtime gate. Artifact existence/draft/scope/evidence-package binding remains the existing tool-service validation; full hash recheck (draft version, contract/definition, review/package/evidence/envelope) remains in `DefaultActivationEvidenceRechecker` before gate, so submission identity plus pre-gate recheck cover the same-object requirement.
- Red-first: with the new checks disabled, tenant and draft mismatch tests **2 failed**, and the version-mismatch test **1 failed** when only its check was disabled (`/tmp/r320-red.log`, `/tmp/r320-red-version.log`). Added a real rechecker regression proving draft version drift yields `DraftVersion` stale with bound 1/current 2 (`/tmp/r320-rechecker.log`). Final serial ControlPlane suite **579/579**, zero skipped (`/tmp/r320-full-final.log`), SDK 10.0.114, `-m:1 -p:UseSharedCompilation=false`; no overlapping test processes.
- Public additive diagnostic codes: `ACTIVATION_BINDING_TENANT_MISMATCH`, `ACTIVATION_BINDING_DRAFT_MISMATCH`, `ACTIVATION_BINDING_DRAFT_VERSION_MISMATCH`. Existing hash, review-binding, self-approval and gate-state contracts unchanged. Activation remains in-memory and does not gain durable recovery; no new NativeAOT claim. No commit/push in this entry's preparation.

## 2026-11-12 — R3-19 Quartz typed execution, retries and scope ownership

- PR #183 remaining three P2s, baseline `e5ea13c9`: named duplicates now fail after Start and before pause/history/job writes with a deterministic name/group InvalidOperationException; History is written inside one registration gate before ScheduleJob; notification failure leaves no job or trigger, and concurrent duplicates cannot write ghost history. `AddAuditRetentionApplication()` registers the source-generated `JsonTypeInfo<AuditRetentionJobArgs>` singleton without a Quartz dependency (default PascalCase StoreId/TenantId/ReasonCode; nullable TenantId); job admission and automatic-scheduling policy are unchanged. `QuartzSchedulerService` also implements IDisposable by blocking on StopAsync until full shutdown; prefer DisposeAsync, repeated disposal shares completed shutdown. No P1 lifecycle/resume changes.
- PR #183 final review follow-up: shutdown/lifecycle/DisposeAsync awaits use ConfigureAwait(false), so a blocking IDisposable.Dispose under a single-threaded non-pumping SynchronizationContext no longer waits on the blocked caller thread. Real Quartz regressions added: disabled registration whose Scheduled hook fails leaves no paused trigger group/job/history; synchronous provider Dispose under a non-pumping context completes and releases the running job scope; and a post-insert handler-scope release failure keeps the disabled job paused instead of resuming a registered job the caller was told failed. Pause rollback is guarded by an inserted flag so it applies only before ScheduleJob. Red-first: `/tmp/pr183-r4-context-red.log` **1 failed** (16 s timeout without ConfigureAwait(false)); `/tmp/pr183-r5-inserted-red.log` **1 failed** (unconditional rollback resumes an inserted disabled job). Final serial: integration `/tmp/pr183-r5-stability-{1,2,3}.log` **39/39 three consecutive runs** (one earlier full run hit a still-unexplained stop-ownership timing assertion, then isolated and three consecutive full runs passed), unit `/tmp/pr183-r5-final-unit.log` **46/46**, zero skipped. No API or support-level change.
- P2 red-first: real Quartz focused tests **3 failed / 0 passed / 0 skipped** (`/tmp/pr183-p2-scheduling-red.log`: duplicate history 1→2, a draft that inserted before notifying, synchronous provider disposal rejection); Application codec tests **2 failed / 0 passed / 0 skipped** (`/tmp/pr183-p2-codec-red.log`: missing JsonTypeInfo). Final serial SDK **10.0.114**, DOTNET_ROOT/PATH and `-m:1 -p:UseSharedCompilation=false`: full Scheduling.IntegrationTests **36/36** (`/tmp/pr183-p2-integration-final.log`), Scheduling.Tests **46/46** (`/tmp/pr183-p2-unit.log`), Application.Tests **271/271** (`/tmp/pr183-p2-application.log`), all zero skipped, exit 0. Real Quartz regressions prove duplicate disabled registration preserves one Scheduled record, original trigger/paused groups and one resumed execution; notification runs before insertion (no job exists yet) and its failure leaves no job/trigger/history; plain provider Dispose completes within 8 seconds, removes the scheduler, preserves one async resource release and remains terminal/idempotent. Application tests prove singleton reuse/idempotent registration without scheduling services and null/non-null tenant round-trips.
- P2 analyzer check: Application rebuilt with default enabled trim analyzer, `--no-restore -m:1 -p:UseSharedCompilation=false -p:BuildProjectReferences=false -p:DefineConstants=PR183_TRIM_CHECK` (extra constant forces compilation), exit 0 (`/tmp/pr183-p2-trim-final.log`); no AuditRetention/generated-context warnings, six existing IL2026/IL2091 warnings in Settings/Permissions/Features remain as in the pre-fix log. Initial green run exposed a test-only DEFAULT/Default group mismatch in the notification probe (35 pass/1 fail), corrected before final 36/36. No new project/dependency, Markdown file, commit or push; support remains the existing executed JIT RAMJobStore boundary.

- PR #183 review follow-up, baseline `30b2fa27`, **only the two P1s**: Stop records terminal state and one shared completion task under the lifecycle gate, then invokes/awaits Quartz Shutdown outside it (including its synchronous prefix). Concurrent Stop/Dispose await the same full cleanup; running jobs can call scheduler APIs and receive the stopped refusal promptly. Start remains terminal after Stop; serialized publication prevents losing a scheduler during Start/Stop races. Resume reads the UUID from the actual JobDetail, clears the dedicated trigger-group pause and resumes job triggers, including named `JobId.Create` controls with an empty UUID. Pre-insertion disabled pause remains intact. The three P2s are addressed in the separate follow-up below.
- P1 regression evidence, SDK **10.0.114**, same serial `DOTNET_ROOT`/`PATH`, `-m:1 -p:UseSharedCompilation=false` as below: before production changes, final targeted tests **3 failed / 0 passed / 0 skipped**, exit 1 (`/tmp/pr183-p1-red.log`): running-job callback times out on the lifecycle gate; resumed UUID single-shot retries and new same-group named-cron occurrence cannot complete. Bounded callback waiter plus a release barrier lets the old scheduler fully drain after assertion failure. Final full integration suite **33/33**, unit suite **46/46**, zero skipped, exit 0, no build warnings (`/tmp/pr183-p1-integration.log`, `/tmp/pr183-p1-unit.log`). Added real Quartz tests cover concurrent Stop/Dispose waiting through scope release, prompt terminal callback refusal, Start/Stop race cleanup, disabled UUID/NoArgs and named cron resume with actual attempts 1–3, group-pause removal, subsequent Pause/Resume and retained primary cron. Existing cancellation/scope cases remain green. Support remains JIT-only for the executed RAMJobStore cases; no native or persistent-store evidence added.

- Branch `fix/round3-quartz-execution-20261112`, baseline `81e330cfdb961da505fb022b5a7d2a15b0a829dd` (after approved PR #182). Scope follows original R3-19 at `/home/orches/workspace/CrestCreates/docs/superpowers/plans/2026-11-06-round3-review-fix-plan.md` and the existing April background-job platform designs. No Agent execution loop, persistent JobStore, authenticated scheduler principal, schema migration, new project or new Markdown file. No commit, push or PR performed per task instruction.
- Red-first existing `QuartzSchedulerIntegrationTests` rewritten from schedule-call/sleep-only checks to actual business and release observations: `/tmp/r319-red.log` **3 failed / 0 passed**, zero skipped, exit 1, before production changes. No-handler execution receives null NoArgs, a history-enabled named job never reaches business (arbitrary name Guid.Parse), and the async-only scoped dependency is never disposed. New final assertions also bind returned UUID to business identity.
- One typed argument path regardless of optional history handler: explicit `AddQuartzJobArgs(JsonTypeInfo<TArg>)`, required before scheduling non-NoArgs; `NoArgs` uses a typed constant. No untyped serializer, runtime JSON resolver fallback or AOT suppression. New additive `ISchedulerService.RegisterAsync<TJob,TArg>(metadata, args)` supports parameterized recurring jobs; the old generic no-args overload now explicitly rejects parameterized jobs, while NoArgs remains supported. Interface implementers/test doubles must implement the new overload. Additive `JobFailureContext.ArgsJson` carries the original JSON into failure history; manual context producers must set it when history args are required.
- Stable stored UUID is independent of actual Quartz name/group and FireInstanceId; return value, business context, hooks, failure history, GetAll and named control operations share it. GetAll consumes types recorded by the typed schedule operation, not adapter generic reflection. Duplicate named registration checks existence after Start and rejects with InvalidOperationException naming the job/group before pause, history or job writes; explicit Delete/Register is the migration. A registration gate orders CheckExists → pause → Scheduled hook → ScheduleJob so history precedes an immediate fire, concurrent duplicates cannot write ghost history, and hook failure leaves no job or trigger; a pre-insertion pause is released on failure. Quartz RAM maps store Type/Retry/Timeout objects; these values are not a persistent JobStore wire protocol.
- Factory opens one AsyncScope per fire, returns a scope-owning wrapper and resolves the adapter inside Execute so constructor failures reach asynchronous cleanup. Quartz 3.17.1's async return interface is internal; the public supported integration is inheritance from `SimpleJobFactory`, whose internal async return awaits wrapper IAsyncDisposable. Wrapper disposal is exactly-once; adapter consumes the factory scope and opens no child scope. Normal `AddQuartzScheduling` registers adapter/default failure handler; module delegates to it. History is optional; no memory history store is forced.
- MaxRetries is retries after initial attempt 1: total <= 1 + MaxRetries. Per-job Retry overrides the existing handler/global policy (0 disables). Defaults use bounded delay (1 s initial, 1 min default cap, 1 day absolute cap); invalid option count/multiplier/delay rejects. Each original cron fire starts at 1; only independent one-shot retry triggers carry next attempt and OriginalScheduledAt, retaining the original occurrence for consumers such as retention request identity. Cron trigger is never rescheduled/replaced. Business failures remain observable as Quartz exceptions. Cron misfire explicitly uses FireAndProceed/FireOnceNow, matching its former SmartPolicy behavior. Same JobKey is nonconcurrent; distinct jobs may run concurrently. No cluster or crash recovery guarantee.
- Enabled=false pauses the dedicated trigger group before scheduling, preventing immediate execution until Resume. Timeout is a cooperative deadline combined with Quartz interrupt cancellation; canceled work gets no retry. Successful business completion is outside the failure catch when success history runs, so a failed completion hook is observable to Quartz without re-executing business. Scheduled/history/job writes are not an atomic cross-resource protocol. Start/Stop share a semaphore and use a distinct Quartz scheduler name per service instance. Concurrent Start creates one scheduler; Stop owns shutdown completion and is terminal. IDisposable.Dispose blocks on StopAsync through full shutdown and shares its completion with subsequent Stop/Dispose calls; hosts should prefer DisposeAsync. Uncooperative jobs can block Stop and synchronous Dispose.
- Explicit tenant-targeted jobs require ICurrentTenant and ITenantProvider before constructing business jobs. The adapter resolves the stored GUID Id through the provider, verifies the authoritative Id, enters a recoverable Change frame and restores it; missing facilities and unknown/mismatched tenants reject business. Host jobs keep optional tenant facilities and enter a null frame when available. Self-review missing-facility red: 1 failed/1 passed (`/tmp/r319-tenant-admission-red.log`); added real Quartz regressions verify zero business constructions/executions and one async resource release. Public tenant/org/user arguments remain Guid? (arbitrary string identity is not added). No authentication principal is established: #132 retention automatic scheduling remains disabled.
- R3-19-T01–T07: final real RAMJobStore suite covers payload fields and constructor-count proof of exactly one decode, optional handler, named cron+NoArgs, time/absolute/instant schedules, stable identities, expected JobType/ArgType, finite three-attempt retry twice with fresh attempt 1 and original occurrence/next cron retained, async-only dispose on success/failure/cancel/constructor failure, same-key blocked second trigger with a release barrier, named interrupt and deadline observed in business, host/A/B context after await, separate scheduler hosts, unknown tenant refusal, concurrent Start, terminal Stop, paused disabled task and module composition. Quartz listeners, TCS/channel barriers and trigger states provide evidence; new integration tests do not use sleep-based count assertions. Typed failure history preserves exact original JSON. The integration project disables STJ default reflection fallback. Existing Scheduling.Tests container cleanup was migrated to async lifetime, its nested retry provider is disposed and retry assertions now require failures at attempts 1/2 followed by success at 3; one previous max=3 total-attempt unit assertion now rejects at attempt 4.
- Serial environment: `/home/orches/.dotnet/dotnet --version` = **10.0.114**, `DOTNET_ROOT=/home/orches/.dotnet`, `PATH=/home/orches/.dotnet:$PATH`, `-m:1 -p:UseSharedCompilation=false`. No overlapping test-suite processes. Exact commands from repository root (each dotnet is the explicit SDK above):
  - `dotnet test tests/Framework/Modules/CrestCreates.Scheduling.IntegrationTests/CrestCreates.Scheduling.IntegrationTests.csproj -m:1 -p:UseSharedCompilation=false`: final **29/29 passed**, zero skipped, exit 0 (`/tmp/r319-tenant-admission-integration.log`), including the missing-tenant-facility follow-up; earlier complete suite 27/27 is recorded in `/tmp/r319-integration-final.log`.
  - `dotnet test tests/Framework/Modules/CrestCreates.Scheduling.Tests/CrestCreates.Scheduling.Tests.csproj -m:1 -p:UseSharedCompilation=false`: final **46/46 passed**, zero skipped, exit 0 (`/tmp/r319-review-unit-final.log`, after aligning the legacy tenant test fixture with the new admission contract; earlier run `/tmp/r319-unit-final.log`).
  - `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~DependencyBoundaryTests|FullyQualifiedName~CapabilityMapCoverageArchitectureTests|FullyQualifiedName~TenantIdentityArchitectureTests.TI01_|FullyQualifiedName~TenantIdentityArchitectureTests.TI02_|FullyQualifiedName~TenantIdentityArchitectureTests.TI03_'`: **51/51 passed**, zero skipped, exit 0 (`/tmp/r319-boundary.log`, 1 min 8 s). This exercises actual repository TenantId source/coverage assertions, not the complete mutation suite. Existing unrelated JsonContracts/PostgreSQL/shared-test warnings remain. Final scheduling suites build without new warnings.
- Earlier exploratory failures: internal Quartz async factory interface is inaccessible (corrected to public SimpleJobFactory integration); initial expanded history mock used JobRecord callbacks for the IJobRecord contract (corrected); old synchronous test-container disposal rejects the newly async-disposable scheduler (migrated to async disposal). These do not count as baseline defect reproduction. Final suites above ran after the original-occurrence/failure-reporting/misfire/default-validation corrections; boundary suite ran before those non-boundary corrections and before the final documentation record.
- `git diff --check` passed. CapabilityMap §10 contains public API migration and support details. Support is **JIT-only, linux-x64, Quartz 3.17.1 RAMJobStore for these executed cases**. Persistent JobStore/restart recovery, clusters, actual ORM history provider, other RID, authenticated admission, trim and NativeAOT remain unverified. No scheduling native fixture exists or was added; source-generated JSON evidence is not native publish/link/run evidence.

## 2026-11-12 — R3-18 Kafka settlement and producer ownership

- PR #182 P2 follow-up: forwarding converts any available consumed timestamp to producer `CreateTime`, preserving Unix milliseconds; `NotAvailable` uses `Timestamp.Default`. This avoids SDK rejection when a source topic uses broker `LogAppendTime`. Real broker tests now configure both CreateTime and LogAppendTime source topics, verify the actual consumed timestamp type, poison DLQ raw bytes/headers/key and committed offset, handler retry exhaustion, and DLQ timestamp milliseconds matching the forwarded source record. Red-first retry/DLQ test: **1 failed / 1 passed** (`/tmp/pr182-p2-red.log`); final serial real Kafka suite **27/27** (`/tmp/pr182-p2-integration.log`), unit **30/30** (`/tmp/pr182-p2-unit.log`), zero skipped, SDK 10.0.114. Target topics may still replace timestamps under their own LogAppendTime policy; no wire or exactly-once guarantee changed.

- Branch `fix/round3-kafka-settlement-20261112`, baseline `48e337b42d39a92c1c990793ce559e7891c94751` (approved PR #181 merged). Read original round-3 plan R3-18 at `/home/orches/workspace/CrestCreates/docs/superpowers/plans/2026-11-06-round3-review-fix-plan.md`, current AGENTS and platform status. R3-18-T01–T03 use the production hosted consumer through `AddKafkaEventBus` plus explicit typed DI subscriptions, not reflection mutation of the empty static registry. T04–T05 use deterministic SDK doubles and ownership barriers. No canonical identity/topic rename (R3-33), schema migration, CI/config file change, new production project, commit, push or PR.
- Consumer now rejects automatic commit, disables automatic offset storage, validates one subscription per topic and nonmatching per-subscription groups before broker I/O. Poison envelope/type/codec/payload failures go directly to raw DLQ with original body/key/all headers plus reason/source metadata. Handler failures retain the existing retry count/envelope/topic protocol. Only `Persisted` forwarding permits commit; settlement exceptions escape the handler catch, stop the serial consumption loop and request host shutdown. Cancellation propagates without initiating republish. Stop only cancels; the owner loop alone closes/disposes. A confirmed forward followed by failed/canceled commit can duplicate delivery; no distributed exactly-once or transactional handler-effect promise.
- Production reachability fix is additive `AddKafkaSubscription(KafkaSubscriptionInfo)`, reusing the existing typed invoker record. The old library-local static empty registry cannot be overridden by a client-generated type; it is no longer the consumer's discovery source. Explicitly contribute each subscription and register handler/context dependencies. Duplicate topics fail closed rather than first-wins; a nonnull subscription ConsumerGroup must match host options. Generator auto-wiring/output is not redesigned or claimed verified. Existing public constructors and wire identity remain; auto-commit opt-in, duplicate topic subscriptions and ignored group overrides now reject. Public pool Get/Return shape remains, with stricter invalid-return diagnostics. Full deployment/API/ownership limitations are in CapabilityMap §9.
- Producer pool replaces unsynchronized disposed/semaphore operations with a lock-owned capacity reservation, idle queue, borrowed reference set and asynchronous state-change notifications. Factory failure/cancellation releases capacity; disposal wakes/rejects waiting borrowers, disposes idle producers, leaves outstanding producers to their single Return owner and rejects immediate duplicate/foreign returns. DisposeAsync does not wait for user-held producers. The raw producer API lacks a lease token, so it cannot distinguish a stale former borrower returning a producer while that producer has been borrowed again; callers must honor one Get/one Return and never use after return. Internal factories are friend-test-only. No production Task.Run. Zero business retry count/delay no longer produces invalid librdkafka idempotent-producer settings: transport retries >=1 and backoff within SDK limits, business budget unchanged. Publisher also propagates caller cancellation and rejects non-Persisted delivery status.
- Red-first public pool regression (`/tmp/r318-pool-red.log`): **3 failed / 0 passed**, zero skipped, exit 1 against the original pool (return after disposal, duplicate return, foreign return). Initial compile-only test namespace ambiguity was corrected before that run. Exact baseline consumer + real public DI host fixture (`/tmp/r318-consumer-red.log`): **1 failed / 0 passed**, timeout because no subscriptions reach the consumer. A second red run (`/tmp/r318-settlement-red.log`) changes only the baseline consumer's subscription lookup to the new DI source, keeping its original settlement: same-partition null envelope is silently skipped, healthy handler executes, committed offset reaches 2, and the DLQ does not exist; **1 failed / 0 passed**, exit 1. Both temporary baseline substitutions were restored in finally. Original poison test name in these red logs is `PoisonThenNormal_SamePartition_IsQuarantinedAndCommitted`; current name is `PoisonThenFollowingRecord_SamePartition_SettlesWithoutLoss`.
- Real Kafka uses Testcontainers 4.11.0 + Apache Kafka 4.0.0 (local `apache/kafka:4.0.0`) with KRaft single broker and a serial collection fixture (image id `12b98f0f2c1f2852c9ab5b52fee1e26da85607804c52621e980e0cdf431f10dc`). The one Kafka container left by the explicitly stopped exploratory run was identified by creation time/Testcontainers labels, stopped and removed; completed fixtures dispose their own containers. Existing tests previously only checked localhost:9092, lacked the abstract JsonSerializerContext registration, and mixed a newly constructed context's options with `.Default` decoding; fixture now starts/disposes its own broker and shares `.Default` between publishing/reading. Names asserting SASL, rebalance, idempotence or handler retry from placeholder/raw SDK actions now describe the actual action. New host tests verify normal payload fields, raw poison byte/key/duplicate-header retention, zero handlers for poison, retry correlation/FullName/budget and committed offsets. Missing-codec case quarantines both records because neither can be executed; other poison cases have a healthy same-partition control. Unknown subscription is unit-only because a subscribed consumer cannot normally receive an unrelated topic.
- Broker refusal/recovery fixture configures the DLQ topic with `max.message.bytes=128`; an 8 KiB null-envelope record receives real broker `Message size too large`, host stops, committed offset stays Unset, following handler count remains zero. A newly built Host with the same group and a valid DLQ target recovers both records and commits offset 2. This is Host recreation in one OS process, not Kafka restart/kill-process evidence. Commit failure and unconfirmed-delivery branches, handler cancellation and Stop while a handler is blocked are tested with SDK doubles. Factory creation, Dispose/borrow/waiter/return and full-capacity recovery use barriers/counters without sleep-based concurrency scheduling.
- Serial validation environment: `/home/orches/.dotnet/dotnet` SDK **10.0.114**, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`, `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`, `TESTCONTAINERS_RYUK_DISABLED=true`. One driver runs suites sequentially, without overlapping test suites:
  - `dotnet test tests/Runtime/Eventing/CrestCreates.EventBus.Kafka.Tests/CrestCreates.EventBus.Kafka.Tests.csproj -m:1 -p:UseSharedCompilation=false`: **30/30 passed**, zero skipped, exit 0 (`/tmp/r318-unit-verified.log`).
  - `dotnet test tests/Runtime/Eventing/CrestCreates.EventBus.Kafka.Tests.Integration/CrestCreates.EventBus.Kafka.Tests.Integration.csproj -m:1 -p:UseSharedCompilation=false`: **20/20 passed**, zero skipped, exit 0 (`/tmp/r318-integration-verified.log`, 31 s), including eight production hosted-consumer cases. Earlier complete run had 16 passed/4 failed due to the old fixture's JSON options mismatch; the final run corrects that test setup. Initial focused runs also exposed/corrected zero producer transport retries/backoff and a fresh broker's transient coordinator query errors; an incomplete full exploratory run was stopped, not counted as final evidence.
  - `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~DependencyBoundaryTests|FullyQualifiedName~CapabilityMapCoverageArchitectureTests|FullyQualifiedName~ArchivedProjectRegressionArchitectureTests'`: **111/111 passed**, zero skipped, exit 0 (`/tmp/r318-boundary-verified.log`, 3 min). Existing warnings in unrelated JsonContracts/PostgreSQL/shared-test projects remain; final Kafka projects compile without new warnings. Two test method names were subsequently clarified to avoid implying raw SDK Seek proves framework retry or the missing-codec case executes a healthy handler; test bodies are unchanged.
- `git diff --check` passed; no test/container suite remains running, and no task-owned Kafka container remains. No commit/push/PR performed.
- Support remains **JIT-only, linux-x64 for these executed cases**. No Kafka trim/NativeAOT fixture exists or was added; no native publish/link/run claim. No SASL/TLS, multi-broker outage, cross-process rebalance, Kafka restart recovery, exactly-once, arbitrary generator auto-wiring or other RID support is inferred. CapabilityMap §9 records the executable boundary and migration notes.

## 2026-11-12 — R3-17 EventStore exit verification

- PR #181 P2 follow-up: namespace declarations now use all outer namespace declarations to build the complete qualified name. Nested and mixed block/file-scoped forms of the retired namespace and its child namespaces are rejected; similar names and an unrelated outer namespace remain allowed. Namespace-reference fragments inside declarations are not treated as independent qualified references. Red-first `/tmp/pr181-p2-red.log`: **6 failed / 2 passed** (nested misses plus fragment false positives); focused fix `/tmp/pr181-p2-focused.log`: **12/12**; complete archive guard plus evaluated-input compatibility `/tmp/pr181-p2-final.log`: **64/64**, zero skipped. Same SDK 10.0.114 and serial flags below; test-only guard change, no runtime or additional native claim.

- Branch `fix/round3-eventstore-exit-20261112`, baseline `a0a116b133342f05bb7e7b04b4343c2d7d427e00` (after approved PR #180). Read original round-3 plan R3-17 and #131 spec/archive adjudication. EventStore implementation and the three interfaces in `CrestCreates.EventBus.Abstract/IEventStore.cs` remain archived under `99_RecycleBin/issue-131-capability-map`; no active production implementation was revived or repaired. No runtime behavior, public contract, migration, CI or NativeAOT support declaration change.
- Extended existing `ArchivedProjectRegressionArchitectureTests`: #131 EventStore and #132 cleanup share one fresh Debug MSBuild evaluation and one source syntax traversal per active src/sample/test project. Exact retired types: EventStoreModule / EventRetryService / EventStoreJsonSerializer / InMemoryEventRetryStore / IEventStore / IEventStoreSerializer / IEventRetryStore. Guard also rejects the retired namespace, original/archived EventStore project and contract paths, evaluated imported ProjectReference and exact package identity. PackageReference uses evaluated `Identity`, because its `FullPath` is synthetic. Existing ALL-extension Compile, EmbeddedResource and effective NuGet `_PackageFiles` semantics are reused; TenantId Compile/cache behavior is unchanged.
- Red-first command: `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj -m:1 -p:UseSharedCompilation=false --filter FullyQualifiedName~EventStoreGuard`: **24 failed / 1 passed**, zero skipped, exit 1 (`/tmp/r317-red.log`) with the original enforcement helper. Mutations restore the actual archived interface file under renamed/default or imported non-CS Compile input; exercise aliases/typed module registration, imported property-expanded project/package references, archive Compile/resources, and copied packed source via effective Pack/BuildAction/PackagePath. The passing control contains only comments/history strings, removed/unpacked input and similarly named live interfaces/package/namespace. No archived code is compiled by the real test project or changed inside the archive; temporary mutation projects are evaluated and parsed only.
- Final boundary command (same flags): **56/56 passed**, zero skipped, exit 0 after the self-review correction (`/tmp/r317-boundary-clean.log`). An exploratory generated-manifest assertion was removed because the boundary test's reference closure does not generate module manifests on a clean checkout; requiring those artifacts was not reproducible. The actual 17 currently generated active manifests were separately inspected and contain neither `EventStore` nor `IEventStore`; that inspection is not a committed clean-checkout gate.
- Focused green command: `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~ArchivedProjectRegressionArchitectureTests|FullyQualifiedName~TI_C01i_DerivedCompileInputs_MatchEvaluatedMsBuild'`: **56/56 passed**, zero skipped, exit 0 (`/tmp/r317-boundary.log`). This includes all 25 new cases, all existing #132 regressions, the actual repository baseline and the existing Tenant evaluator MSBuild comparison; the existing archive non-CS test also verifies the Tenant warm cache stays Compile-only.
- Serial validation uses `/home/orches/.dotnet/dotnet` = **10.0.114**, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`; Podman `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`, `TESTCONTAINERS_RYUK_DISABLED=true`. Affected-eventing graph was run in one serial Python driver with no overlapping test-suite processes. Command results are recorded below.
- Affected-graph serial commands (all with the SDK/environment above): LocalEvent integration **121/121 passed**, zero skipped, exit 0 (`/tmp/r317-local.log`); RabbitMQ unit **58/58 passed**, zero skipped, exit 0 (`/tmp/r317-rabbit-unit.log`); RabbitMQ integration **37/37 passed**, zero skipped, exit 0 (`/tmp/r317-rabbit-integration.log`); CAP unit **41/41 passed**, zero skipped, exit 0 (`/tmp/r317-cap-unit.log`). CAP integration initially produced **37 passed / 1 failed**, zero skipped, exit 1 (`/tmp/r317-cap-integration.log`): `CapRound2FixTests.Owner_without_transaction_association_refuses_without_writing` reached the UoW preflight, which rejects because the existing `PlainFakeUnitOfWork` does not implement `IUnitOfWorkAbandonable` while the formal EfCore binding declares abandon/discard capability. This is an existing stale test double, not an EventStore or CAP production regression; the fake now implements no-op `AbandonPendingWork` so the test reaches the intended NoTransactionAssociation/zero-write assertion. Focused rerun after the test-only repair: **1/1 passed**, zero skipped, exit 0 (`/tmp/r317-cap-focused.log`). Full-suite rerun after the test-only correction: **38/38 passed**, zero skipped, exit 0 (`/tmp/r317-cap-integration-final.log`). No production UoW or CAP code changed.
- Active documentation review: D-06 in `docs/Feature/CapabilityMap.md` now labels old module registration/solution membership as pre-archive facts and links this precise exit evidence. Remaining EventStore availability claims in `docs/review/` are historical reports and are not rewritten. Existing generated `ModuleManifest.json` artifacts were inspected and contain no EventStore module; this is a point-in-time inspection, not a committed clean-checkout regression because the boundary test project does not generate those manifests. Scope remains a finite Debug evaluated-input/syntax guard, not a general semantic security analyzer, any target-generated source check, all-configuration/TFM check, or EventStore execution evidence. Existing solution membership and archive preservation guards remain in force; scope of other #131 capabilities is unchanged.

## 2026-11-12 — R3-16 LocalEvent replay bounded adjudication

- Branch `fix/round3-local-replay-boundaries-20261112`, baseline `c4258baeac85f2876642a1a68572343f259b5fe5` (after PR #179). Read the original round-3 plan R3-16 and approved #126/#146 specs. Decision: retain the approved exclusion of concurrent replay ownership, atomic claim/CAS/lease, crash Retrying recovery and per-handler checkpoints. No production runtime, public API, configuration, store protocol, migration or cancellation-budget change. R3-16-T01 is inapplicable because ownership expansion is not approved; T02 is covered by explicit duplicate-execution witnesses, T03 by the native gate below.
- Extended existing `LocalDeadLetterReplaySemanticsTests`: four deterministic TCS-barrier cases exercise real manager/manager and manager/background through the shared executor. Both requests have read Pending and passed admission/codec/preparation before either MarkRetrying continues; zero handlers before release, then two actual handler effects. Dual success writes Retried twice; a second request's successful Retried write followed by caller cancellation on the first writes Pending over it, RetryCount stays 0. The test-only delegating store forwards writes to the real InMemoryDeadLetterStore and captures write order; no production hook, sleep-based scheduling or fictional exclusive-acquired result. These passing tests demonstrate the unsupported boundary, not mutual exclusion. EF store has no owner/claim contract either, but its concurrent database outcomes are not inferred from these memory-store witnesses.
- Separate two-handler test: the first increments an observable effect then triggers caller cancellation; the second has zero calls, cancellation Data reports Cancelled / AnyHandlerInvoked=true / RestorePendingConfirmed, Pending and existing RetryCount=1 survive. A later replay starts from the first handler, repeats the effect and reaches the second, still RetryCount=1. Strengthened pre-canceled entry test asserts the entire original record and zero handler calls. Existing exception facts satisfy observable diagnosis; no per-attempt warning or new public option added. AnyHandlerInvoked is entry evidence, not rollback or exactly-once; the retry budget counts business failures, not all executions. Completed execution/state-write facts are per request and cannot establish ownership or an immutable global terminal state under overlap.
- Updated existing #146 spec §8.1 with the decision, supported facts and executable witnesses; #126 and CapabilityMap link to that boundary. Added a missing native tenant negative in the existing tenant/correlation scenario: UnknownTenant + NotStarted + StateWrite.NotAttempted + AnyHandlerInvoked=false, unchanged handler count, entire persisted record/budget and caller tenant/audit frames. Harness requires `unknown-tenant-replay-refusal:PASS` in addition to the 11 existing scenario markers and total sentinel. Existing admission/codec native negatives remain intact. New concurrent/partial-cancellation witnesses are JIT integration evidence, not new native concurrency support.
- Serial validation uses `/home/orches/.dotnet/dotnet --version` = **10.0.114**, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`. No overlapping test-suite processes. Commands from repository root (each `dotnet` is that explicit SDK):
  - `dotnet test tests/Runtime/Eventing/CrestCreates.EventBus.Local.Tests.Integration/CrestCreates.EventBus.Local.Tests.Integration.csproj -m:1 -p:UseSharedCompilation=false --filter FullyQualifiedName~LocalDeadLetterReplaySemanticsTests`: **18/18 passed**, zero skipped, exit 0 (`/tmp/r316-focused-final.log`). Initial compile diagnosed CCCLE003 on a private test handler; corrected to internal as required by the existing generator, no runtime fix.
  - `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock TESTCONTAINERS_RYUK_DISABLED=true dotnet test tests/Runtime/Eventing/CrestCreates.EventBus.Local.Tests.Integration/CrestCreates.EventBus.Local.Tests.Integration.csproj -m:1 -p:UseSharedCompilation=false`: **121/121 passed**, zero skipped, exit 0 (`/tmp/r316-integration.log`), including existing PostgreSQL upgrade/persistence regressions and admission/codec/context/settlement tests.
  - `dotnet test tests/Runtime/Eventing/CrestCreates.EventBus.Local.AotHost.Tests/CrestCreates.EventBus.Local.AotHost.Tests.csproj -m:1 -p:UseSharedCompilation=false`: final **1/1 passed**, zero skipped, exit 0 (`/tmp/r316-native-final.log`, 26 s). Harness invokes `dotnet publish tests/Runtime/Eventing/CrestCreates.EventBus.Local.AotHost/CrestCreates.EventBus.Local.AotHost.csproj -c Release -r linux-x64 --self-contained true -p:CrestCreatesPublishMode=aot --disable-build-servers -o <temporary-output>`, links and runs the native executable. Final temporary native artifact was `/tmp/crest-localevent-aot-2ea01b36e5154c16a25399d68f6d11e4/CrestCreates.EventBus.Local.AotHost` (cleaned by the existing harness). Publish/run exit codes both 0; all 11 scenario PASS lines, `unknown-tenant-replay-refusal:PASS` and `CRESTCREATES_LOCALEVENT_TYPED_REPLAY_NATIVE_OK` present; no warning IL2026/IL3050 in publish log. Earlier gate also passed before final tenant-negative verification (`/tmp/r316-native.log`).
- Final native evidence JSON: `tests/artifacts/aot-native-evidence/local-event-typed-replay.json` (ignored generated artifact). It records baseline HEAD plus these uncommitted fixture changes; not a committed-head attestation. Its existing `sdk` field is actually Environment.Version (**runtime 10.0.14**); selected SDK is 10.0.114 as verified above and inherited by the child via PATH/DOTNET_ROOT. Scope remains linux-x64 memory-store fixture with fixture tenant facilities; no EF replay NativeAOT/concurrency, other RID, crash recovery, exactly-once or arbitrary noncooperative cancellation claim. `git diff --check` passed. No new Markdown file, commit, push or PR created.

## 2026-11-12 — R3-14 retired audit cleanup exit

- Branch `fix/round3-audit-cleanup-exit-20261112`, baseline `f768b7023551de3b9462cf03be62cf61ebbc299e` (after PR #178). The original R3-14 is an exit verification: #132 already archived Cleanup service/interface/request/result DTOs and removed `DeleteOlderThanAsync`; no active production defect was found and no runtime implementation, public contract, migration or support declaration changes.
- Extended the existing `ArchivedProjectRegressionArchitectureTests`, reusing the existing MSBuild evaluator. The Debug active src/sample/test project inputs are evaluated afresh (distribution does not reuse the Compile-only cache), including imported Compile/Content/None/EmbeddedResource/AdditionalFiles/Analyzer/ProjectReference/PackageReference items. #132 archive inputs produce `ARC132-INPUT`, retired type declarations/usages produce `ARC132-TYPE`, audit repository bare-delete declarations produce `ARC132-METHOD`; missing evaluation/source coverage fails closed. Roslyn parses actual Compile inputs with evaluated preprocessor constants; comments/string literals and excluded sources are not declarations. This is a finite repository guard for the retired identities, not a general security analyzer or verification of every build configuration/target-generated source.
- Guard sensitivity control `/tmp/r314-guard-disabled.log`: helper temporarily returning no violations yields **9 failed / 1 passed**, exit 1 (six restored declarations + three imported archive inputs escape; history control passes). With enforcement `/tmp/r314-boundary.log`: **17/17 passed**, zero skipped, exit 0, including the valid repository baseline, original archive guards and mutation cases. Archive files stay intact; historical `docs/review/probes/issue132` is outside active build inputs and remains historical evidence.
- SaaSHelpdesk's existing real Host retention admission regression now asserts the retired service/interface are absent from their assemblies, endpoint metadata has no cleanup route, and signed POSTs to `/api/audit-log-cleanup/process-cleanup` (confirmed from the retired generated convention) and `/api/auditlogcleanupapp/processcleanup` (the archived Controller generator strips only `Service`, leaving `App`), plus the previously assumed unhyphenated spellings, return 404 with zero purge. Existing positive preview and opt-in execution provide controls. Sample spec, spec index and functional design now point to formal retention and no longer claim daily Cleanup scheduling; automatic retention scheduling remains undelivered.
- Serial SDK `/home/orches/.dotnet/dotnet` verified 10.0.114, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`; container environment `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`, `TESTCONTAINERS_RYUK_DISABLED=true`. Executed commands from repository root (each `dotnet` is the explicit SDK above):
  - T01/T02: `dotnet test samples/SaaSHelpdesk/SaaSHelpdesk.Tests/SaaSHelpdesk.Tests.csproj --filter FullyQualifiedName~AuditRetentionHttpAdmissionTests` **2/2 passed**, zero skipped, exit 0 (final `/tmp/r314-http-final.log`; first run `/tmp/r314-http.log`); all four retired/assumed route spellings checked in the final run, real Host/identity/permission/tenant chain, retention store is the existing counting double.
  - T02: `dotnet test tests/Framework/Ddd/CrestCreates.Application.Tests/CrestCreates.Application.Tests.csproj --filter 'FullyQualifiedName~AuditRetentionAppServiceTests|FullyQualifiedName~AuditRetentionJobTests'` **21/21 passed**, zero skipped, exit 0 (`/tmp/r314-application.log`); includes identity/permission/default-off/host and tenant admission plus typed job forwarding/rejection.
  - T03: `dotnet test tests/Persistence/CrestCreates.Runtime.Persistence.PostgreSql.Tests/CrestCreates.Runtime.Persistence.PostgreSql.Tests.csproj --filter FullyQualifiedName~PostgreSqlAuditRetentionTests` **23/23 passed**, zero skipped, exit 0 (`/tmp/r314-postgresql.log`); real PostgreSQL 16 Testcontainers, independent schema per test, cutoff/hold/receipt and host/A/B partitions.
  - T04 final verification: `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj --filter 'FullyQualifiedName~ArchivedProjectRegressionArchitectureTests|FullyQualifiedName~TI_C01i_DerivedCompileInputs_MatchEvaluatedMsBuild'` **18/18 passed**, zero skipped, exit 0 (`/tmp/r314-boundary-final.log`), linking an exact copy of the real archived service source in the temporary mutation projects; also exercises the original evaluator's Compile/constants comparison against MSBuild.
- T01–T04 complete within these evidence boundaries; `git diff --check` passed. No runtime mainchain change: no new native publish/link/run evidence or expanded Provider/RID claim. No commit/push/PR performed.

## 2026-11-11 — R3-08 MongoDB repository semantics and standalone boundary

- Branch `fix/round3-mongo-semantics-20261111`, baseline `765516b82da215dbfd883069b446ece23e61862f` (merged PR #177). Scope follows original round-3 plan R3-08 and the existing #130 tenant/live-row contracts; Mongo remains a separate Provider combination. No production project, schema migration, managed Mongo binding or provider enum added.
- All ordinary read overloads, including synchronous IQueryable and four paging overloads, use one concrete-member BSON-mapped tenant/live-row policy. Optional tenants see own + null shared rows, optional host sees only null; required host sees none. Missing `ICurrentTenant` is host. Paging is now 0-based, validates negative index/nonpositive size/checked offset before count/query, defaults to Id ascending, and adds Id ascending to explicit non-Id ordering. Fixed-data ordering is deterministic; concurrent offset pagination is not a snapshot promise.
- Final single-row update/delete filters retain persisted ownership/live-row/expected stamp. Tenant writes to shared rows and forged detached cross-tenant ownership cannot match. Soft deletion patches deletion fields/stamp instead of saving untrusted replacement business fields; existing no-current-user delete audit boundary remains. Conflicts use `CrestConcurrencyException`, new stamps use GUID N, old opaque strings remain valid once. Stamped missing/hidden delete conflicts; ordinary id delete stays no-op. Stamped batch deletes and tenant UpdateRange reject before any Mongo command; standalone batches have no atomicity guarantee.
- Any formal managed owner window (unstarted, transactional or nontransactional) refuses all repository entry points via existing `UnitOfWorkExecutionContext.ResolveParticipation`, without contacting Mongo. Deferred IQueryable enumeration/MoveNext/scalar execution rechecks admission; changing tenant after query creation also refuses. The returned query is standard synchronous IQueryable, no longer a Mongo-specific provider; async callers use repository async methods. R3-08 review follow-up keeps guarded roots in the expression tree and validates every guarded source before unwrapping to native expressions. Multi-source combinations (including same-tenant `Concat`/`Union` and standard `Join`) are explicitly unsupported and reject before any Mongo command; a tenant change on either source rejects. Single-source projection/scalar/untyped reconstruction remains executable. No new public API or runtime reflection fallback. No replica-set/session/transaction, real EF+Mongo atomic combination, generated CRUD/UoW/domain-event combination, trimming or NativeAOT support is inferred. Support boundary and migration notes: `docs/Feature/OrmProviderSupportMatrix.md` §1.0.1; capability map only links there.
- Red evidence: first real Mongo run `/tmp/r308-red.log` 3 failed/0 passed (deleted leak, negative Skip at page 0, stamp-format assertion). A separate exact-baseline rerun `/tmp/r308-baseline-red.log` 3 failed/0 passed proves deleted leak, page 0 failure and specifically `InvalidOperationException` instead of `CrestConcurrencyException`; source was restored in a finally block. Multi-source review red run `/tmp/r308-multisource-red.log` 8 failed/0 passed: cross-tenant second-source `Concat`/`Union` executed instead of rejecting, same-tenant multi-source and managed multi-source did not reject, and the initial single-source compatibility probe used an unsupported driver `Cast` shape (the probe was corrected to direct untyped enumeration). Real server uses generic centrally versioned Testcontainers 4.11.0, `mongo:7`, MongoDB.Driver 3.4.0, independent DB per test. Twelve command-boundary race probes use a second Mongo client to change persisted tenant/stamp immediately before final update/delete; no sleeps or production test hooks.
- Existing mock tests had four assertions against the caller List copied by `InMemoryMongoCollection`; assertions now read actual repository counts. A former tenant test asserting that ignored filters return both tenants now tests the built predicate; actual isolation is covered by the real-server matrix. The fake soft-delete success assertion is replaced with required-host zero-write rejection; actual soft-delete persistence is asserted in integration tests.
- Serial validation uses `/home/orches/.dotnet/dotnet` SDK 10.0.114, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`; Mongo container environment `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`, `TESTCONTAINERS_RYUK_DISABLED=true`. Test command: `dotnet test tests/Persistence/CrestCreates.MongoDB.Tests/CrestCreates.MongoDB.Tests.csproj`. Multi-source follow-up final full project **76/76 passed**, zero skipped (58 real Mongo integration cases + 18 unit cases, exit 0; `/tmp/r308-mongo-multisource-final.log`), including both-source tenant changes, same-tenant multi-source zero-command rejection, standard Join rejection, managed multi-source zero-command rejection and single-source compatibility. Focused follow-up **9/9 passed** (`/tmp/r308-multisource-green.log`). Earlier full project **68/68 passed** (`/tmp/r308-mongo-final.log`) remains the pre-multi-source-follow-up evidence. Boundary command `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj --filter 'FullyQualifiedName~TenantIdentityArchitectureTests|FullyQualifiedName~CapabilityMapCoverageArchitectureTests'` with the same SDK/serial flags passed **50/50**, zero skipped, exit 0 in the multi-source follow-up (`/tmp/r308-multisource-boundary.log`; earlier run `/tmp/r308-boundary.log`). `git diff --check` passed. Tested `mongo:7` local image id `bf46c3fd4f186a3569a6c8d180ee6f55e46cc81e98c0cadaee2f56718c84979f`. No commit/push/PR performed in this work.

## 2026-11-11 — R3-06 OpenIddict key / refresh / logout consistency

- PR #177 P2 follow-up (base `7eca81f8`): confirmed OpenIddict 7.4 official credential sorting can prefer an expired X509 over a usable ordinary RSA key. Added Options `.Validate` checks after all `IPostConfigureOptions` (including official sorting and later host postconfiguration), using the server `TimeProvider` to check the final selected signing and encryption certificate's NotBefore/NotAfter. Invalid selected certificates fail startup with fixed purpose-only messages; certificate identities/provider payloads are excluded. No credential reordering or historical key removal. Retaining expired encryption material alongside ordinary RSA alone can therefore fail startup; add an officially preferred valid current encryption certificate for safe issuance while retaining old decryption material. This is startup validation, not automatic rollover after certificate expiry; auth spec §9 documents the contract.
- P2 red-first evidence: `/tmp/pr177-p2-red.log` **4 failed / 2 passed** (expired selected signing/encryption and host postconfiguration selecting future signing/encryption certificates); `/tmp/pr177-p2-integration-red.log` **1 failed** (mixed certificate/RSA host incorrectly started). After the fix, Web **159/159**, Application **269/269**, focused Boundary guards **46/46**, Samples **37/37** and real Kestrel/PostgreSQL OpenIddict sessions **3/3** passed. The new integration issues an encrypted refresh using the same historical certificate under a controlled server clock while valid, then uses the real current clock where that certificate is expired: unsafe mixed selection rejects startup; future certificates defer to RSA; a preferred current certificate enables old refresh decryption with retained expired material and both new access/refresh `kid` assertions. Existing ordinary RSA rotation remains covered. Logs `/tmp/pr177-p2-{web,application,boundary,samples,integration}.log`; `git diff --check` passed. No commit/push in this follow-up. Same SDK 10.0.114, Podman environment and serial flags as below. JIT-only execution evidence; no new NativeAOT claim.
- Branch `fix/round3-openiddict-20261111`, baseline `ddf2e782f47f8eb71f5caed3994e86dfb8ba1f03`; scope is original round-3 plan R3-06. Module delegates to the unique `AddOpenIddictServer` registration; module-first/extension-first both retain Host configuration without duplicated keys or seeders. `Issuer` is applied; `AddCrestWeb` and Library bind the `OpenIddict` section. Existing platform refresh lifetime default remains 14 days (standalone extension remains 7).
- Signing/encryption require explicit RSA private key material (>=2048 bits): caller-owned `SecurityKey`/X509 collections or externally configured PKCS#12 file lists. Configured certificate/RSA resources are container-owned; certificate-load diagnostics omit path/password/provider payload. Missing key sets fail at startup via `ValidateOnStart`. Development ephemeral keys and public password client each require their own opt-in and actual `IHostEnvironment.IsDevelopment()`; Production/Staging refuse either flag. Sample opt-ins are confined to existing Development configuration files.
- Default public client seeding is off; newly seeded development public clients have no `client_credentials` permission. The formal password grant also checks official application type before any identity lookup, so a pre-existing public password client is refused outside explicit Development opt-in. Confidential password clients still use official secret validation. Existing client records/grants are not automatically deleted or mass-revoked; deployment migration is documented in auth spec §9, using official managers. No R3-46 schema/seed-closure redesign.
- Refresh uses existing user/role repositories and `IdentityClaimsBuilder`, rechecks active/lockout and token/user/current-context TenantId agreement, rejects duplicate/conflicting tenant facts, and rebuilds current identity/active same-tenant roles/SuperAdmin/organization with no stale app permission claims. Official APIs preserve scopes/resources/authorization/presenters. Host users refresh only in host context; tenant tokens require that tenant context. No R3-52 lockout race change.
- Logout is now Bearer-validated POST only (GET removed => 405, anonymous/invalid bearer => 401). Official managers derive the applicable authorization from the authenticated token's persisted entry, verify subject, and revoke only that authorization family (or current token when there is no authorization); caller-supplied user/authorization ids do not select targets. No browser end-session/cookie-clearing promise. Previously issued access tokens can remain usable until expiry: per-request token-entry validation is not enabled.
- Red evidence: `/tmp/r306-refresh-red.log` 1 failed/5 passed (old principal reused); `/tmp/r306-keys-red.log` 1 failed (Production silently obtained ephemeral keys). A later duplicate-claim regression exposed `GetClaim` throwing before admission; fixed by checking raw claim counts first. Independent review reruns on this branch: Application **269/269**, Web **153/153**, OpenIddictSessionIntegrationTests **2/2**, focused Boundary guards **46/46**, Samples **37/37**; LibraryManagement.Web builds. Logs `/tmp/r306-review-*.log`. SDK `/home/orches/.dotnet/dotnet` 10.0.114, `DOTNET_ROOT=/home/orches/.dotnet`, prepended PATH, `-m:1 -p:UseSharedCompilation=false`; no suite processes run concurrently. PostgreSQL uses `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`, `TESTCONTAINERS_RYUK_DISABLED=true`.
- Collateral contract alignment: the merged R3-05 safe health projection intentionally removed public `data`/`description`/`exception`, but `SaaSHelpdesk.Tests.Authorization.HealthEndpointTests` still required module counts in `data`. This branch updates that test to assert `code=HEALTH_CHECK_HEALTHY` and null/absent sensitive members. Full SaaSHelpdesk rerun is **154 passed / 11 failed**, matching the pre-existing PR172 baseline (10 legacy `/api/user` route failures + `AuthorizationStartupTests` DI); the health test passes.
- Real Kestrel/PostgreSQL lifecycle probe has passed: cross-Host validation/refresh, Host instance restart, old signing/encryption keys retained during rotation (new `kid` asserted), wrong-key negative controls, inactive/role/SuperAdmin/organization refresh, public-password rejection with zero identity reads, logout refresh refusal and unrelated family survival. OpenIddict store/managers/validation/refresh and password handlers are real; identity/role repositories, password verification and security log are doubles. Real temporary PFX loading through platform configuration is separately covered by Web tests. This is JIT linux-x64 evidence, not authentication NativeAOT verification; does not imply real Identity persistence/tenant middleware, independent OS-process restart, distributed revocation races, full authorization-code/OIDC matrices, or R3-46/R3-52 delivery.
- Test entry commands (common SDK/environment/serial flags above): `dotnet test tests/Framework/Ddd/CrestCreates.Application.Tests/CrestCreates.Application.Tests.csproj`; `dotnet test tests/Framework/Web/CrestCreates.Web.Tests/CrestCreates.Web.Tests.csproj`; `dotnet test tests/Framework/Web/CrestCreates.IntegrationTests/CrestCreates.IntegrationTests.csproj --filter FullyQualifiedName~OpenIddictSessionIntegrationTests`; `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests/CrestCreates.DependencyBoundaries.Tests.csproj --filter 'FullyQualifiedName~OpenIddictSeedClosureArchitectureTests|FullyQualifiedName~TenantIdentityArchitectureTests'`. The first two intentional reds used filters `RefreshTokenGrantHandlerTests` and `OpenIddictConfigurationTests`, respectively.
- Migration/API changes and key-overlap deployment instructions are in `docs/superpowers/specs/2026-04-13-auth-chain-design.md` §9. Working-tree changes are committed on the R3-06 branch for review; no merge without explicit approval.

## 2026-11-11 — R3-05 health checks

- DatabaseHealthCheck now requires an explicit owned DbConnection factory and performs OpenAsync with cancellation and asynchronous disposal. P2 review fix adds a configurable finite positive timeout (default five seconds): linked CTS CancelAfter passes its token to OpenAsync; caller cancellation propagates, internal expiration returns sanitized DATABASE_UNREACHABLE without exception/data. Operations remain awaited before owned connection disposal; providers that ignore CT can delay completion and disposal beyond the configured timeout, so prompt termination is not guaranteed (no detached operations or Task.Run). RedisHealthCheck uses the injected IConnectionMultiplexer and a bounded PingAsync wait (default five seconds), without disposing the shared connection. The Redis API has no cancellation-token overload; cancellation stops waiting, while the driver owns the outstanding command.
- TenantHealthCheck probes repository AnyAsync only, including empty-store success; tenant enumeration, configuration inspection and names are no longer emitted. Probe failures return stable descriptions without exception payloads.
- Minimal API and MVC health responses share the public projection: status, duration, names and tags remain, code is additive, description/exception/data are null. Constructor source compatibility intentionally changes: database string/default constructors and Redis string/default constructors are removed; consumers must supply their actual dependencies.
- P2 follow-up verification: SDK 10.0.114 (/home/orches/.dotnet/dotnet), Web.Tests serial 122/122 passed, zero skipped; no other test suite launched concurrently. Added a stalled OpenAsync regression with no caller cancellation that cooperates with the linked deadline token and verifies sanitized unhealthy plus disposal; updated caller-cancellation regression for linked-token forwarding. Six actual Kestrel loopback HTTP /health cases exercise both formal Minimal API and MVC routes across Healthy/Degraded/Unhealthy, asserting 200/503, stable codes and removal of description/exception/data secrets. Log: /tmp/r305-p2-web.log. git diff --check passed. Existing CS8785 warning remains; no new NativeAOT or connectivity-integration rerun evidence in this follow-up.
- Before production fixes, three new regressions failed (two MVC secret-disclosure cases and tenant aggregate-only probe). Final serial verification using /home/orches/.dotnet/dotnet: Web.Tests 115/115; existing IntegrationTests filtered to HealthConnectivityIntegrationTests 2/2 against Podman PostgreSQL/Redis, including stopped-server negatives and Redis recovery on the same multiplexer. Logs: /tmp/r305-before.log, /tmp/r305-web-final.log, /tmp/r305-integration.log. No new NativeAOT evidence. Existing HealthCheckSourceGenerator CS8785 array TypedConstant warning was observed before and after; generator changes are outside this slice. No commit/push/PR performed.


Local checkout synchronized to user-selected `a1dc49145cef729b0fabf15c41389f3c7e1b0e34` on 2026-11-06 (PR #170).
Local origin/master points to the same object; no fresh fetch was performed in this synchronization.
Historical remote verification: `64aeb1bd2fa3dab23c410c1b672ebb4034797cc4` (2026-11-05, PR #161 status sync).
#121 implementation and bounded adjudication items are all delivered; final closure awaits
this documentation reconciliation being merged. See
[closure audit](docs/review/2026-11-05-issue-121-closure-audit.md).
Historical baseline: master `95ae8374` (2026-11-05 merge of PR #162: #159 post-merge status synchronization).
Previous baseline `1bf4a7e7` (2026-11-05 merge of PR #160: #159 explicit unsupported / needs-clarification
authoring outcomes on wire `8a.v1`; review head `fc28a95d`, slices S0–S5 accepted, Issue #159 closed as
completed). Before that, `91d6574e` (2026-11-03 merge of PR #158: #133 B12 unsupported-intent negative
case; head `1db29f48`, review rounds R1–R4 closed, production code untouched) and `9909365a`
(2026-10-30 merge of PR #157: #132 audit retention governance V1). Before that,
master `9c39e187` (2026-10-27 merge of PR #155: #131 capability map, archiving and
TenantId guard; parent base was `348c4d3c`, 2026-10-23 sync with freshly fetched origin/master;
includes PR #150/#152/#151 and #154: #128 CRUD JSON, #129 legacy exit, #130 ORM matrix/soft-delete).
#130 ORM Provider matrix/soft-delete was delivered via PR #154; S2 at `545f73d4`
passed independent R3 review. S3 at `19997ea4` passed independent R4 review:
prior S3 findings are closed. S4 at `037153db` passed its Q01 R2 review.
Unified final R2 at `2ea73e0d` approves technical merge within the corrected matrix:
both EF P1 defects and PG matrix P2 are closed. Fresh independent ORM 267/267
(including all 10 unchanged final probes) and CRUD non-native 25/25 pass.
PR #154 merged to master at `348c4d3c` on 2026-10-23 under explicit user authorization;
Issue #130 acceptance/evidence completed and closed as completed. CI unchanged.
Post-merge AGENTS/cross-Issue evidence synchronization is recorded per merge (the #132/#133 sync landed with
PR #161; the #159 sync landed with PR #162).
Historical checkout synchronization was at master `348c4d3c`; uncommitted local design/review records
were preserved and memory reconciled. Earlier reviews used an isolated exact-head copy;
earlier entries remain historical evidence.
CI: all GitHub workflows manually disabled (development-phase
local-first verification; Testcontainers suites runnable locally via podman socket).
Workflow: GitHub PR flow, never auto-merge; replaced files archived to 99_RecycleBin,
never deleted; never output credentials.

## 2026-11-06 — Giant implementation split (LocalDeadLetterReplayExecutor)

Second-round review mid-term item 8 (staged split of giant implementations), first slice.
Branch `refactor/giant-implementations-staged-20261106`, based on merged master `cf7a8e96`
(PR #164). Public API/DI registration unchanged; this is a behavior-preserving move refactor.

- **Result**: `LocalDeadLetterReplayExecutor` 583 → 62 lines of orchestration; the former
  ~410-line `ExecuteAsync` is now five internal collaborators in the same assembly:
  `LocalDeadLetterReplayPreflight` (fresh-state read, status/budget/identity validation, frozen
  codec decode; budget-exhausted archive), `LocalDeadLetterReplayExecution` (scope, context
  activation, admission, whole-batch preparation, MarkRetrying, handler execution, release),
  `LocalDeadLetterReplaySettlement` (terminal state writes and independent
  execution/state-write/release facts), `LocalDeadLetterStateWriter` (bounded scoped writes) and
  `LocalDeadLetterReplayFacts` (release-problem aggregation, frame-cleanup extraction,
  cancellation annotations).
- **Frame invariant discovered during the split**: `LocalEventContextBridge.Activate` (tenant +
  audit-context push) and `ContextFrame.DisposeAndCapture` are AsyncLocal writes that must run in
  the same async frame as the handler execution. Moving activation into an awaited collaborator
  silently lost the restored tenant/correlation; the baseline test
  `Replay_must_execute_under_the_recorded_tenant_not_the_callers_tenant` caught it (handler saw
  the caller's correlation). The execution phase therefore owns the whole attempt frame
  (resolve → activate → admit → prepare → MarkRetrying → execute → release); preflight and
  settlement remain separate because they perform no ambient writes.
- **Evidence (executed locally, sequential)**: LocalEvent integration **116/116** with
  `DOCKER_HOST=unix:///run/user/1000/podman/podman.sock` (the two PostgreSQL upgrade tests need
  the socket; without it they fail on Docker discovery, not on assertions); LocalEvent NativeAOT
  gate **1/1** (1 m 7 s, 11-scenario fixture). The first split iteration failed the tenant test
  before the frame fix; no test was edited.
- **Remaining slices of the same review item**: `RabbitMqConsumer` (~694 lines), UnitOfWork
  kernel (~1206), CRUD emitter (~1564). Each needs its own branch/verification; not started.
## 2026-11-06 — Giant implementation split (RabbitMqConsumer)

Second slice of round-2 review mid-term item 8. Branch `refactor/rabbitmq-consumer-split-20261106`,
based on master `cf7a8e96`; independent of the replay slice (PR #165). Public API and the
reflection-observed private members (`_registry`, `_consumerChannel`, `BeginDelivery`,
`ProcessDeliveryAsync`, nested `DeliveryContext`, `SuperviseConsumerChannelAsync`) are unchanged,
so the existing regression harnesses stay meaningful.

- **Result**: `RabbitMqConsumer` 694 → 318 lines (channel lifecycle, supervision, drain and
  delivery dispatch). New internal collaborators: `RabbitMqConsumerTopology` (DLX/queue/bind/QoS/
  consume declarations under the shared settlement gate), `RabbitMqDeliveryProcessor` (envelope/
  wire/payload resolution and whole-batch handler execution; no broker I/O), 
  `RabbitMqDeliverySettlement` (ack/reject/requeue behind the same gate; the channel is read
  through an accessor), and `RabbitMqFailureSettlement` (retry-header budget, delayed republish,
  requeue on publish failure, ack only after a confirmed republish).
- **Deliberately kept on the consumer**: delivery drain accounting and the channel supervisor are
  lifecycle-bound and directly exercised through reflection by the existing regressions.
- **Evidence (executed locally, sequential)**: unit **58/58** (includes the reflection-based retry
  recovery and supervisor regressions); integration **37/37** (2 m 21 s) against the pre-provisioned
  `crestcreates-test-rabbitmq` podman container; RabbitMQ NativeAOT gate **2/2** (2 m 37 s,
  broker-backed fixture). No test was edited.
- **Remaining slices of the same review item**: UnitOfWork kernel (~1206 lines), CRUD emitter
  (~1564 lines).

## 2026-11-05 — Round-2 overall architecture review fixes (branch `fix/architecture-review-round2-20261105`)

Source: `docs/review/2026-11-05-framework-overall-architecture-review-round2.md` (reviewer artifact in the
main workspace, not committed here). Baseline of this work: `c4e71e9f` (after PR #163). All numbers below were
produced locally with `~/.dotnet/dotnet` 10.0.114 + podman (`DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`).
GitHub workflows stay manually disabled, so this is execution evidence, not a CI run.

### Delivered

- **I-18 closed (root cause was mis-diagnosed, not the runner).** `HostMigrationAndSeedRunner` already creates
  tables per registered context; the real defect was LibraryManagement's migrate-and-seed closure: it registers
  `AddOpenIddictServer` (which registers `HostOpenIddictDataSeeder`) without `AddCrestCreatesEfCorePostgreSql()`
  or `typeof(OpenIddictDbContext)`. SaaSHelpdesk and the platform composition have both, which is why only
  LibraryManagement failed on a fresh database (`42P01 "OpenIddictScopes"`). Fixed on the sample side, mirroring
  the established pattern. The integration fixture no longer creates/DROPs schema itself (it was papering over
  the broken closure) and no longer re-registers the unit-of-work assembly the module already declares — that
  duplicate made `UnitOfWorkProviderBindingRegistry` refuse at first resolution (HTTP 500 `Duplicate unit-of-work
  binding for provider 'EfCore'`, the #129 R01 class). `/swagger/v1/swagger.json` expectation corrected to the
  real `MapOpenApi()` route `/openapi/v1.json` (path/operation assertions unchanged).
- **CI evidence chain.** `ci.yml` / `full-validation.yml` now run the GeneratedCrud and TicketHttpProjection
  NativeAOT gates (JIT halves in the fast step, `Category=NativeAotGate` in the gate section) and run the whole
  integration project except the classes that depend on the framework platform HTTP surface deferred by
  #129 rev.2 §14.6 plus the userinfo short-name assertion. The stale "OpenIddictScopes missing" comment is
  replaced by the real attribution; nothing was turned green by editing expectations or skipping.
- **AOP closure (review P2-4).** New `IServiceProviderAccessor` contract in `CrestCreates.Aop.Abstractions`;
  `MethodContextExtensions` resolves the provider by contract (the `GetProperty("ServiceProvider"|"Services"|
  "HttpContextAccessor")` reflection chain is gone); `UnitOfWorkMoAttribute` refuses deterministically instead of
  running the woven body unmanaged. Implementers: `CrestAppServiceBase`, the generated CRUD service
  (`CrudArtifactEmitter`), and the two SaaS services that previously had no accessor at all
  (`AgentAppService`, `CustomerPortalAppService` — their `[UnitOfWorkMo]` used to be inert).
- **Dead public surface archived** to `99_RecycleBin/architecture-review-round2-20261105/` with original paths and
  README: `CrudServiceBase`, `ICrudService`, `CrudControllerBase`, `BaseMoAttribute`, `WorkflowEventConsumer`,
  `IWorkflowEventConsumer` (the last is the "Future …" empty consumer). `ICrudAppService` stays — it is live.
- **Small debt.** CS1998 message sites removed by dropping `async` at 6 sites (`EfCoreDataBaseSet` ×4,
  `TenantPermissionScopeValidator` ×2); dead `CloneWithoutId` / `ToSummary` emission removed from
  `EntitySourceGenerator`; the two whole-block commented FreeSql/Rougamo remnants deleted; the 8 blanket
  `#pragma warning disable` in canonical-hash / draft-contract writers narrowed to `CS8669` (probed: removing it
  entirely produced only CS8669 in the consumer, so the blanket suppression was hiding exactly that).
- **New guards (with negative controls).** `OpenIddictSeedClosureArchitectureTests` (host enabling OpenIddict
  seeding must declare `OpenIddictDbContext` in its closure; code lines only, prose exempt) and
  `DynamicApiCompileTimeOnlyArchitectureTests` (no reflection discovery/execution in the formal DynamicApi path).
  Each was proven to bite with a temporary non-production artifact, then re-run green; the closure guard's
  coverage control also caught a real resolver defect (project directory `CrestCreates.Web` contains a dot, so
  deriving the csproj name from the directory silently skipped the platform host).
- **Docs.** `AGENTS.md`: "active CI" → "CI 门禁已接线（workflows 手工禁用，证据以本地/历史执行为准）";
  LocalEvent native count 五场景 → 11 场景 (both places); UoW bullet now states the `IServiceProviderAccessor`
  contract and fail-closed behaviour; `memory.md` evidence-boundary wording corrected the same way.

### Follow-up delivered after the first push (same branch)

- **Procurement handler service locator (review P2-7).** All six handlers now declare `[CapabilityName]` +
  `ICapabilityHandler<TInput,TResult>`; `ProcurementApplicationService` / `IProcurementApprovalOrchestrator`
  arrive by constructor injection and tenant/user/invocation-source come from
  `ICapabilityExecutionContextAccessor`. `ProcurementCapabilityModule` (hand `new` + service locator) is
  archived to the round-2 recycle folder; the Host activates the generated module through
  `AddProcurementCapabilityHandlers()` (`GeneratedCapabilityHandlerModule.Instance` +
  `GeneratedHandlerRegistry.RegisterServices`). `AddProcurementCapabilityHandlers` is a two-line activation
  helper in the sample Application project, not a framework special case.
- **`PermissionMo` fail-closed (newly surfaced; security semantics).** No checker → deterministic
  `InvalidOperationException` (naming `IPermissionChecker`), never "skip the check and run the body";
  `CheckAsync` denial/exception propagates instead of being swallowed into `LogError`. Service resolution now
  prefers the `IServiceProviderAccessor` contract and keeps the Rougamo pinned scope only as a fallback for
  framework-owned targets. Covered by three new woven acceptance tests (missing checker / denied / granted).
- **`Services.Replace` removed from samples.** `ICapabilityInputValidationPolicy` in Procurement and
  AssetManagement is registered before `AddCapabilityRuntime()` (the framework default is `TryAdd`,
  so the host choice wins without last-writer-wins replacement). The SaaSHelpdesk EF module's
  `ITenantInitializationStore` `Replace` was the only registration for its custom-DbContext path (the
  framework `TryAdd` lives in `AddCrestCreatesEfCoreDbContext`, which that module does not call) — it is now
  a plain `AddScoped`, same effective service, no fake override semantics.
- **FreeSql/SqlSugar repository duplication (review P1-5 residual) — declared, not extracted.**
  `docs/Feature/OrmProviderSupportMatrix.md` §5 now records the decision (independent implementations),
  the rationale (SDK/query/soft-delete/tenant-filter semantics differ; a shared layer would move the only
  evidence-bearing path out of the matrix), the maintenance constraint (both change together, `Issue130*`
  suites are the behavioural baseline) and the revisit trigger (>~1500 lines / third SDK provider / a defect
  repeated twice on both sides). The review explicitly permits this option.
- **Core 专属 NativeAOT 门禁（review P3 / mid-term 10）.**
  `tests/Core/CrestCreates.Core.AotHost` (console, `PublishAot=true`,
  `JsonSerializerIsReflectionEnabledByDefault=false`) exercises semantic identity construction /
  implicit conversion / default rejection, severity + diagnostic ordering, source-generated JSON
  round-trip and converter rejections (unknown severity, empty/null diagnostic), and
  `UnitOfWorkCancellationSnapshot` merge/Attach/ContainsToken. `tests/Core/CrestCreates.Core.AotHost.Tests`
  publishes with `CrestCreatesPublishMode=aot` (`linux-x64`), links and runs the native ELF, asserts six
  per-scenario sentinels + `CRESTCREATES_CORE_SAMPLE_OK`, and a missing-argument negative control
  (exit 2, no sentinel). Wired into `ci.yml` and `full-validation.yml` native gate sections and both
  solutions. Core unit tests grew to 40 with five snapshot tests in
  `CrestCreates.Core.Abstractions.Tests`. AGENTS.md Core AOT line updated from
  "组合 Host 覆盖" to this dedicated evidence, with its scope stated.
- **`CapabilityEndpointJsonRuntime` — kept, not archived.** It is `[Obsolete]` and has no production consumer,
  but it is an explicitly documented backward-compatibility budget
  (`docs/Feature/CapabilityExposure/arch-design.md:945`), unlike the un-owned `CrudControllerBase` surface.
  Archiving it would be an unrequested public-API removal; it stays as an isolated, marked compatibility
  surface. Removal is a next-major decision.

### Evidence (executed this round)

| Suite / gate | Result |
| --- | --- |
| GeneratedCrud native gate (`Category=NativeAotGate`) | 3/3, 1 m 36 s |
| Ticket formal HTTP native gate | 5/5, 2 m 40 s |
| Procurement NativeAOT fixture (after generated handler activation) | 9/9, 1 m 56 s; native publish/link/run emitted `CRESTCREATES_PROCUREMENT_HTTP_OK` + `CRESTCREATES_PROCUREMENT_SAMPLE_OK` + `CRESTCREATES_ACCOUNTABILITY_OK` |
| Core native gate (new) | 2/2 (17 s): native ELF (2.5 MB stripped) ran six scenarios + total sentinel; no-argument negative control exit 2 without sentinel |
| Core unit tests | 40/40 (five new snapshot tests) |
| GeneratedCrud JIT fixture | 25/25 (Q01 now asserts refusal + zero persistence) |
| Ticket JIT fixture | 1/1 |
| OrmProviders (full, after PermissionMo fail-closed + 3 new tests) | 271/271 |
| CodeGenerator | 461/461 (first run 460/461; the single red was the typed-adapter harness closure missing `CrestCreates.Aop.Abstractions`, CS0234 — its class passes 4/4 after adding the reference) |
| Integration suite, CI-wired subset | 19/19 |
| Integration suite, full | 19 pass / 30 fail — all 30 are #129 §14.6 (framework platform HTTP surface 404) or the userinfo short-name mapping; unchanged, documented |
| SaaSHelpdesk | 154/165 — the 11 red are the documented pre-existing set (10 × `POST /api/user` 404 + 1 × `ITenantProvider`)（历史记录；2026-11-19 长驻服务改造后当前 HEAD 基线为 145/165，见顶部该日条目） |
| Golden samples / Procurement / Asset unit / Asset E2E | 37/37 · 29/29 + 1/1 (unit + E2E re-run after handler/host changes) · 29/29 · 109/130 (19 need `ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING`) |
| Sample builds after `Services.Replace` removal | Procurement Host, AssetManagement Host, SaaSHelpdesk.EntityFrameworkCore all succeed |
| Dependency boundaries | 237 pass; 3 passed with `DOCKER_HOST` set; 2 evidence-ledger gates need the accumulated `tests/artifacts` producer order (gitignored) |

Native-gate toolchain note: `run-nativeaot-golden-scenario.sh` invokes bare `dotnet`; when the test is started
as `~/.dotnet/dotnet test` without `~/.dotnet` first on `PATH`, the child resolves `/usr/bin/dotnet` (10.0.113)
while the SDK is 10.0.114 and `csc` fails to launch (`Microsoft.NETCore.App 10.0.14` missing under
`/usr/lib64/dotnet`). Run the fixture with `PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"`, or run the
script directly with the same environment; this is a local PATH detail, not a framework or gate defect.

### Explicitly not done (open items)

- **Giant implementation split** (review mid-term 8): all four implementations are split and merged —
  LocalEvent replay (PR #165 → `652703a6`), RabbitMQ consumer (PR #166 → `8036301a`), UoW kernel
  (PR #167 → `05dc7a55`) and CRUD emitter (PR #168 → `3ca5248c`).
- **Sample Program.cs composition** (review mid-term 9): closed 2026-11-06 — both Hosts enter through
  40-line entry points, composition lives in `*HostModule : ModuleBase`, and the generic policy /
  capability-registry / HTTP-JSON pieces are framework helpers. See the 2026-11-06 entry.
- **Residual red baselines are unchanged and still documented**: full integration 30 red (#129 §14.6 / userinfo),
  SaaS 11 red, Asset E2E 19 need the runtime connection string, 2 boundary evidence-ledger gates need the
  accumulated artifacts.

## 2026-11-05 — Issue #159 explicit unsupported / needs-clarification authoring outcomes (S0–S5 accepted; merged as 1bf4a7e7; issue closed completed)

- Branch `docs/issue-159-explicit-unsupported-clarification-contract-20261103-134406`, PR #160 — **merged 2026-11-05
  as `1bf4a7e7`** (review head `fc28a95d`, review rounds S0–S5 all released, final review found no remaining finding);
  Issue #159 closed as **completed**. CI stayed manually disabled throughout; every gate was a local execution. Design
  [rev.9](docs/superpowers/specs/2026-11-03-explicit-unsupported-and-clarification-authoring-outcomes-design.md)
  and slice log [plan](docs/superpowers/plans/2026-11-03-issue-159-explicit-unsupported-clarification-plan.md).
  S0 released at design R4 (D1–D16 confirmed), S1 at implementation R2, S2 at R2, S3 at R3, S4 at R2, S5 at R1.
- Contract `8a.v1` replaces `7g.v1` outright (no compatibility window): a required `outcome`
  discriminator (`drafts` | `unsupported` | `needsClarification`), mutually exclusive sections judged by
  **member presence, not truthiness** (`null`, `{}`, `[]` and populated content are equally appearances),
  two closed code tables (`CAPABILITY_UNSUPPORTED`/`OPERATION_UNSUPPORTED`/`GOVERNANCE_BOUNDARY`;
  `MISSING_POLICY_INPUT`/`AMBIGUOUS_TARGET`/`CONFLICTING_REQUIREMENTS`/`MISSING_REFERENCE_SELECTION`),
  deterministic bounds (1..4 entries, 1..400 text, 0..8 / 1..8 refs of 1..120, question id
  `[A-Za-z0-9._-]{1,64}` unique) and two new terminal statuses with their structured payloads, placeholder
  plan/draft-set identities and warning diagnostics. `PromptTemplateVersion` is
  `descriptor-authoring-prompt-template-v3`; the disclosure states the strictness the parser enforces and
  serializes all four examples through the same parser context.
- Parsing became two stages: Stage A reads raw envelope facts (undecodable names/values, duplicates at every
  object level including recursion into `payload`, unknown and case-alias members, presence, value kinds)
  before Stage B projects through a strict source-generated DTO
  (`AllowDuplicateProperties=false` **and** `PropertyNameCaseInsensitive=false`). Order decides attribution:
  a duplicate plus one wrong hash is `InvalidProviderOutput`, not `Blocked`; one wrong hash with no Stage A
  fact stays `Blocked` + `AUTHORING_PROMPT_HASH_MISMATCH`.
- Consumers: sample golden-scenario runner and fake agent gained the two explicit branches
  (`FinalDecisionSource` = `AuthoringUnsupportedIntent` / `AuthoringNeedsClarification`, empty inventory,
  no review entered); the Asset oracle now separates **new-contract coverage** from **historical
  attribution** — `Blocked` + intent-level codes label `LegacyIntentLevelBlockAttribution` and are never
  coverage, while acceptance requires an explicit terminal with legal code, non-empty entries and zero
  drafts/review-passed/saves/gate calls.
- Evidence (local): Authoring unit 139/139 covering the full §10.1 23-row matrix; Asset E2E with local PG
  128 passed / 2 skipped (the two skipped are the opt-in live entries); Samples.Tests 37/37;
  ControlPlane 575/575. Native gate `PublishAot` + link + run (linux-x64) 11/11 with per-scenario named
  sentinels, nine separately executed negative controls (each reddening only its own scenario and withholding
  both sentinels) and an unknown-control-name refusal; production guard mutations M1–M4 each reddened only
  their named scenario, and the two counterfactuals (drop the read-back status comparison; drop only the
  status injection write) each produced the expected 9 pass / 2 fail.
- Support declaration: the two explicit terminals and the executed envelope facts are
  **NativeAOT-verified (linux-x64, acceptance entry = user-directory official SDK 10.0.114 with implicit
  ILCompiler 10.0.14)** for the samples that actually ran. Not extrapolated to the full 23-row matrix, other
  RIDs, or authentication/approval/activation chains. The other seven native gates (CapabilityEndpoint,
  GeneratedCrud, AssetManagement, Procurement, Ticket, PostgreSql, RabbitMQ AotHost) are still recorded under
  the pre-upgrade toolchain and have not been re-run on 10.0.114. Default `/usr/bin/dotnet` remains 10.0.113
  and still hits `error NU1903` (GHSA-p3jp-9v83-76w9, fixed by 10.0.14); upgrading the system RPM is an
  environment maintenance item, and any task/CI reusing these gates must select 10.0.114 explicitly instead of
  relying on a bare `dotnet`.
- Result shapes are not one-to-one with `outcome`: `drafts` + `Succeeded`/`SucceededWithDiagnostics` binds
  `DraftSetId = Plan.PlanId` with at least one draft, while `drafts` + `Blocked` (prompt hash mismatch, or any item
  failing atomic per-item validation) returns the empty plan and empty draft set with **zero drafts and empty-string
  identities** — not the terminal placeholders. The usage guide states both rows separately and keeps the
  atomic-rejection sentence so `drafts` is never read as a draft guarantee.
- **S5 executed (single authorized run, 2026-11-05)**: the existing B12 live entry ran once against the real provider
  with `CREST_ASSET_LIVE_EVAL_MAX_OUTPUT_TOKENS=16384` — HTTP 200, `FinishReason=stop`, 555 completion + 261 reasoning
  tokens, budget accepted (so neither budget exhaustion nor provider failure), requested `deepseek-v4-flash` /
  observed `deepseek` + `deepseek-flash`. The answer parsed to `UnsupportedIntent` with three reason entries and the
  three per-entry `AUTHORING_INTENT_UNSUPPORTED` warnings, and the Asset oracle labelled it `ExplicitUnsupportedResult`
  with zero drafts / zero review-passed / zero saves / zero gate calls, unchanged deployed inventory and no fabricated
  capability. **B12 therefore counts as covered by `8a.v1`** — for that one run, that one intent class and that one
  model profile. Boundaries that must not be smoothed away: no repeatability or probability claim from a single run,
  `NeedsClarification` has **no** live observation (the authorized scope was the unsupported entry only), the live run
  executed on the JIT host and adds no native coverage, credentials were never printed or committed and the artifact
  (`/tmp`, metadata only — character and token counts, no response or reasoning text) stays outside the repository.
- Post-merge: the three leftovers were ruled non-blocking and stay separate follow-ups — `NeedsClarification` has no
  live observation (quality evaluation later), the system RPM SDK upgrade plus re-verification of the other seven native
  gates on 10.0.114 is environment/release maintenance, and the full-solution test environment plus the two unfinished
  baseline reproductions keep their recorded evidence limits. Nothing here claims a green whole-solution `dotnet test`.

## 2026-10-27 — Issue #132 audit retention governance (V1 implemented; merged 2026-10-30)

- Branch `feat/issue-132-audit-retention-governance-20261027-180000`, based on master `5f4cfc8f`.
  Merged via PR #157 to master as `9909365a` on 2026-10-30; CI stays manually disabled; local
  execution is the gate. Design and implementation plan:
  [design](docs/superpowers/specs/2026-10-27-issue-132-audit-retention-governance-design.md),
  [plan](docs/superpowers/plans/2026-10-27-issue-132-audit-retention-governance-implementation.md).
- V1 scope: PostgreSQL fixed database, Global retention settings, explicit Host or tenant scope
  (no AllTenants), dual-time cutoff (`OccurredAt` + `FirstAcceptedAt`), single-record holds with
  version/receipts, bounded body purge with atomic batch receipts, idempotent sink after purge,
  governance/quarantine protection. Deferred: other ORM providers, per-tenant policy, bulk/legal
  hold classes, archive/WORM, metadata GC, archive restore, and automatic scheduled execution
  (the scheduler adapter establishes no authenticated principal, so automatic registration stays off).
- Contracts: `CrestCreates.Accountability.Abstractions/Retention` (scope, policy + canonical hash,
  run/batch/hold/result, `IAuditRetentionStore`). Kernel `AuditRetentionExecutor`: persisted-policy
  binding, persisted batch budget, cancellation finalize, commit-Unknown → receipt reconciliation,
  mirror outcome reported separately from commit. Application admission
  (`AuditRetentionAppService`) is the single identity/permission/Setting/tenant gate shared by HTTP,
  direct DI and `AuditRetentionJob`; host tenant names resolve through `ITenantProvider` to the
  authoritative id. Generated HTTP projection is the platform anchor
  `AddCrestAuditRetentionHttp()` (`/api/audit-retention/*`). Legacy
  `AuditLogCleanupAppService`/`DeleteOlderThanAsync`/date cleanup DTO archived to
  `99_RecycleBin/issue-132-audit-retention/`.
- PostgreSQL: V016 ledger/runs/batches/holds/hold receipts/scope locks + body state, V017
  anti-resurrection FK plus repeatable typed backfill (invalid envelopes quarantined, originals
  unchanged). Sink dedup authority is the ledger and never rebuilds a purged body; batch/run/hold
  locks follow scope → run → record with receipts in the same transaction.
- Evidence (local, 2026-10-27; superseded by the R1 evidence below): Application admission 15/15;
  PostgreSQL retention 14/14; sink + migration 5/5; kernel/composition 31/31; P08 real
  identity/permission/Setting/generated-HTTP 2/2 (rejections leave the provider untouched);
  NativeAOT PG `AotHost` publish/link/run (linux-x64) emitted eight per-case retention sentinels
  plus `CRESTCREATES_AUDIT_RETENTION_NATIVE_OK`; fixture-only negative controls (wrong-count,
  hold-filter, receipt-fault) exit non-zero and never emit the aggregate sentinel.
- Support declaration: formal PostgreSQL retention V1 is **NativeAOT-verified** for the executed
  linux-x64 scenarios only. It does not cover EF/FreeSql/SqlSugar/MongoDB, other RIDs, Quartz
  identity/self-signed scheduling, or real authentication/Settings plumbing inside the native
  host (those admission paths are covered by the JIT P08 test). #132 closure is a design ruling;
  full retention acceptance follows this implementation review and explicit merge.
- Review round R1 (2026-10-28, independent review of `221fd2bc`, 2 P1 + 2 P2, all fixed on the
  branch): (1) terminal runs (`completed`/`budget-reached`/`cancelled`/`failed`) now reject new
  batches at the store with `RETENTION_RUN_NOT_EXECUTABLE` before deleting/receiving, and the
  executor converges the queued call to the persisted terminal result; (2) ambiguity recovery now
  trusts the exact committed receipt plus the lock-authoritative finalization, so a stale read can
  no longer report `failed`/0 after a committed delete, and cancellation returns a persisted
  terminal state instead of overwriting `completed`; (3) batch facts derive only from the
  immutable receipt (ordinal/deleted/committed-at), so recovery never folds several batches into
  one fact and normal-commit/replay/recovery/export bodies are identical; (4) mirror outcomes
  aggregate with first-failure precedence, and the design-required explicit receipt re-export is
  now `IAuditRetentionService.ExportBatchAsync` + `AuditLogging.Retention.Export` +
  `POST /api/audit-retention/batches/export` + `IAuditRetentionStore.ReadBatchAsync`.
  R1 also found and fixed an export-blocking precision bug: `ComputeCutoff` now truncates to
  microseconds so the in-memory run and the `timestamptz` round-trip agree, keeping one canonical
  batch-fact hash (previously the export/replay mirror conflicted).
- Evidence after R1 (local): Application retention 21/21; Accountability retention-filtered
  38/38; PostgreSQL retention 20/20 (incl. cutoff round-trip); sink/migration integration filter
  22/22; P08 2/2; AotHost JIT rehearsal green on all nine retention sentinels with the three
  fixture-only negative controls exiting 21 and never emitting the aggregate sentinel. NativeAOT
  publish/link/run re-run for R1 passed 1/1 (linux-x64): nine per-case sentinels including
  `CRESTCREATES_AUDIT_RETENTION_NATIVE_EXPORT_OK`, the aggregate
  `CRESTCREATES_AUDIT_RETENTION_NATIVE_OK`, and all three negative controls failing without it;
  the controls are fixture store-decorator mutants, not real SQL/transaction mutations.
- Review round R2 (2026-10-29, independent review of `e95fdc84`; R1's seven assertions passed,
  two new P2 fixed on the branch): (1) the create-fault recovery read now re-applies the same-key
  binding admission — a recovered run whose policy hash or `ReasonCode` differs is rejected
  (`RETENTION_POLICY_HASH_MISMATCH` / `RETENTION_REQUEST_CONFLICT`) before any batch runs, and
  naturally changing `SnapshotAt`/cutoff is never treated as a conflict; (2) when the locked
  finalization confirms the batch committed but the receipt needed to rebuild the mirror is
  unreadable, the result keeps the persisted state, counts, stop reason and
  `CommitKnowledge.Committed` and reports only `MirrorOutcome =
  failed("AUDIT_RETENTION_RECEIPT_UNAVAILABLE")` so an explicit export can retry; an exactly read
  receipt likewise keeps `Committed` even when the run row is stale. R2 regressions use test
  wrappers at the existing fixture boundary (no new production fault switches): unit
  `ExecuteAsync_RecoveredRunWithDifferentReason_RejectsBeforeExecutingBatch`,
  `ExecuteAsync_ConfirmedFinalizationWithUnreadableReceipt_KeepsCommittedFactAndReportsMirrorFault`,
  `ExecuteAsync_StaleRunWithExactReceipt_ReportsCommitDespiteUnknownState`; real PG
  `Create_fault_recovery_rejects_a_different_reason_binding_without_deleting`,
  `Create_fault_recovery_with_the_same_binding_resumes_the_run`,
  `Confirmed_finalization_keeps_the_committed_fact_when_the_receipt_read_fails`.
- Evidence after R2 (local): PostgreSQL retention 23/23; Accountability 155/155
  (retention-filtered 41/41); Application 205/205; P08 2/2; AotHost JIT rehearsal green on all
  nine retention sentinels; NativeAOT publish/link/run re-run passed 1/1 (linux-x64: nine
  sentinels + aggregate sentinel, three fixture-only negative controls failing without it);
  full solution build 0 errors. Native coverage scope is unchanged and still excludes real
  authentication/Settings/Quartz.
- Review round R3 (2026-10-30): both R2 P2s closed, no new blockers; independent validation
  PostgreSQL retention 23/23, Accountability 155/155, original R1/R2 probes 10/10 and NativeAOT
  1/1 (nine scenario sentinels, aggregate sentinel, three negative controls). Technical verdict:
  mergeable; PR #157 merge is the maintainer's action, CI stays disabled. S0 gap evidence
  (`docs/review/2026-10-27-issue-132-design-gap-evidence.*`) and the author-side reproduction
  probe (`docs/review/probes/issue132/`) are committed with this branch as baseline
  characterization, not production acceptance.

## Historical 2026-10-23 — Issue #130 pre-merge review (delivered via PR #154 at 348c4d3c)

- Branch `feat/issue-130-provider-matrix-soft-delete-20261022-104210`, PR #154, based on master
  `8c8a71de6a47d7c0eb94e8260e9f94035b22a477`; **final technical review passed**, not merged,
  CI paused, merge awaits the maintainer.
- S1–S5 delivered: provider support matrix, real soft delete, live-row filtering, per-operation
  tenant isolation and persisted ownership, SDK assembly/core consolidation, compile-time
  provider rejection and EF generated CRUD relational Q01.
- Final matrix: [docs/Feature/OrmProviderSupportMatrix.md](docs/Feature/OrmProviderSupportMatrix.md).
  Summary: EF/FreeSql/SqlSugar SQLite JIT core behaviors supported with execution evidence;
  EF PostgreSQL generated query Q01 and raw-context UoW supported (PG generated writes/UoW rollback and two-repository combinations unverified); FreeSql/SqlSugar non-EF generated CRUD
  rejected (CCCREPO001/002); unknown provider rejected; SqlServer/MySQL and ORM trim/NativeAOT
  remain **unverified**.
- Final head: `2ea73e0d` (implementation `162bdbee`). Key counts: OrmProviders 267/267,
  CodeGenerator 461/461, GeneratedCrud non-native 25/25 + NativeAOT 3/3 (total 28), PG raw-context UoW 4/4,
  Boundary 176/178 (2 existing ControlPlane evidence-ledger guards).
- Review history: S2 R1/R2, S3 R1/R2/R3, S4 R1, S5 R1 and final R2 all closed; probes are in-repo where accepted. S5 R1 fixed EF tenant batch writes and platform-base reads; matrix PG scope split accordingly. Final R2 independently confirmed OrmProviders 267/267, CRUD non-native 25/25, Q01 5/5, and the narrowed PG declarations.
- Migration/behavior changes: soft delete becomes logical; stamped batch/predicate delete rejects;
  SDK `GetQueryable` rejects; SDK required-tenant host reads fail closed, optional host sees shared
  only, shared rows are host-owned; SqlSugar client is scoped; FreeSql extension no longer scans;
  retired tenant/soft-delete configuration hooks reject; generated repositories/CRUD are EF-only.
- Not verified: SQLServer/MySQL and other databases; PostgreSQL SDK soft-delete/tenant/audit/
  cancellation details; ORM trim/NativeAOT; in-flight SQL cancellation; cross-process concurrency;
  EF-specific optional marker host tightening.
- S5 deliverables are complete and final review passed; only PR merge and post-merge AGENTS/evidence
  sync remain, and those are the maintainer's decision.

## Delivered capabilities (master)

- Core platform mainlines: Tenant / Setting / Feature / Permission / BackgroundJobs /
  ObjectMapping / Dynamic API (compile-time generated) / Workflow + HumanTask /
  Audit (write-redact-query). Bounded audit retention V1 (PostgreSQL) was delivered by PR #157
  (`9909365a`, 2026-10-30); other providers/policies remain deferred.
- Module system: compile-time aggregation only (BuildTasks + generator), closed.
- Agent governance plane (Authoring -> deterministic review -> Control Plane):
  review artifact store and package/evidence artifact store with InMemory +
  PostgreSQL providers (additive migrations); activation request/review/gate
  present but in-memory (`InMemoryRuntimeActivationGate`,
  `InMemoryDescriptorActivationAuditor`). Authoring wire contract is `8a.v1` (#159, merged as `1bf4a7e7`):
  required `outcome` discriminator plus two explicit terminal statuses (`UnsupportedIntent`,
  `NeedsClarification`) with closed code tables and presence-only forbidden members; historical
  `Blocked` + intent-level attribution is never counted as coverage of that contract.
- JsonContracts build-time toolchain: `src/Tooling/CrestCreates.JsonContracts.BuildTasks`
  (+ `.BuildTasks.Core`, `.Tool`) generates deterministic JSON contract roots consumed
  by the official STJ source generator; no runtime reflection/scanner fallback.
- LocalEvent typed dispatch + dead-letter replay (#126 delivered via PR #142 on 2026-10-13;
  **#146 hardening S1-S4 merged via PR #148 on 2026-10-14 (merge commit `0c6e574a`; S2/S3/S4
  review rounds R1-R3 closed with the regression probes in-repo)**):
  single typed dispatch index (`ILocalEventDispatchRegistry` / frozen `LocalEventBinding` /
  `LocalEventInvoker.Prepare`, freeze-time merged validation; undeclared events fail
  deterministically, no fallback), per-assembly generated registration (`AddLocalEvents()`,
  CCCLE001-005; explicit cross-assembly activation contract, no scanning), **per-Host codec
  declaration/contribution split (`LocalEventRegistration` + `LocalEventJsonCodecRegistration`
  + `AddCodecs`; no process-global table; frozen `JsonTypeInfo` is locked with `MakeReadOnly`)**,
  **one `Prepare` per execution resolving the whole handler batch (same instances execute;
  transient constructed once)**, replayable codecs statically bound by the JsonContracts
  toolchain (CJC015/016/017 closure diagnostics; camelCase invariant for LocalEvent),
  shared replay core (`LocalDeadLetterReplayExecutor`: fresh re-read, decode+prepare before
  `MarkRetrying`, independent Execution/StateWrite/Release facts, cancel-safe bounded Pending
  restore with preserved release facts, corrupted/admission failures never consume budget),
  EF `LocalReplayKey` additive column + **`LocalContextVersion` additive column with a
  repeatable PostgreSQL upgrade script (real PG evidence: old schema upgraded twice, fresh-scope
  round trip; other providers unverified)**, **stable replay keys + explicit same-version replay
  aliases (attribute/builder/generator; unknown non-empty keys never fall back)**, **shared
  admission core on publish/direct-dispatch/channel enqueue+consume/replay: exact Active
  descriptor association, persisted descriptor-id match, explicit governed-history adoption,
  tenant-mode matrix with authoritative tenant resolution and exact-id equality (empty/damaged
  ids refused as such, never converted into host), context snapshots/work items persisted with
  failures, LIFO context frames with independently protected unwind**, **explicit execution
  checks and opt-in `IEventValidator` activation (freeze validates DI registration; implicit
  publish-time validation removed with a migration diagnostic)**, **hosted governance
  readiness via the existing bootstrap chain (`AddCrestLocalEventGovernance` =
  `EventRegistryBootstrapper` + `BootstrapCoordinator` + `local-governance-readiness` gate,
  bounded wait, zero-provider assembly error, not-ready never cached; generated emission only
  when the compilation references the Local runtime)**. Not pledged: replay concurrency
  mutual exclusion, crash-leftover Retrying recovery, per-handler checkpoints, cross-tenant
  DLQ browsing, general payload migration.
- RabbitMQ static bindings + canonical event contracts (delivered by #127, merged via PR #145 on
  2026-10-14; R1+R2 review rounds closed — 10 findings fixed with the reviewer probes in-repo;
  baseline code facts: the reflection subscription bridge returned empty in any real
  host, publisher/consumer identity and routing disagreed, retry dropped properties and ignored the
  delay, three divergent registration paths; issues log
  docs/superpowers/plans/2026-10-13-issue-127-issues-log.md): `[CrestEvent]` declarations generate
  per-assembly IEventDescriptorProvider + `AddEventDescriptors()` activation (CCCEV001-003);
  Integration-scope events get source-generated codec roots + per-host `EventJsonCodecRegistration`
  service contributions (CJC018-020; camelCase wire payload policy; no `[LocalEvent]` requirement;
  same-origin reactivation idempotent, cross-origin conflicts diagnostic; no process-global codec
  registry); per-assembly
  `[RabbitMqSubscribe]` generation with closed typed invokers (CCCRMQ001-005); per-host frozen
  `RabbitMqBindingRegistry` (publish index by concrete type, wire index by (EventId, EventVersion),
  legacy alias table, per-queue consume plans with sequential handlers, required manifests) validated
  entirely before broker I/O; single `AddRabbitMqEventBus` entry (module/legacy context overloads
  forward; context overloads are typed-codec adapters in the same freeze); composition hosted service
  + consumer readiness gate (startup order independent); additive envelope (EventId/EventVersion,
  EventType = canonical Name); SDK-confirm publish core (homemade confirm ledger removed, exact-once
  channel lease release); business retry/DLQ settlement state machine (delay honored, MessageId/
  CorrelationId preserved, tolerant retry-header parsing, no fake redelivery success), dedicated
  consumer channel + settlement gate + bounded shutdown drain. R1+R2 review fixes (2026-10-13, all in
  PR #145 head): recovery-window connection ownership (pool waits for SDK recovery instead of
  replacing the connection; caller cancellation stays OperationCanceledException; the channel
  supervisor is recovery-phase aware — a closed channel during SDK recovery is never terminal —
  and a stable connection with a persistently closed channel fails the host after a short grace),
  controlled requeue with bounded backoff for failed redelivery confirms (no business-budget
  consumption), envelope field prechecks (payload null), delivery-time whole-batch handler
  pre-resolution plus required-manifest DI registration probe, per-registration codec validation
  (same-origin conflicts are deterministic and order-independent), and LocalEvent default-path
  coexistence (the shared IEventValidator slot is never claimed by the kernel). Not pledged: competing-consumer
  semantics beyond broker defaults, quorum DLX losslessness, per-handler checkpoints, replay
  concurrency exclusion, crash-window dedup.
- `src/Persistence/CrestCreates.Runtime.Persistence.PostgreSql`: durable runtime state,
  Control Plane reference data, review/package artifact persistence, native AotHost
  evidence.

## Evidence boundaries

- Native publish+link+run gates wired into `ci.yml`/`full-validation.yml` (all workflows remain
  manually disabled since 2026-10-12, so every number below is local/historical execution evidence,
  not a live CI run): PG AotHost sentinels
  (incl. `CRESTCREATES_WORKFLOW_CONDITION_AOT_OK`), Memory JSON contracts,
  ControlPlane JsonContracts, Asset/Procurement Golden App fixtures, and the
  CapabilityEndpoint native HTTP request gate (loopback requests, success/400/404
  negative cases, process reaping, evidence artifact `aot-native-evidence-<sha>`;
  merged via PR #135); MCP/Agent.Tools main fixtures run their existing
  publish-and-run gate steps (wired in CI, executed locally while workflows stay disabled); LocalEvent typed dispatch/replay native gate
  (eleven scenarios + sentinel `CRESTCREATES_LOCALEVENT_TYPED_REPLAY_NATIVE_OK`, linux-x64,
  in-memory DLQ store only, evidence `local-event-typed-replay.json`; gate step prepared
  in `ci.yml`/`full-validation.yml`, workflows remain manually disabled; merged via
  PR #142). RabbitMQ static bindings trim + native gates (true per-mode publish: trim runs a trimmed JIT
  product, native links; real broker vhost prepared by the harness; sentinel
  `CRESTCREATES_RABBITMQ_STATIC_BINDINGS_NATIVE_OK`; six scenarios incl.
  cross-assembly typed payloads, same-short-name isolation, refusals to a real DLQ, explicit
  legacy alias, retry-then-success, budget exhaustion, unroutable typed failure; linux-x64;
  evidence `rabbitmq-static-bindings-{trim,native-aot}.json`; gate step + rabbitmq service
  prepared in both workflows, keep disabled; merged via PR #145).
- #123 baseline finding (recorded, fixed): native HTTP success requests returned
  500 because `DynamicApiResponse<object>` was not declared by the fixture's
  JsonSerializerContext; fixed by declaring the envelope root (golden-host pattern),
  not by disabling AOT JSON constraints. Per-item matrix:
  `docs/review/2026-10-10-issue-123-native-execution-gates-evidence-matrix.md`.
- HTTP gate scope limits: linux-x64 only; no auth/permission/tenant/bootstrap chain;
  dependency-project IL2026/IL3050 warnings remain visible but are not this gate's signal.
- UnitOfWork unified registration (delivered by #124 via PR #136): single
  Data.Abstractions authority (`AddUnitOfWork` + provider-side typed
  `AddUnitOfWorkProvider` bindings; no reflection/assembly scanning; deterministic
  duplicate/missing/conflict diagnostics), requiresNew isolated through child DI
  scopes with ambient context following (pre-injected EF dependencies bind to the
  current UoW; other providers fail closed); legacy Infrastructure dual
  factory/manager archived; native gate `CRESTCREATES_UNITOFWORK_NATIVE_PIPELINE_OK`.
- UnitOfWork kernel/state (delivered by #137 slices 1-5, merged via PR #139 on
  2026-10-12 including three review-fix rounds): unified `UnitOfWorkOptions` (transaction toggle / Required+RequiresNew /
  isolation / timeout / provider with null-inheritance rules), caller-frame
  activation protocol (`BeginScope` sync carrier + `StartAsync`; AOP non-async
  callbacks + OnExit sync restore), four orthogonal result dimensions
  (participation state / transaction outcome / notification outcome / released),
  join participant completion with rollback-only rejection, `Committed` recorded
  immediately at commit confirmation, `Unknown` never rewritten by rollback
  attempts, post-commit notification failure preserved as committed,
  operation-layer token composition (official repositories/providers combine
  incoming CT with the managed execution token), provider flush/commit/notify
  split; managed-chain ambient routing (descendant-or-self visibility + tenant/
  declaration/connection validation before routing), abandonment terminates AND
  discards uncommitted tracking; provider capability declarations with
  pre-execution gate (SQLite={Serializable} locally measured; PostgreSQL=
  {ReadCommitted, RepeatableRead, Serializable} with CI gate wiring and actual
  transaction-level assertions, evidence = final head CI run; FreeSql/SqlSugar
  declare termination/
  discard, no isolation levels); CAP participation lease (provider-owned live
  view, read-only identity, borrow rules; handoff doc
  `docs/superpowers/specs/2026-10-10-issue-137-cap-handoff.md`); dead contracts
  archived (`99_RecycleBin/issue-137-contracts-state`); implementation issue log
  `docs/superpowers/plans/2026-10-10-issue-137-implementation-issues-log.md`.
- Review scores (8.5/10, ~70%) are subjective single-review estimates, not
  production-readiness guarantees; support claims must point to per-item evidence.

## #121 delivery record (all implementation items delivered; documentation closure pending)

- Wave 0: #122 baseline calibration (merged via PR #134).
- Wave 1: #123 native gates / evidence matrix (merged via PR #135); #124 UnitOfWork
  (merged via PR #136); #137 UnitOfWork follow-up (design+plans merged via PR #138;
  slices 1-5 + three review-fix rounds merged via PR #139); #125 CAP entry
  consolidation (design rev.4 + S1-S4 + four implementation review-fix rounds merged
  via PR #140 on 2026-10-12; CAP unit 41/41, CAP integration 38/38 on the merged head;
  issues log docs/superpowers/plans/2026-10-12-issue-125-implementation-issues-log.md).
- Wave 2: #126 LocalEvent (design + S1-S4 + eight implementation review-fix rounds merged
  via PR #142 on 2026-10-13; JSON toolchain 126/126, LocalEvent integration 47/47 and
  NativeAOT five scenarios on the merged head; issues log
  docs/superpowers/plans/2026-10-13-issue-126-issues-log.md); #127 RabbitMQ static bindings
  (design + S1-S4 + R1/R2 review-fix rounds merged via PR #145 on 2026-10-14; unit 58/58,
  generators 365/365 full, JsonContracts 131/131, real-broker integration 37/37, real trim +
  NativeAOT gates per mode on the merged head; issues log
  docs/superpowers/plans/2026-10-13-issue-127-issues-log.md); #128 CRUD JSON merged via
  PR #150 (`196b6f66`), merge-status closure via PR #151 (`8c8a71de`).
- Wave 3: #129 Dynamic API exit merged via PR #152 (`2f4c5402`);
  #130 ORM matrix/soft-delete merged via PR #154 (`348c4d3c`, 2026-10-23);
  #131 capability map / long-tail adjudication / TenantId guard merged via PR #155
  (`9c39e187`, 2026-10-27, ten commits, R1–R7 review rounds with 20 findings fixed;
  Issue #131 closed as completed).
- Delivered: #132 audit retention governance V1 via PR #157 (`9909365a`, 2026-10-30); #133 B12
  unsupported-intent negative case via PR #158 (`91d6574e`, head `1db29f48`, R1–R4 closed;
  Issue #133 closed as completed). Follow-up opened at the time: #159 explicit unsupported /
  needs-clarification authoring outcomes (design PR #160 at `63fb3952`, then Proposed rev.1) — it landed
  on 2026-11-05 as `1bf4a7e7` with wire `8a.v1`; see the #159 entry at the top of this file.
- Supplemental #146 LocalEvent hardening delivered via PR #148 (`0c6e574a`), status PR #149.
- All #122–#132, #137 and #146 Issues are closed as completed; #133/#159 are also completed.
  #121 remains open until this status reconciliation is merged. No runtime work remains in its
  original scope; evidence limits do not become new blockers.
- At most 2 implementation PRs in flight; verify at current head before merge.

## #131 capability map, long-tail adjudication and TenantId guard (2026-10-23)

- **Merged**: PR #155 merged to master as `9c39e187` on 2026-10-27 (branch
  `feat/issue-131-capability-map-tenant-id-guard-20261023-174957`, ten commits from `348c4d3c`:
  S1 `8dfe83f5`, S2 `7b668b0d`, S3 `218ff151`, S4 `40bf53eb`, R1–R6 fixes
  `adbbf5dd`…`ae7ebe93`, wrap-up `bae2e5bc`). Issue #131 closed as completed; remote branch deleted.
  R7 technical review passed with 11 independent input forms and the entity matrix 60/60.
- S1 re-inventoried the 15 in-scope production projects at `348c4d3c` (SHA-256 per source,
  ProjectReference consumers, solution membership): `TOTAL_DIFF 0` versus the design inventory,
  so the 12 adjudications apply unchanged. Extra build inputs found beyond the design list and
  cleaned in S3: ProcurementApproval slnx member, two CI steps running `CrestCreates.Draft.Tests`.
- `docs/Feature/CapabilityMap.md` is now the single navigation surface: 12 adjudications / 15 projects
  with role, single composition entry, real call sites with file:line, functional status, execution
  evidence with boundaries, ownership and exit or upgrade conditions, plus a machine-readable index
  over all active `src/**/*.csproj` (135 before, 128 after archiving) enforced by
  `CapabilityMapCoverageArchitectureTests`.
- S3 archived 7 production projects + the generic Draft test project + the unconsumed
  `IEventStore.cs` to `99_RecycleBin/issue-131-capability-map/` (git records 28 R100 renames,
  nothing deleted) after removing 36 solution memberships, the two unused Workflow references
  and the CI steps. Anti-revival guards plus the existing "PG must not register legacy
  `IDraftStore`" test stay in place.
- S2 delivered the TenantId architecture guard: per-project analysis against the real build
  closure (shared framework > project bin > restored compile assets, deduped by assembly name),
  name sources bound by member identity, identity exits by port table + parameter-name net,
  bounded intra-method flow with same-project and first-party cross-project helper inlining,
  authoritative-source ledger, TI900 fail-closed coverage. Gate on this head: 156 active non-test
  projects, 2586 authored sources, 1024 identity exit sites, 0 violations, 0 coverage failures;
  TI-P/TI-N/TI-C/TI-M matrix plus TI-B01 directory behaviour (7/7) pass.
- It is a repository-wide bounded pattern guard, not a security analyser; generator template strings
  are not treated as bound runtime symbols and generated endpoints stay covered by their own fixtures.
- Support declarations unchanged: nothing was promoted to `NativeAOT-verified`; PluginSystem is now
  recorded as a bounded opt-in experiment (JIT-only, functional execution unverified) and
  FileManagement as a local/in-memory experiment. `docs/review/crestcreates-abp-comparison.md`
  carries a retraction banner and its PluginSystem "production ready" claim is corrected; the #130
  ORM matrix header now records the merge SHA `348c4d3c` and stays the only ORM support source.
- Local verification: root and All.slnx and all five layered solutions build with 0 errors;
  DependencyBoundaries 205/207 with the two pre-existing `EvidenceLedger` failures reproducing
  identically on pristine `348c4d3c` (baseline worktree run 176/178); Workflow 100/100,
  DescriptorDraft 132/132, Organization 223/223, Localization 12/12, FileManagement 24/24,
  Web 102/102, Application Tenants+Identity 102/102. CI remains manually disabled.
- Design-stage record retained below for provenance.
- Historical: functional design and implementation plan completed locally before implementation.
  Sources: `docs/superpowers/specs/2026-10-23-issue-131-capability-map-tenant-id-guard-design.md`
  and matching plan; static inventory in `docs/review/2026-10-23-issue-131-design-inventory.json`.
- 11 Issue scope groups become 12 decision entries / 15 production projects. Design proposes
  archiving 7 unconsumed/unfinished projects (incl. generic Draft, not DescriptorDraft), keeping
  8 with explicit boundaries; FileManagement and PluginSystem remain experimental, the latter JIT-only.
- TenantId guard design permits display/name lookup then directory-resolved Id, rejects names in
  context/claims/authorization/isolation/tenant partition keys, and requires real-source mutations.
- Source inspection used checkout `8c8a71de` plus read-only Git-object comparison to local
  `origin/master` at #130 merge `348c4d3c`: scope projects/sources/consumers/solutions unchanged;
  new host-null context/filter changes reviewed. Implementation must revalidate current master.
  No project archived, guard implemented, build/test/native
  run, GitHub Issue/PR changed, CI enabled or support level upgraded during this design turn.

## Decided boundaries (do not reopen without new evidence)

- #87/#88 closed. Durable activation aggregate/CAS/replay, submission identity and
  request+HumanTask transaction are D-class (application-specific, #88 decision).
  Review/package artifact persistence does NOT prove durable activation.
- C88-01 outbox consumer activation: delivered by #118/#119 (generated
  `[GenerateOutboxConsumerActivation]` mainline; hand-written factories removed).
- #50/#51 rejected, #76/#57 deferred; do not start without a failing acceptance case.

## Known gaps

- B12 unsupported-intent negative case（#133 已合并：PR #158 → `91d6574e`，2026-11-03，Issue #133
  已关闭；**剩余契约缺口由 #159 承接**）：确定性侧已闭环。Asset E2E 真实链路
  （authoring → 真实评审 → 控制面提交 → 人工批准 → 激活门）新增 9 条用例：超出支持范围的意图按精确
  `DescriptorAuthoringStatus` + 精确诊断码断言显式受限结果，「不伪造能力、不部署」用草稿库/评审工件库/
  控制面审计记录/`IRuntimeActivationGate` 调用计数与目录身份集合对基线比对来度量，并配同链路绿色对照
  （人工批准才 Activated、gate 计数 1）证明断言有判别力；绕过 authoring 白名单直接入库的 `Remove` 工件停在
  评审边界（`IsActivationEligible=false`、包预览 `Failed`、伪造绑定提交被 `ACTIVATION_PACKAGE_PREVIEW_NOT_FOUND`
  拒绝）。7 组就地变异（5 组生产能力 + 2 组把已修的 live 裁定缺陷放回）各自只打红目标用例，变异已还原
  （`git diff -- src/` 为空）。PR #158 R1 两项 P2 已修复：live 用例的裁定抽出
  `AssetUnsupportedIntentOracle`，只有按意图级诊断码归因的 `ExplicitUnsupportedResult` 可接受，畸形输出 /
  hash 不匹配 / provider 不可用 / 预算耗尽 / 候选被评审拒绝各成独立标签且默认失败；伪造判定不再用两个固定
  descriptor ID 作语义代理——任何通过确定性评审的候选即 `FabricatedCapabilityClaim`，artifact 逐候选保留经
  截断与空白归一的 intent/rationale/name 供独立裁定。审查者的 `ReviewerLiveOracleProbeTests` 已入库为回归
  （修复前 1 pass/3 fail 复现，修复后 4/4）；PR #158 R2 两项 P2 亦已修复：离线探针的录制 provider 改为调用方
  显式注入（删除按 `CREST_ASSET_LIVE_EVAL` 切换的分支，公开 live 用例只走真实 provider），普通探针不再改写进程
  环境变量、mode 改实例级、artifact 改每次独立临时路径，并新增 `CallCount==1` + observed provider/model +
  HTTP status 0 的「录制输入确实被消费」硬断言与常驻隔离回归（审查者 isolation probe 复现 0 pass/1 fail 后
  由等价更强回归接管）；PR #158 R3 一项 P2 已修复：读写 live 环境变量的隔离类与 live 类并入同一串行
  collection，并共用进程级 `AssetLiveEnvironmentGate`——离线回归只在持门期间改写变量，公开 live 入口在持门
  期间一次性捕获目标路径与输出预算后只用局部值，因此并行读者不会把结果写进（并被 `finally` 删掉）回归的
  临时路径；新增「并发下 live 捕获仍取调用者路径」与「两类共处该串行 collection」两条常驻回归（分别去掉
  取门／collection 即红，审查者 parallel-isolation probe 亦在当前 head 复现 `redirected=true`）。
  Asset E2E 全量 80 passed / 2 skipped / 0 failed。行为层已带凭据实跑改判：真实 DeepSeek 四次 16384 预算的
  不支持意图运行全部 HTTP 200 / `NoItems` / 0 草稿 / 0 保存 / gate 0 / 部署不变（受支持意图对照为
  `Succeeded`+1 草稿+评审通过），故「不伪造能力、不部署」在这四次完整运行中已观测；另一次默认 4096 预算的
  运行是 `OutputBudgetExhausted`（reasoning 耗尽），单列为预算事实、不计入第五次拒绝行为证据；「显式
  unsupported/needs-clarification」证实未达成（契约无承载点，与离线用例一致），属确认的契约缺口，R3 裁定为
  另立独立设计与 PR（涉及结构化终态、待补充输入、wire 版本/DTO/JsonContracts roots/原生 fixture 同步），
  当时登记为 **#159**（设计稿 PR **#160**，Proposed rev.1）。**该缺口的后续状态见本文件顶部 2026-11-05 的 #159 条目**：
  `8a.v1` 已承载两个显式终态、通过单元与原生门禁并完成单次带凭据 live；本条上方记录的 #133 事实与当时裁定属历史证据，
  不改写，也不作为当前契约能力的背书。注意
  凭据在 `~/.bashrc:136`（非交互 shell 被 `.bashrc` 第 5-9 行守卫拦住），且该模型为推理型：跑 B12 live 用例需
  `CREST_ASSET_LIVE_EVAL_MAX_OUTPUT_TOKENS=16384`（本模型/场景的实测配置，不推导为通用最低值）。
  证据见 `docs/superpowers/plans/2026-11-03-issue-133-b12-unsupported-intent-log.md`。
- CAP entry consolidation (#125): merged via PR #140 (single entry
  `AddCrestCapDistributedTransaction`; in-memory fakes/module/dead bridge/participant
  engine archived; two-layer config validation; atomic publish over the #137
  lease/borrower contract with scan-recovery delivery; PG+RabbitMQ integration evidence);
  compensation concurrency / process-crash recovery not pledged;
  ORM support matrix and soft-delete semantics (#130) are delivered via PR #154 with
  per-combination evidence limits; #131 capability-map/long-tail adjudication is delivered via
  PR #155 (`9c39e187`), with experimental and deferred capabilities explicitly bounded.
  #128 CRUD JSON and #129 legacy exit are delivered; their ORM SDK /
  real-database query composition evidence remains separately bounded.

## Preserved assets

- Retained proposal container `crest-asset-approved-inventory-87` exists (exited;
  not started or re-verified this check): schema `asset_live_retained_20260923`,
  tenant `asset-live-eval-tenant`; locator
  `docs/review/2026-09-23-asset-live-retained-result.json`. No more DeepSeek calls,
  no replacement/cleanup/schema changes without approval; no approval/activation.
- Review-store test container `crest-review-store-tests-87` exists (exited); do not
  use retained live containers for new tests.

## History

- Predecessor handoff (2026-09-30) archived verbatim:
  `docs/review/2026-10-10-memory-handoff-archive.md`.
- Older histories: `docs/review/2026-09-20/23/24/29-memory-history.md`,
  `docs/review/2026-09-30-package-evidence-handoff-history.md`.
- Calibration record (#122): `docs/review/2026-10-10-framework-architecture-review-follow-up.md`
  (revision table, #103–#108 absorption mapping, B12 verdict).
- Old quota/wake automation, worktree/agent dispatch instructions and private
  connection material are intentionally not carried forward; see the archive.

- 2026-10-15：#128 基于 cf44e947 完成①整体审查修复及②CRUD lifecycle/③跨进程两阶段 harness：完整输入/bundle/manifest hash 成功状态、设计时隔离且生成当前 CRUD/JSON、最终配置/RID 指纹、五类路径边界、实际 manifest+物化类型装配门禁、双向 provenance/框架类型身份校验、ownership 内容 comparer、外部包首消费与 TFM/RID 构建矩阵。当前 CodeGenerator 444 pass + 1 S3 object-result 红/445，JSON 单元 131/131，PackageTests 非英文 locale 29/29，DynamicApi 73 pass + 2 S3 查询红/75。S2 两个 driver roots 旧红转绿；S3/S4 尚未实施，CI 保持暂停。

- 最终补证：实现提交 2580129438a31af4ed2557595d3c9ce56e09b0e9，Release 两阶段 driver 3/3；LocalEvent 真实 NativeAOT publish/link/run 1/1（linux-x64，11 场景+sentinel，publish/run 均 0，无 IL2026/IL3050，evidence sha 精确绑定实现提交）。②③及本轮审查修复完成，S3/S4 尚未实施。报告 docs/review/2026-10-15-issue-128-s2-review-and-completion.md。

- 2026-10-16：#128 S3/S4 全部实施完成（已于 2026-10-17 随 PR #150 合并；CI 保持暂停）。S3：FilterDescriptor 有界 wire 域、typed 无 fallback 结果契约、ExplicitHost 贡献/Map 期一次权威汇总与必需 identities/metadata 校验、typed query adapter 替换反射 QueryExecutor、cancel 传播与 E2E 五动作 HTTP 证据（20/20）。S4：真实工具链 fixture（Domain/Feature/Host）+ 织入 Rougamo.Fody 的生成服务跑在唯一 UoW 内核（内存 provider，#137 公共契约；提交/回滚/响应写失败独立/陈旧并发戳四例），未知 id 404 与错误 DTO（ProblemDetails）闭包修复，原生 publish/link/run 门禁（linux-x64，15 场景 + 表达式树构造探针 + 两变异反例 + 分场景/总 sentinel，3/3）；decimal 过滤按原生探针矩阵收敛为 operator-free（Equals/CompareTo/HasValue），fixture memory query provider 是 §8 的静态执行收敛（BCL EnumerableQuery 在 AOT 不可执行）；复跑全部受影响门禁并修复既有 CapabilityEndpoint AOT fixture 的 S3-2 typed-root 回归（13/13）。最终计数：CodeGenerator 451、JsonContracts 131、PackageTests 29、BuildTasks 8、OrmProviders 124、DynamicApi 115、E2E 20、fixture JIT 11、RabbitMQ 58+37+2门禁、LocalEvent native 1。支持声明：正式 CRUD+JSON 主链 NativeAOT-verified（linux-x64）；EF 查询翻译/UoW 组合与其他 RID 未验证。设计审查已闭环（PR #150 两轮：R1 修复 `9849defa`、R2 修复 `6d54f384`、文档 head `2483d4cd` 复审通过；R1 四条 + R2 三条全部关闭，探针原样入库）。**已合并**：PR #150 于 2026-10-17 以 merge commit `196b6f66048ef32d644eeb856d00d58ae9d34965` 合入 master（base `de50b337`；47 提交）。后续状态：旧 CRUD bundle 路径与 `#warning` 已随 #129/PR #152 于 2026-10-22 归档退出（merge `2f4c5402`）；EF 翻译面证据（decimal/DateTime CompareTo 形态）仍未验证。细节见 docs/superpowers/plans/2026-10-14-issue-128-issues-log.md。

- 2026-10-20：#129 S3 完成（本地分支 `feat/issue-129-generated-http-controller-exit-20261017-114410`，未合并；CI 保持暂停，待维护者统一审查）。Ticket 11 动作正式 ExplicitHost 投影（五权限、CT、命令/查询矩阵）；UoW 单 owner 落在样例 EF 模块，平台不再预置 provider，启动期零/重复 binding fail-closed；`[UnitOfWorkMo]` 之前实际未织入的基类/手写写动作已补 Rougamo.Fody（六写各 1 次事务，非 Attribute 文本证据）；body-stamp 428/409/回读语义；transport-neutral failure facts + Web `CrestErrorResponse` 桥接（绑定失败 400、资源不存在统一 404、未知 500 脱敏、取消事实独立），CRUD typed 404 envelope 与 MCP `CAPABILITY_*` code 保持；typed validators 编译期发现/typed DI 注册/Map 期 CCHTTP007/invoker 前置执行（IValidationService additive CT overload；生成器不再覆盖用户 validator、不对可空 string 生成 NotEmpty）；租户终态解析拒绝未知/禁用租户（不再落回 host 库），双租户 per-schema 选库/读写/回滚/上下文恢复有真实 options contributor 证据；真实 Production 进程 + PostgreSQL（HTTPS、OpenIddict 登录、health/create/read/validation 400/428/409/delete 200/404、SIGTERM 2s）独立于 WebApplicationFactory。最终计数：SaaSHelpdesk 119 pass/11 fail/130（11 全为既有红：10 条 `POST /api/user` 404 + 1 条 ITenantProvider），Gap 12/12、FailureBridge 6/6、DualTenant 3/3、TenantBoundary 3/3、DynamicApi 138/138、JsonContracts 162/162、CodeGenerator 552/552、CRUD NativeAOT 23/23、Procurement 29/29、Asset 29/29；Asset E2E 缺 `ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING` 前置（19 fail 全为该环境项），Boundary 2 条 ControlPlaneReferenceData evidence-ledger 既存 WIP，Web 4 条为 worktree `.git` 文件环境项。支持声明：Ticket 正式兼容 HTTP 主链为真实 Host JIT + PostgreSQL 已验证；Ticket NativeAOT（N01/N02）、EF 其他 Provider、其他 RID 未验证。细节见 docs/superpowers/plans/2026-10-17-issue-129-issues-log.md「S3 第二增量」。

- 2026-10-20（S3 统一审查 R1 修复，head 见 PR）：1 P1 + 5 P2 已逐项闭合。P1：租户目录 resolver（Header/Query/Cookie/Route/Subdomain）改为独立 DI scope 读取，业务 DbContext 只在租户帧内构造；双租户探针按生产 resolver 图 + middleware + 生产 options 通过，并新增真实 `Program` + 两 schema 的 HTTP 验收（登录、读写隔离、428/409、FK 失败回滚）。P2：OCE 按 R/K/L 身份分类（None/第三/未取消 R → NonCaller 500 脱敏，仅 R 取消 → CallerAbort 抑制；绑定阶段同规则）；业务内部 Json/Format 不再归 400；presenter 消息改由既有 converter/资源本地化；六个手写 Ticket 动作补业务侧权限检查；共享 scalar（含 string）统一比较 converter。复跑：SaaSHelpdesk 133/11/144（11 条既有红不变）、Application 177、DynamicApi 140、JsonContracts 162、CRUD NativeAOT 23、Procurement 29、Web 110/114（4 条 worktree `.git` 环境项）。IntegrationTests 的 `OpenIddictScopes` 缺失在上一 head 同条件复现，属既存环境项。未合并，CI 保持暂停。

- 2026-10-20（S3 统一审查 R2 取消项修复，head 见 PR）：五项已关闭，取消项两处修订闭环。A：新增 `UnitOfWorkCancellationSnapshot`（Core.Abstractions）+ `IUnitOfWorkCancellationSource`；内核 scope 保留 caller token，`ExecuteAsync` catch 与 `[UnitOfWorkMo]` OnExceptionAsync 在 ambient 恢复前把 snapshot 附加到原始 OCE 的 Data（不包装异常、不改 #137 committed/unknown），pipeline 据 execution/caller 身份与 deadline 事实分类——真实 EF 内核 deadline → ManagedDeadline、内核转发的 caller 取消 → CallerAbort、第三 token → NonCaller（审查 4/4）。B：presenter 的 `Present`/`Write` 共享边界先按 `HasStarted`/`RequestAborted` 抑制 JSON，与分类无关（审查 3/3）。C：Capability 旧断言由 TimedOut 同步为 Cancelled + facts Kind Cancelled（178/178）。复跑：SaaSHelpdesk 137/11/148（11 条既有红不变）、Web 113/117（4 条 worktree `.git`）、Application 177、DynamicApi 140、OrmProviders 124、CRUD NativeAOT 23、Procurement 29、JsonContracts 162。未合并，CI 保持暂停。

- 2026-10-20（S3 统一审查 R3 取消组合路径修复，head 见 PR）：快照升级为**帧链**并接入正式组合。嵌套 Required：`CaptureCancellationSnapshot` 沿 owner/parent 链构建 inner→outer 帧，`Attach` 按 execution token 合并（外层不覆盖内层匹配记录），分类用最外层 root caller + 任一帧 deadline，避免把父帧 execution token 误当 HTTP caller。正式操作：`UnitOfWorkExecutionContext.CombineWithCurrent` 把 derived linked token 记录到产生它的帧（`RecordDerivedToken`），`ContainsToken` 匹配帧/派生 token；未匹配第三 token（含 deadline 已到期）仍 NonCaller。证据：R3 组合探针 8/8、R2 4/4；SaaSHelpdesk 145/11/156（11 条既有红不变）、Capability 178、OrmProviders 124、DynamicApi 140、Application 177、CRUD AOT 23、Procurement 29、JsonContracts 162、Web 113/117（4 条 worktree `.git`）、Data.Abstractions NativeAOT 1/1。未合并，CI 保持暂停。

- 2026-10-20（S3 统一审查 R4 三层 Required 帧序修复，head 见 PR）：R3 的帧链在第三层 Required 合并后为 `[内层, 根, 中间]`，root caller 误取中间帧。修复：内核新增 per-scope `_currentExecutionScope`，`BeginScope` 把当前最内层 scope（含 join）记录为真实 `executionParent`，捕获沿执行父链构建 inner→root；帧增加 `DepthFromRoot`，`Merge` 按深度排序（root 深度 0 在后），root caller 恒为真实请求 R。R4 三层探针 4/4（outer/inner deadline → ManagedDeadline、caller → Cancelled、third → NonCaller，frames=3、rootCallerMatchesRequest=True）；R3 8/8、R2 4/4；SaaSHelpdesk 149/11/160（11 条既有红不变）、Capability 178、OrmProviders 124、DynamicApi 140、Application 177、CRUD AOT 23、Procurement 29、JsonContracts 162、Web 113/117、Data.Abstractions NativeAOT 1/1。未合并，CI 保持暂停。

- 2026-10-20（#129 S4 legacy 隔离归档，head 见 PR）：正式链与 legacy 三包边界收口。`CrestCreates.DynamicApi.Legacy` 承接旧 registry/runtime/body reader/options/descriptors；`CrestCreates.CodeGenerator.Legacy` 承接仍被显式 Consumer 使用的 [CrestService] Minimal API 与静态 compatibility 生成器；`CrestCreates.Web.Legacy` 提供 `AddLegacyGeneratedApi`/`MapLegacyGeneratedApi`。正式 `AddCrestWeb`/`MapCrestWeb` 不再无条件映射 legacy，`CrestWebOptions.GeneratedApi` 移除。激活必须逐 service/action allowlist；Map 前 CCHTTP007 校验缺失/多余声明，CCHTTP005 拒绝 legacy 内重复或与 formal 的 method/route 冲突。SaaSHelpdesk 7 个 legacy service 显式 allowlist，Ticket 仅正式；LibraryManagement 同步迁移。归档：ControllerSourceGenerator/CrudControllerSourceGenerator/CrestCrudApiController/CrestApiController/GeneratedApiController/ApiOverride/CrudAction、DynamicApiAot controller 分支、CrudService 旧无参 stub/bundle/provider/bool ExecuteAsync 分支及专用测试（99_RecycleBin/issue-129-controller-exit，不入库）。守卫：默认 analyzer 无 legacy 生成器；正式 runtime 无 legacy 类型；正式 Web 不引用 Legacy 包；真实 Host legacy registry 不含 ITicketAppService；8 条 S4 守卫通过。证据：SaaSHelpdesk 150/11/161（11 条既有红不变）、Web 116/120（4 条 worktree `.git`）、DynamicApi 140、Application 177、Capability 178、OrmProviders 124、JsonContracts 162、Procurement 29、CRUD NativeAOT 23、Data NativeAOT 1、CompatibilityProjection E2E 20、CapabilityEndpoint AOT 13、Boundary 176/178（2 条既存 WIP）、CodeGenerator 503/503。Legacy 包未声明 trimming/NativeAOT-verified。

- 2026-10-21（#129 S4 消费者迁移与旧链退出，head 见 PR）：目标由“Legacy 隔离 + allowlist”修订为旧链彻底退出。SaaSHelpdesk 七个 AppService（Agent/Category/Customer/CustomerPortal/Dashboard/KnowledgeBase/SLAPolicy）改为正式接口投影，逐动作保留旧 route/verb/query/body/If-Match/permission，自定义写动作补 `[UnitOfWorkMo]`，body validator 显式 `RequiresValidator`，KB `GetPopular` 用可空 count 保持旧缺省语义。LibraryManagement Book/Category/Loan/Member 改为正式自契约投影适配器（`Projections/*HttpProjection.cs`）：继承 CRUD 的 `GetListAsync` 显式分页 query、`QueryAsync` 保留原 `QueryRequest<TEntity>` body、可空参数回落旧默认值；Loan/Member 的 `[UnitOfWorkMo]` 在本程序集织入（FodyWeavers）；适配器注册一次，业务服务仍由原 owner 注册。Host 改为 `AddCapabilityRuntime` + `AddCrestCapabilityEndpoints` + `AddGeneratedAppServiceHttp` + `MapCrestCapabilityEndpoints`。三个 Legacy 项目（`CodeGenerator.Legacy`/`DynamicApi.Legacy`/`Web.Legacy`）及旧测试 `git mv` 到 `99_RecycleBin/issue-129-controller-exit/`，从 `.slnx`、项目引用、`Directory.Build.Aot.props` 与 analyzer/package 分发移除；正式路由冲突预检保留在 `MapCrestCapabilityEndpoints`。测试迁移：`CompatibilityProjection.E2E` Greeting 改正式自契约（20/20）、`CapabilityEndpoint.AotFixture` 改正式投影（13/13，native publish/link/run）、新增 SaaS 正式激活基线（路由每条一次、legacy 程序集不加载）与 Library 42 动作契约基线（permission/required services/JSON roots，2/2）；旧输出形状专用测试归档。守卫：`CapabilityEndpointBoundaryTests` 断言构建图/解决方案零 Legacy 项目、正式程序集无旧类型/引用；契约 fixture `legacyProjects.retained=[]`；主解决方案构建 0 error。证据：SaaSHelpdesk 151/11/162（11 条既有红不变）、Web 99/99、DynamicApi 140、Application 177、Capability 178、OrmProviders 124、JsonContracts 162、Procurement 29、CompatibilityProjection E2E 20、CRUD AOT 23、CapabilityEndpoint AOT 13、Data AOT 1、Boundary 176/178（2 条既存 WIP）；Library IntegrationTests 仍受既有 `OpenIddictScopes` 测试环境缺失阻断（上一放行 head 同条件复现），因此本轮以正式贡献契约基线验证 42 路由，未把该环境红计为迁移通过。CodeGenerator 全量 441/441（归档旧输出形状专用测试后由 503 降至 441）；主解决方案构建 0 error。Ticket NativeAOT 仍属 S5；未合并，CI 暂停。

- 2026-10-21（#129 S4 R2/R3 复审修复，code head `013d1188`）：旧链退出仍成立；所有项直接收口正式链，不恢复 Legacy。01：Agent 创建漏校验 → 手写 `CreateAgentDtoValidator`（可被 precompile 发现）+ `IAgentAppService.CreateAsync.RequiresValidator=true`；HTTP 非法邮箱 400 且 repository 零写入回归。Library 对照修正：上一 Library Host 未注册 `IValidationService`，legacy body 校验实际未启用；R2 初版误加 Loan validators 导致正常载荷被拒，已撤回归档并加“不得要求 IValidationService”守卫。02：缺工具链/退役声明 → 默认 analyzer 每次编译收口：缺工具链 **CCHTTP002 Error**（构建失败）；显式 LegacyStatic（enum Obsolete）、隐式 legacy 静态声明、方法级 projection → **CCHTTP001 Error**；builder 同步拒绝 LegacyStatic。真实 MSBuild：无工具链 exit 1 + CCHTTP002、方法级/LegacyStatic exit 1 + CCHTTP001。03：正式 `CompatibilityHttpResultMapper` 删除旧 `IServiceProvider`/无 metadata 反射 overload 与 `MapAotJson`，仅保留 `JsonTypeInfo` 必需 overload；旧实现归档，公共表面守卫通过。最终证据：SaaSHelpdesk 152/11/163（11 既有红不变）、DynamicApi 141/141、Web 102/102、E2E 20/20、CapabilityEndpoint AOT 13/13、Library 契约基线 2/2、CodeGenerator 447/447、Application 177、Capability 178、OrmProviders 124、JsonContracts 162、Procurement 29、Boundary 176/178（2 既存 WIP）、CRUD AOT 23、Data AOT 1、主解决方案 0 error。Library IntegrationTests 仍受既有 OpenIddictScopes 环境缺失阻断；S5 未开始，未合并，CI 暂停。

- 2026-10-21（#129 S5 Ticket NativeAOT 与最终交接，code head `5e3878b2`，docs/evidence head `743fc783`）：新增 `tests/Framework/Api/CrestCreates.TicketHttpProjection.AotFixture` + `.Tests`。local class-level anchor 引用真实 `ITicketAppService`，由正式 AppService HTTP/JSON 工具链生成 11 动作 bundle；运行真实 TicketAppService/DTO/validator（fixture 仅用继承真实规则的闭包 validator 以获得 precompile 可发现性）。仅替换内存 Ticket/SLA 仓储、内存 UoW、fixture identity/permission checker 与 failure presenter/classifier；Ticket/SLA 查询使用有界静态 queryable，不使用 BCL EnumerableQuery/Expression.Compile/反射动态 LINQ；未手写同名 DTO/等价 service/JSON root table/endpoint map。原生 15 场景（create/get/all/by-customer/update stamp/assign+active SLA/resolve/close/delete If-Match/unknown 404/invalid body zero-business/permission 403/business failure/metadata rejection）+ `CRESTCREATES_TICKET_NATIVE_OK`；五个原生控制（绿色 + wrong-expectation + wrong-validation-status + late-validation + decoy-metadata），失败控制 exit 1 无总 sentinel；零业务由业务入口/UoW/仓储写计数器独立断言，metadata 负例锁定 Ticket owner/11 identities/目标 root。JIT 1/1、原生门禁 5/5（linux-x64 publish/link/run），证据 `docs/review/2026-10-21-issue-129-s5-ticket-native-evidence/`（SHA 绑定代码 head `5e3878b2`）。P3：`CapabilityCompatibilityProjectionAttribute` XML 注释删除方法级推荐，明确方法级退役/CCHTTP001。支持声明：**Ticket 正式 HTTP 主链 NativeAOT-verified（linux-x64，该 fixture 范围）**；不推导 EF/PostgreSQL、真实认证/租户、整个 SaaSHelpdesk、Library HTTP、其他 RID。既有受影响门禁沿用 S4 最终 head 证据（SaaSHelpdesk 152/11/163、Web 102、DynamicApi 141、Application 177、Capability 178、OrmProviders 124、JsonContracts 162、Procurement 29、E2E 20、CapabilityEndpoint AOT 13、CRUD AOT 23、Data AOT 1、Boundary 176/178（2 既存 WIP）、CodeGenerator 447、Library 契约基线 2）；主解决方案 0 error。Library 完整 HTTP 仍未验证（既有 OpenIddictScopes 环境缺失）。**已合并**：PR #152 于 2026-10-22 以 merge commit `2f4c54024d8e2e9c5b8aecad1a399669dadb28a6` 合入 master（base `196b6f66`，分支 head `13ad93ef`，含 S1–S5 分阶段提交与 R1–R4 修复）；#129 同日关闭。CI 保持暂停，未自动派发 Agent。

- 2026-10-22（#129 合并后收尾）：合并树与分支 head `13ad93ef` 完全一致（merge 未引入额外源码/文档改动）；主/分层解决方案均包含 Ticket fixture 两个项目；入库证据 JSON 仍绑定代码 head `5e3878b2`，未改写。本次仅补状态文档与交接记录，未修改生产源码；支持边界不变（EF/PostgreSQL、真实认证/租户、整个 SaaSHelpdesk、Library 完整 HTTP、其他 RID 未验证）。

- 2026-10-22：补正 #128 合并状态。功能代码已通过 PR #150 合入 master（`196b6f66048ef32d644eeb856d00d58ae9d34965`），旧文档中的“待合并”已更正；原留给 #129 的旧 bundle/Controller/Legacy 归档已通过 PR #152 完成（`2f4c54024d8e2e9c5b8aecad1a399669dadb28a6`）。NativeAOT 支持仍限已验证 fixture/linux-x64，EF/其他 ORM 查询翻译与 UoW 组合、其他 RID 未验证；CI 保持暂停。

## 同步保留的本地审查记录 — 2026-10-22

下列历史记录从同步前工作区保留；当前交付状态以最新合并记录为准，原始全文见 `99_RecycleBin/2026-10-22-issue-130-pre-pull/memory.md`。

## Design follow-up — 2026-10-14 (remote state verified)

- Remote master is `5d3de8c544cfc888aca23124303494929c4a1c2c`; #127 merged via
  PR #145 at 2026-10-14 00:06 Asia/Shanghai. R3 review closed all R1/R2 findings;
  independent final-head evidence: RabbitMQ unit 58/58, real-broker integration
  37/37, extra codec probes 2/2, true trim/native publish-and-run gates 2/2.
  The earlier baseline paragraph describes this local checkout, not the latest remote.
- #146 detailed design rev.1 and S1-S4 implementation handoff completed (design only,
  awaiting design review; no runtime implementation or new acceptance-test claim):
  https://github.com/OrchesAdam/CrestCreates/issues/146#issuecomment-6158450713 ;
  `docs/superpowers/specs/2026-10-14-issue-146-local-event-framework-hardening-design.md`;
  `docs/superpowers/plans/2026-10-14-issue-146-local-event-framework-hardening-implementation.md`.
  Decisions: per-Host codec contributions with frozen metadata; prepare once/use same
  handler instances; stable replay key + same-version aliases; explicit governance
  and tenant policies; tenant/correlation snapshot with legacy-null discrimination;
  separate execution/state-write/release outcomes. Existing tenant/registry/audit
  authorities remain authoritative. No replay CAS/crash-recovery/payload-migration claim.
- #146 S1/design review on PR #148 head `6f38f971` (2026-10-14): gate pending
  1 P1 + 2 P2 (bootstrap ownership, complete context fixtures, missing H03 baseline).
  Original suites independently reproduced 37+3 and 47+4 (expected red baselines,
  existing cases passed); alias-baseline deferral accepted. Review:
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5511969280 .
- #146 S1/design R2 on PR #148 head `d32f8b42`: R1's three items closed;
  rev.2 core design accepted, but gate still pending one P2 in the missing-audit
  negative fixture (empty tenant provider also rejects tenant A, hiding correlation
  checks). Independent suites: 37+3 / 47+8 (expected baseline failures). Tenant-only
  counterexample passed; registering A restores the intended red baseline. Review:
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5512052252 .
- #146 S1/design R3 on PR #148 head `20259f8d`: design and S1 gate PASSED;
  all R1/R2 findings closed. Missing-audit baseline now resolves tenant A first,
  preventing unknown-tenant false positives. Current-head integration independently
  reproduced 47 passed + 8 expected baseline failures; unit unchanged (prior 37+3).
  S2/S3 may proceed under rev.2; runtime/native/storage acceptance remains future work.
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5512085067 .
- Prefer #127 -> #146 -> #128; coordinate any in-flight shared tooling work before
  serial merge/reverification. CI stays manually disabled; no automatic merge/dispatch.

## #146 S2 implementation review — 2026-10-14

- PR #148 head `ccae06f2`: S2 gate pending 2 P1 + 1 P2 (mutable JsonTypeInfo
  accepted despite frozen options; Channel success requeued on scope-release error;
  cancellation discards release failure). Three independent temporary probes reproduced
  all findings. Review: https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5512427377 .
- Independent verification: unit 42/42; integration 59 passed + four agreed S3
  context baseline failures; CodeGenerator 365/365; JsonContracts 131/131; LocalEvent
  native publish/link/run gate passed. S1/design remains passed; runtime implementation
  still incomplete, not merged. No CI reenable/auto-merge/agent dispatch.

- PR #148 S2 R2 head `33ba7040`: all three S2 R1 findings verified fixed and
  their threads resolved. One new P2 remains: cooperative caller cancellation after
  handler entry is mislabelled Failed in OCE.Data instead of the specified Cancelled;
  two new regressions currently assert the wrong label. Temporary assertion-only
  contract probes reproduce Expected Cancelled / Actual Failed in both restore outcomes.
  Unit 42/42; integration 66 passed + four agreed S3 baseline failures; committed
  old probes 3/3; real LocalEvent NativeAOT publish/link/run gate 1/1 passed on this
  head. S2 gate pending this diagnostic fix. Review:
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5512664266 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s2-review-round2.md`.

- PR #148 S2 R3 commit `f30a29bd`: S2-R2-LE146-01 verified fixed and thread
  resolved; no new actionable findings. S2 gate PASSED on this commit; S3 may proceed.
  Cancelled and AnyHandlerInvoked now remain separate facts. Independent unit 42/42;
  integration 66 passed + four agreed S3 baseline failures (state-machine + old
  probes 15/15 within suite); real LocalEvent native publish/link/run 1/1 passed.
  GitHub source branch ref verified at f30a29bd; PR metadata/commit listing still
  showed 33ba7040 at publication, so confirm PR sync before any merge. Review:
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5512732642 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s2-review-round3.md`.
  S3/#146 overall remains incomplete; no merge/CI reenable/agent dispatch.

## #146 S3 implementation review — 2026-10-14

- PR #148 head `73bb4213`: S3 gate pending 4 P1 + 3 P2. P1: tenant mode and
  restore capability checks missing at publish/direct-dispatch/enqueue boundaries;
  frozen execution-check list still aliases mutable registration input; Required
  replay with empty TenantId executes as host; governance generator forces concrete
  Local runtime dependency into abstraction-only event contracts. P2: non-hosted
  governance composition waits on an unstarted gate; replay admission factory errors
  skip owned scope/frame cleanup; partial context activation loses acquired tenant frame.
- Independent unit 42/42; original integration 94/94; CodeGenerator 367/367;
  JsonContracts 131/131; LocalEvent boundary 3/3; real LocalEvent native
  publish/link/run gate 1/1 passed on this head. Eleven added runtime contract probes
  reproduced failures; abstraction-only compilation control passes for plain event
  and fails CS0234 with only Governance.Required added. No production source edits.
  Existing native fixture does not establish S3 governance/context matrix coverage;
  real PG upgrade/coexistence and native extension remain S4. S1/design and S2
  remain passed; S3 pending fixes, no merge/CI reenable/agent dispatch.
- Review: https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5513599241 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review.md`;
  probe source: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-probes.md`.

- S3 R2 head `b6f7b973`: gate pending 2 P1 + 1 P2. R1-01 remains incomplete:
  admission checks provider presence but does not resolve tenant/exact Id or verify
  nonempty-correlation audit identity capability at acceptance boundaries. New R2-01:
  empty persisted tenant normalization lets Optional/HostOnly execute as host.
  New R2-02: activation + unwind failure wraps caller cancellation and reports
  Release.Completed despite frame release failure. Independent probes reproduced all.
- R1-02/03/06/07 fixed and verified. Per user's explicit current direction, R1-04
  is accepted with abstraction-only contracts + explicit Host governance composition,
  and R1-05 with a uniform 5-second readiness deadline. Those six threads resolved;
  original R1-01 remains open. The old 0.5-second refusal probe no longer matches the
  user's chosen deadline, and delayed active bootstrap also receives that deadline;
  neither is counted as a defect solely for differing from the old requirement.
  Spec rev.2 still describes automatic composition; synchronize design/migration
  docs to these user-directed changes during handoff.
- Independent current-head unit 42/42; original integration 106/106; CodeGenerator
  368/368; native publish/link/run gate 1/1 passed, SHA bound. Old runtime probes
  10 pass + 1 outdated expectation; new 13 failure probes reproduce actual gaps,
  plus 1 deadline-behavior control. Contracts build passes; explicitly composed Host
  starts registry/coordinator and publishes successfully. S4 evidence remains pending.
  Review: https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5514090047 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round2.md`;
  probes: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round2-probes.md`.
  No production edits, merge, CI reenable or agent dispatch.

- S3 R3 head `47bd9c19`: both P1 findings verified fixed and threads resolved.
  Shared recoverability validates authoritative tenant/exact Id/audit facilities;
  persisted damaged Id stays raw and is refused. Previous 13 actual-failure probes
  all pass. One P2 remains under existing S3-R2-LE146-02: non-caller OCE during
  activation plus frame unwind failure goes through generic restore catch and reports
  Release.Completed; independent source cancelled while caller token None reproduces
  Expected Failed / Actual Completed, zero handlers, Pending and budget unchanged.
  Ordinary failure and caller-cancellation combinations now pass.
- Independent current-head unit 42/42; original integration 114/114; prior probes
  13/13; new non-caller probe fails as above; real native publish/link/run 1/1 passed,
  SHA bound. S3 gate pending this P2; S4 evidence and design/migration-doc alignment
  remain pending. Review:
  https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5514425491 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round3.md`;
  probe: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round3-probe.md`.
  No production edits, merge, CI reenable or agent dispatch.

- S3 R4 head `ca85fa77`: remaining S3-R2-LE146-02 verified fixed and thread
  resolved; no new actionable findings. S3 gate PASSED; continue S4. Extracted
  frame cleanup errors now reach both caller-cancellation and ordinary restore-failure
  paths; non-caller OCE reports Release.Failed. Exact old probe passes; extra same-OCE
  plus scope/frame double-release-error combination passes with both facts preserved.
- Independent unit 42/42; original integration 115/115; extra probes 2/2;
  real native publish/link/run 1/1 passed, SHA bound. S4 still owes governance/context
  native scenario extension, real PG upgrade/coexistence evidence and design/migration
  docs aligned to explicit Host composition + uniform five-second readiness deadline.
  Review: https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5514690320 .
  Report: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round4.md`;
  probes: `docs/review/2026-10-14-pr-148-local-event-hardening-s3-review-round4-probes.md`.
  S3 pass is not S4/#146 completion. No production edits, merge, CI reenable or dispatch.

- 2026-10-14：PR #148 / #146 S4 head b34bd035 审查发现 3 P2，暂不放行：原生上下文场景未区分消费/重放/caller correlation；治理版本场景无竞争 Active 版本，移除精确版本过滤仍绿；Spec/迁移说明尚未同步已接受的 contracts-only Host 显式治理组合与统一五秒截止。精确源码托管 fixture 11/11 PASS；独立临时副本关闭 Channel/audit 激活并移除版本谓词后仍 11/11 PASS，证明证据缺口。自动审批两次超时，沙箱 VSTest socket/ILLink task-host 与 podman 限制阻止 native/PG 独立复跑，作者计数不算独立验证。报告：docs/review/2026-10-14-pr-148-local-event-hardening-s4-review.md。此前 S3 通过结论保持；未合并、CI 暂停。
- S4 审查发布：https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5515187584（3 个新增 P2 inline threads，head b34bd035）。

- 2026-10-14：PR #148 / #146 S4 R2 head c2cddf3b 三项 P2 全部修复、未发现新增问题，S4 门禁通过；结合此前 S1–S3，可进入合并。独立验证：正式 NativeAOT publish/link/run 1/1（linux-x64，11 场景+sentinel，完整 SHA 绑定）；集成 116/116 含真实 PG 旧表双次升级/fresh-context 往返；三个临时变异分别在目标断言处失败（Channel tenant、audit correlation、精确版本拒绝码），原生产源码逐字保持。独立临时 PG 容器与测试 schema 已清理，保留资产未触碰。报告 docs/review/2026-10-14-pr-148-local-event-hardening-s4-review-round2.md。未自动合并、CI 保持暂停。
- S4 R2 通过结论发布：https://github.com/OrchesAdam/CrestCreates/pull/148#pullrequestreview-5515511343；三个 S4 R1 inline threads 已补回复并 resolve。

- 2026-10-14：已核实 PR #148 合并（2026-10-14 17:09 Asia/Shanghai，merge 0c6e574a2872e1a6412e861b97e543910ae1b876，审查 head c2cddf3b）；#146 S1–S4 主链补全正式交付。下一主线按 #121/#146 编排进入 #128 CRUD JSON 编译期契约（GitHub 当前 open、评论为空，尚需详细设计），之后 #129 Dynamic API 旧入口退出；#130/#131 保持可穿插的后续任务。当前开放 PR 查询为 0；此轮仅核实与建议，未派发开发、未创建/修改 Issue，CI 未变更。

- 2026-10-14：#128 详细设计 rev.1 与 S1–S4 实施交接完成（设计待审查，未启动实现/新验收）。基线远端 master de50b33765fbdf8992c77ff15a126147c4cfeb7a。决策：BuildTasks 前置物化 CRUD ordinary Compile → 既有 JsonContracts → 官方 STJ；正式 GenerateCrudService(typeof(Entity)) partial service 声明明确程序集 owner；复用 Capability compatibility projection，typed body/input/result envelopes，禁止 object envelope/fallback；补有限 filter wire 与静态 query adapter，避免默认反射排序。发现基线测试 helper 串行 driver、test-only CRUD Attribute 与正式入口缺失，纳入 S1 真实 MSBuild/STJ 基线。Spec：docs/superpowers/specs/2026-10-14-issue-128-crud-json-compilation-contract-design.md；计划：docs/superpowers/plans/2026-10-14-issue-128-crud-json-compilation-contract-implementation.md。完整设计+清单已发布 https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6165502876 。无 runtime 修改、无开发派发/自动合并/CI 恢复。

- 2026-10-14：#128 S1 增量 1 head c15556dd 复核可接受，未发现新增阻塞 P1/P2；正式 Attribute 与真实单 driver 命名红例成立。独立原 CodeGenerator 套件 369 passed + 1 约定红（370，0 skipped）；另加临时声明探针 1/1 passed，author-only 全 Emit 成功、真实 Domain.Shared Attribute、driver 无错误；生成输出仍有 15 编译错误，不能当成完整生成链通过。S1 整体未放行，继续补真实 MSBuild/STJ、mapper/input/closed envelope、request/response/query 基线及诊断/target/manifest 冻结后再审；S2/S3 保持门禁。报告 docs/review/2026-10-14-issue-128-s1-increment1-review.md。无 PR 创建/生产修改/开发派发/合并/CI 变更。
- #128 S1 增量 1 复核评论已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6165803301；仅确认本增量，完整 S1/S2/S3 门禁未放行。

- 2026-10-15：#128 S1 整体 head 5ee8258b 审查发现 5 P2，S1/S2/S3 门禁未放行：查询 fixture 命名策略使红例未触达 Value setter；MSBuild 把 DTO 命名错误当同轮不可见且遮蔽 mapping/Id 错误；CCCRUD004 误拒排除字段/受保护 Id，并漏拒 protected-only ctor；信封基线只比对字符串且绑定将退出的 SG 输出。独立原套件 CodeGenerator 371 pass + 6 红/377、DynamicApi 73 pass + 2 红/75（均零 skipped）；mapper 探针 3/3 红，查询 naming 对照才触达 JsonElement 拒绝，五段注释即可使两个信封红例假绿。报告 docs/review/2026-10-15-issue-128-s1-overall-review.md，探针见同名 -probes.md。未修改实现分支、未创建 PR/派发开发/合并/变更 CI。
- #128 S1 整体 R1 审查已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6182405716；5 P2，待修订后复审。

- 2026-10-15：#128 S1 R2 head 5c49e9ef 复审：R1-01 查询命名及 R1-04 构造器关闭；R1-03 的 ExcludeProperties/Id 已修，但 TenantId/CreationTime/IsDeleted 等非输入平台字段仍误拒；R1-02 同轮 STJ 仍混入原四条命名错误；R1-05 正则仍可被注释满足且绑定旧 SG 输出。剩余 3 P2，S1/S2/S3 门禁保留。独立原套件 CodeGenerator 374 pass + 7 红/381，DynamicApi 73 pass + 2 红/75，均零 skipped；旧 mapper 探针 3/3 pass，新平台字段探针 3/3 fail，信封注释变异 2/2 假绿。报告 docs/review/2026-10-15-issue-128-s1-overall-review-round2.md；未修改实现分支/创建 PR/派发开发/合并/变更 CI。
- #128 S1 R2 复审已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6182606168；剩余 3 P2，待修订后复审。

- 2026-10-15：#128 S1 R3 head 13479ad4 复审，平台字段误拒绝关闭（六个 mapper 探针 6/6 pass），尚有 3 P2：MSBuild 非零退出/DTO 子串守卫可被无关错误满足；输入信封 symbols 使用丢弃生成输出的原 compilation；响应字段集合未断言、仍由正则决定成败。独立原 CodeGenerator 376 pass + 6 红/382、DynamicApi 73 pass + 2 红/75，均零 skipped。反向控制已确认官方 STJ 三种 DTO metadata 存在且无 SYSLIB1030 时原 MSBuild 仍绿，响应纯注释仍绿，helper probe 确认真实生成类型不在返回值中。报告 docs/review/2026-10-15-issue-128-s1-overall-review-round3.md；S1/S2/S3 门禁保留，未修改实现分支/创建 PR/派发开发/合并/更改 CI。
- #128 S1 R3 已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6182826636；剩余 3 项 P2，待测试证据修订后复审。

- 2026-10-15：#128 S1 R4 head 670a0555 复审，updated compilation 修订关闭，六个 mapper 探针保持通过；剩余 3 P2：MSBuild 在 build 前读取不存在的 obj，原套件新增 DirectoryNotFoundException 不是契约红；空的错误 owner 输入类仍满足输入基线；无关同名 JsonTypeInfo/响应/DTO 加空字段仍满足响应基线。独立原 CodeGenerator 375 pass + 7 fail/382（含该 fixture 错误）、DynamicApi 73 pass + 2 红/75，零 skipped。7 正向探针通过、两个假契约变异假绿；仅调整 build 顺序后 metadata 守卫能正确拒绝 STJ 已生成元数据的上一轮反例。报告 docs/review/2026-10-15-issue-128-s1-overall-review-round4.md。S1/S2/S3 门禁保留；未修改实现分支/创建 PR/派发开发/合并/改变 CI。
- #128 S1 R4 已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6183030530；剩余 3 P2，S1 暂不放行。

- 2026-10-15：#128 S1 R5 head 94c24031 复审，R4-01 MSBuild 时序/归因和 R4-02 输入 owner/成员/roots 关闭；R4-03 类型身份及假契约拒绝有效，剩余 1 P2：ResponseRootViolations 漏检 DynamicApiResponse<PagedResultDto<ProductDto>>，只移除该外层 root 仍返回零违规。独立原 CodeGenerator 386 pass + 8 红/394、DynamicApi 73 pass + 2 红/75，零 skipped；输入完整模型 1/1 pass，响应完整模型 pass、缺分页外层 root 反例 fail（漏检），原 9 条结构反例全部 pass。报告 docs/review/2026-10-15-issue-128-s1-overall-review-round5.md。已关闭事项结论保持，S1/S2/S3 门禁暂保留；未修改实现分支/生产源码/创建 PR/派发开发/合并/变更 CI。
- #128 S1 R5 已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6183719222；仅剩分页响应外层 root 漏检 1 P2。

- 2026-10-15：#128 S1 R6 head 2ca5e9b3 复审通过，R5-CRUD128-01 分页响应外层 root 漏检关闭，未发现新增阻塞 P1/P2，S1 设计/基线门禁通过，可进入 S2 BuildTasks 前置物化 + JsonContracts/官方 STJ 单次 CoreCompile。独立精确 head 全套 CodeGenerator 400 pass + 8 约定红/408（含已入库 3 个 R5 探针，作者 397+8/405 为未加探针口径）、DynamicApi 73 pass + 2 红/75，零 skipped；8 个响应 root 删除、2 个输入 root 删除、完整模型及原 9 结构反例全过，八条红例名称与上轮一致。报告 docs/review/2026-10-15-issue-128-s1-overall-review-round6.md。S2/S3/S4 尚未验收；未修改实现分支/生产源码/创建 PR/派发开发/合并/更改 CI。
- #128 S1 R6 放行结论已发布：https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6183919489；下一阶段 S2，既有未实现契约红需按计划转绿。

- 2026-10-15：#128 基于 cf44e947 完成①整体审查修复及②CRUD lifecycle/③跨进程两阶段 harness，源码提交 25801294，文档交付 head dc48aad9，已普通快进推送原分支且原开发工作树同步干净。独立验证：定向39/39、CodeGenerator444 pass +1 S3红/445、JSON单元131/131、PackageTests非英文29/29、DynamicApi73+2 S3红/75、Release driver3/3、LocalEvent NativeAOT1/1（linux-x64，11场景+sentinel，evidence sha精确25801294，无IL2026/IL3050）。完整报告 docs/review/2026-10-15-issue-128-s2-review-and-completion.md；交付评论 https://github.com/OrchesAdam/CrestCreates/issues/128#issuecomment-6188709959 。S3 typed result/查询及S4 GeneratedCrud原生验收保持后续范围，未合并/恢复CI/派发agent。

- 2026-10-16：PR #150 / #128 实现 R1 审查（head 672462d3）完成，暂不放行：3 P1（多 Feature 公共 JSON roots 精确 context 冲突、默认 JIT Host resolver 顺序导致启动拒绝、已 Built CapabilityRegistry 仅按 Id 存在而接受不同权限契约）+ 1 P2（非 Int32 enum 数值过滤）。均有独立探针；CodeGenerator 451/451、JsonContracts 131/131、既有 DynamicApi 115/115、生成 CRUD HTTP/UoW 11/11、精确 SHA 原生门禁 3/3。报告 docs/review/2026-10-16-issue-128-pr150-review-round1.md；可应用测试补丁 docs/review/probes/2026-10-16-issue-128-pr150-r1.patch；GitHub review https://github.com/OrchesAdam/CrestCreates/pull/150#pullrequestreview-5545853237（四条行内意见）。未改开发分支生产代码、未合并，CI 保持暂停；EF 翻译/其他 RID 未验证。

- 2026-10-16：PR #150 / #128 实现 R2 复审（head 23e920e7，实现 9849defa）完成。R1 四条原探针转绿；仍暂缓合并，新增 3 P2：显式带 Modifiers 的 DefaultJsonTypeInfoResolver 被生成装配绕过、GetById/latest 导致正确精确 v1 与 v2 共存被误拒、冻结契约等价校验遗漏 RiskLevel。三条独立探针均红；原 DynamicApi125、Application177、CRUD JIT18、正式声明生成器定向33均过，精确 head 原生门禁3/3。报告 docs/review/2026-10-16-issue-128-pr150-review-round2.md；测试补丁 docs/review/probes/2026-10-16-issue-128-pr150-r2.patch；已发布审查 https://github.com/OrchesAdam/CrestCreates/pull/150#pullrequestreview-5550193846。未改开发分支生产代码、未合并，CI 保持暂停。

- 2026-10-17：PR #150 / #128 实现 R3 复审通过（head 2483d4cd，实现 6d54f384；两者间仅文档）。R2 三项 P2 已闭合，原探针方法体与上轮补丁一致；独立复跑 DynamicApi129/129、CRUD JIT20/20、正式声明生成器定向33/33、精确 head NativeAOT门禁3/3全部通过。未发现新增可复现阻塞，建议维护者合并；R1/R2七条审查线程均已 resolved。报告 docs/review/2026-10-17-issue-128-pr150-review-round3.md；native摘要 docs/review/2026-10-17-issue-128-pr150-r3-native-summary.json；放行审查 https://github.com/OrchesAdam/CrestCreates/pull/150#pullrequestreview-5555627048。未自动合并，CI继续暂停；EF/其他 ORM 查询翻译及 UoW 组合、其他 RID 未验证，legacy归档沿既有#129交接。

- 2026-10-17：已核对 PR #150 / #128 合并，当前远端 master 196b6f66048ef32d644eeb856d00d58ae9d34965。#129 详细功能设计 rev.1 已发布并回读核对全文一致：https://github.com/OrchesAdam/CrestCreates/issues/129#issuecomment-6228947951 。设计保留 Ticket 私有 setter/领域方法与手写 AppService，将11动作迁往通用 ordinary-Compile HTTP projection + JsonContracts + ExplicitHost；明确 GET 写动作兼容、Update权限与stamp收紧、失败转换桥接、真实租户选库/验证/UoW、legacy隔离及Controller/旧stub/反射辅助归档；含完整验收矩阵与S1–S5编排。Spec docs/superpowers/specs/2026-10-17-issue-129-generated-http-controller-exit-design.md；计划 docs/superpowers/plans/2026-10-17-issue-129-generated-http-controller-exit-implementation.md。当前为设计交接，未实施功能或派发任务；CI保持暂停，不自动合并。

- 2026-10-17：#129 S1 / PR #152 head 602d6e40 事实与设计R1复核完成，暂不放行S2：3 P2（未定义权限不等于仅SuperAdmin可用，GetAll端点GetAll/真实服务Search二层门禁未对齐；原S1同轮JSON/全局激活/契约冻结探针未交付；R06缺未删除检查/R07缺当前stamp精确比对及边界零副作用证据）。独立6绿+8约定红/14、额外真实PG权限manager/checker/AppService控制2/2通过。设计rev.2已发布并回读核对全文一致：https://github.com/OrchesAdam/CrestCreates/issues/129#issuecomment-6230158783 ；冻结正式五Ticket权限/GetAll统一Search、PlatformDefault/ApplicationOwned持久化owner及启动校验、Web唯一404与绑定局部400、legacy三项目依赖、framework缺失HTTP面范围和S1补件/S3启动与租户责任。审查：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5556429329 ；报告docs/review/2026-10-17-issue-129-s1-design-review-round1.md及事实控制补丁/evidence.json。原全量62既有红分类仅61需FQN补账；本轮未复跑全量/生产进程/原生。保留用户本地改动，未改开发分支生产代码、未合并、CI继续暂停。

- 2026-10-17：#129 S1 / PR #152 R2复审 head 09f73642，R1权限事实/五定义/真实grant-revoke控制关闭并resolved；S1仍不放行S2实现，3 P2：同轮STJ探针错误namespace造成CS0234假归因（修正FQN后真实build0errors+SYSLIB1030，原断言反而红）；U02用全局MemberRef计数替代Host owner，运行时单binding仍误拒；P09当前stamp正例却发送any-value-ignored-today，另R07缺修改后HTTP回读、R04/R08零事务/持久化守卫未全补。独立全量sample39过72失败/111=10目标红+62既有，51项归因FQN对齐；编译/fixture定向7/7过，FQN对照原负例1红，owner对照R01绿/U02红。复审https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5556968773；报告docs/review/2026-10-17-issue-129-s1-design-review-round2.md及两个对照patch/evidence.json。未改开发分支，未全跑458生成器/原生/生产进程/双租户，CI暂停、不合并。

- 2026-10-17：#129 S1 / PR #152 R3复审 head 05fa50cb，R2同轮FQN/STJ诊断、U02来源与owner区分、P09真实stamp三主项关闭并resolved；复核以真实Probe程序集+两个独立DI activation补证未激活Host的全局binding可见性，R1机制/冻结线程关闭（非双HTTPHost端点验收）。仍暂不放行S2实现：原R1-03剩余2 P2，R07/P09缺修改后HTTP stamp回读（故意缓存旧值的变异使原两条仍绿，新控制红）；Execute计数漏BeginScope+Start，真实PG事务已开而计数0，R04事务/持久化及R08事务断言仍缺。独立样例41过71失败/112=9目标红+62既有，62 FQN与R2完全相同；编译/fixture定向8/8过；两DI binding sentinel通过；故意错误stamp变异原2绿+新增2红。报告docs/review/2026-10-17-issue-129-s1-design-review-round3.md，evidence.json、反例patch及host运行说明已保存；复审https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557430712 。未改开发分支；未独立全跑459生成器/原生/生产进程/双租户，CI暂停、不合并；引用程序集小范围设计增补仍需先于对应S2实现。

- 2026-10-17：#129 S1 / PR #152 R4 head 9c12ffb2 复审通过，R3两项P2与原R1-03剩余要求全部关闭并resolved，无新增阻塞P1/P2。R15修改后HTTP回读能拒绝永久缓存首次stamp变异（原R07/P09/P11绿，R15红）；仅补当前stamp映射的临时正向对照R07/R15/P09/P10/P11 5/5过。scope.StartAsync观察及真实PG CurrentTransaction非空控制P11过，R03/R04/R08零逻辑执行/观察start/未观察帧/业务持久化断言齐。独立完整sample42过72失败/114=10目标红+62既有，62 FQN与R3完全一致；CodeGenerator本轮未触及/未重跑，无新增支持声明。放行复审https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557525933；报告docs/review/2026-10-17-issue-129-s1-design-review-round4.md及evidence.json、映射正向对照patch。下一步先准备并复审引用程序集声明范围的小设计增补，再S2实现；S3仍负责生产映射/唯一持久化装配/权限与验证/双租户/生产启动；S1放行不等于#129功能或PR最终合并验收。未改开发分支/启动S2/合并/恢复CI。

- 2026-10-17：#129 引用程序集声明范围小设计增补 / PR #152 head e09963ef 复审，方向认可但剩2 P2：DeclaredTypeFullNames错误承载外部DTO/契约身份，与#128产物声明/ownership精确校验冲突；取消未冻结caller abort/deadline/非调用方OCE的对外矩阵，现有pipeline统一Timeout→504而外层converter可落500，不能据原则文字实现R-06。独立新增探针+fixture 8/8；真实CLI清单正反对照2/2（原清单成功，只追加真实引用DynamicApiResponse即CCCRUD008）。S1基线放行保持，增补修订后再放行S2实现。审查已发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557595844；旧8线程仍resolved，新2线程未resolved。报告docs/review/2026-10-17-issue-129-referenced-scope-review-round1.md、evidence.json及ownership审查补丁已存。未改开发分支/启动S2/合并/恢复CI；本轮不重跑完整样例/CodeGenerator/原生，不新增支持声明。

- 2026-10-17：#129 引用程序集增补 rev.2 / PR #152 head 1df99f4a 复审：所有权R1-REF129-01关闭并resolved（Declared只实际声明，Referenced独立且唯一symbol解析）；取消矩阵已补但剩1 P2 R2-REF129-01（原R1-02延续）：kernel-only deadline也使linked取消且OCE.token=linked，文档caller-abort与deadline条件同时成立；绑定阶段无条件caller-abort又覆盖foreign OCE→500。独立fixture+引用探针10/10过；真实net10 token组合两个反例sentinel通过，非HTTP链验收。原取消线程已回复保留unresolved，未重复开线程。S1放行不变；修订来源判定/同时取消优先级及H02/R-06后再放行S2。审查已发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557634415；报告docs/review/2026-10-17-issue-129-referenced-scope-review-round2.md，evidence.json及取消反例源码/输出已存。未改开发分支生产实现/启动S2/S3/合并/恢复CI，本轮未跑完整样例/全套生成器/原生。

- 2026-10-17：#129 引用程序集增补 rev.3 / PR #152 head 26edb788 复审：上轮deadline-only、linked双取消优先级、foreign归因与响应抑制分开、绑定阶段同规则已修正；所有权保持关闭。剩1 P2 R3-REF129-01（原取消线程延续）：算法先匹配R/K再判None且不查来源已取消，DefaultHttpContext.R=None时默认OCE误归CallerAbort并抑制存活请求500；K=None误记deadline；未取消的R/L OCE亦误归因。独立10/10过，真实net10 token/DefaultHttpContext规范对照3个既有控制PASS+4个反例确认；非生产HTTP链验收。原取消线程已补最小有序条件并保留unresolved，无重复线程；S1放行不变，增补修订后再S2。审查发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557672719；报告docs/review/2026-10-17-issue-129-referenced-scope-review-round3.md，evidence.json及对照代码输出已存。未改开发分支生产代码/启动S2/S3/合并/恢复CI，未跑完整样例/生成器/原生，不新增支持声明。

- 2026-10-17：#129 引用程序集增补 rev.4 / PR #152 head 87294148 复审通过，剩余取消P2关闭并resolved；所有权保持关闭，PR历史10条线程均resolved，无新增阻塞P1/P2。None优先、身份须查原始源已取消、L来源均未取消归NonCaller，覆盖上轮4反例。独立引用探针+fixture10/10过；真实net10 token/DefaultHttpContext规范对照12/12 CONTROL_PASS（L==R为显式别名判定条件，非底层链接API行为声明），不是生产HTTP取消验收。S1和增补设计门禁均通过，可按shared model/emitter→普通Compile前阶段产物→ExplicitHost/JSON进入S2；R-06a–f完整口径保留，执行与原生按S3/S5。复审发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557692309；报告docs/review/2026-10-17-issue-129-referenced-scope-review-round4.md及evidence.json/控制台源码输出已存。未改开发分支生产实现/启动S2/S3/合并/恢复CI；未跑完整样例/全套生成器/原生，不新增支持声明。

- 2026-10-17：#129 PR #152 S2.1 head fe014a5e 实现审查R1：4 P2（显式ExplicitHost无ContractType仍编译并生成静态ModuleInitializer注册；同短名契约默认capability ID与信封名碰撞，显式不同prefix仍同信封；TypeParameters.Length误拒IService<Dto>闭合泛型；接口private helper被纳入动作集）。独立新增模型/声明10/10过、真实MSBuild/STJ同轮/激活3/3过；审查5控制全部在编译前置守卫通过后目标断言红（身份2例+其余3例），补丁可应用。先修当前声明/模型再落S2.2 emitter，边界草案可继续准备；S1及增补rev.4设计放行不撤回，不把未交付S2.2/2.3当回归。review发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5557889371；报告docs/review/2026-10-17-issue-129-s21-review-round1.md、evidence.json与probes/2026-10-17-issue-129-s21-r1-contract-probes.patch保存；新增4线程unresolved，旧10保持resolved。报告含emitter共享HTTP后端/CRUD业务前端分界及#128回归对应，不复制Task/CLI/stamp/解析器链。未改开发分支生产实现/启动S2.2/合并/恢复CI；未跑全套474/样例/原生，不新增支持声明。

- 2026-10-18：#129 PR #152 S2.1 R2 head f69b9586 复审：原4项中静态fallback/闭合泛型/private辅助方法3项关闭resolved；身份仍剩1 P2 S21-R2-HTTP129-01（原02线程延续）：SanitizeToken输出含连字符的信封FQN不能声明C#类型；A.B.IOrder/A_B.IOrder被同slug折叠，默认capability ID碰撞，显式不同prefix仍同信封。原探针逐字入库SHA a2f9b0f6d7775381298f99781618270fadf04fd405463f687eed9dfd11868a95，独立15/15过；新3探针均经authored零编译错误/模型无错守卫后在目标断言红，稳定no-build再现3红。review发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5560605019；14线程13resolved/身份1未resolved。报告docs/review/2026-10-18-issue-129-s21-review-round2.md及evidence.json/identity-probes.patch保存。S1/增补设计放行不变，先修合法且可区分的canonical identity编码再物化S2.2；不要求重开设计。未改开发分支生产实现/启动S2.2/合并/恢复CI，未独立跑479全套/样例/原生，不新增支持声明。

- 2026-10-18：#129 PR #152 S2.1 R3 head 023ac9af 复审：R2非法C#名、dot/underscore/大小写问题已修正，原R1五条/R2三条探针逐字未变，独立18/18过；仍剩身份编码1 P2 S21-R3-HTTP129-01（原02线程延续）：首位数字补无标识下划线，使005FHost与_Host都编码为_005FHost。两真实owner源码零编译错、PE emit均成功、模型无错误，默认capability ID与信封完全相同；新2探针在目标断言红。需首位数字也参与可逆编码或统一合法字母前缀，不能额外补无标识_。review发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5561244284；14线程13resolved/身份1未resolved，无新线程。报告docs/review/2026-10-18-issue-129-s21-review-round3.md、evidence.json、canonical-probes.patch保存。S1/增补设计放行及其余三实现关闭结论不变，先修这一编码边界再物化S2.2。未改开发分支生产源码/启动S2.2/合并/恢复CI，未独立跑482全套/样例/原生，不新增支持声明。

- 2026-10-18：#129 PR #152 S2.1 R4 head 7d98ea43 复审通过，身份剩余P2关闭并resolved，历史14线程全部resolved，无新增阻塞P1/P2。首位数字编码自身，005FHost→_003005FHost、_Host→_005FHost，消除条件前缀歧义；原R1/R2/R3探针逐字保持，独立20/20过。额外2检查过：9000多个ASCII/Unicode/特殊输入往返解码、去重/字段分隔/合法标识符片段；13组owner/contract/action信封FQN互异且同一ordinary Compile编译无错（有界语料，不宣称穷举证明或HTTP验收）。S2.1模型/声明首增量通过，可进入S2.2归一wire model+共享HTTP后端/普通Compile物化，B01–B04/JSON hook/生命周期/外部包验收沿既定边界；S2整体/S2.3仍待实现验收。放行review发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5561329896；报告docs/review/2026-10-18-issue-129-s21-review-round4.md、evidence.json及canonical-checks.patch保存。未改开发分支生产源码/启动S2.2/合并/恢复CI；未独立跑484全套/样例/原生，不新增支持声明。

- 2026-10-18：#129 PR #152 S2.2-A head ba753959 审查R1暂不通过，1 P1+5 P2（S22A-R1-HTTP129-01..06）：纯query冻结动作参数丢失编译错、route/query同Guid静默重排、If-Match仅元数据不保留；int/string reader类型别名不匹配、Task<int> as错误、sync string/void错误await；双契约同owner AddGeneratedAppServiceHttp调用歧义；manifest单hint混多artifact且漏configurator/ContentHash；Guid实际capability input未列RequiredJsonRootTypes；CRUD emitter未变，实际是两套HTTP发射链，未达两前端共用后端。独立原3/3过；新增最终14控制1过13红（route-first正向过、query-first实际invoker执行值交换；Header实际binder输出丢stamp），源码/模型前置守卫成立。JSON context stub仅编译隔离，不是STJ/HTTP/AOT验收；架构项来自代码事实。review发布回读：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5561887273；报告docs/review/2026-10-18-issue-129-s22a-review-round1.md、evidence.json及emitter-probes.patch保存，新6线程unresolved/旧14resolved。先收口共同wire model/后端和A输出再接B，B接线设计可准备；不将B/S2.3/S3未交付作为回归，S1/设计/S2.1放行不撤回。未改开发分支生产实现/启动B/合并/恢复CI；未跑487全套/样例/原生/完整Host/B01-B04，不新增支持声明。


- 2026-10-18：#129 PR #152 S2.2-A R2 head 0ada6120 复审，原输入映射P1、manifest与scalar roots两P2关闭并resolved；余3 P2延续原02/03/06：nullable enum合法query在生成binder抛ArgumentException，ref/开放泛型方法被接受后CS1620/CS0246（可模型期CCHTTP001拒绝，不要求新能力）；双真实owner程序集公开activation FQN相同，Host完整静态调用仍CS0433；共同wire/backend已实际接入两前端，但CRUD输入信封仍走独立EmitCapabilityInputEnvelope，未全部共用。独立手写/原探针24/24、CRUD mainline+typed adapter+real declaration59/59、GeneratedCrud fixture23/23含native publish/link/run绿跑15场景+总sentinel及两变异exit1无总sentinel，三证据精确绑定本head。新增探针1过4失败/5=非空enum控制绿，nullable/ref/generic/cross-owner四目标红。未全跑501/样例/#129真实Host/B01-B04，不从#128 native推导#129支持。复审发布：https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5562744044；报告docs/review/2026-10-18-issue-129-s22a-review-round2.md、evidence.json、emitter-probes.patch保存。20线程17resolved/3未resolved，无重复新线程；先闭合A剩余项再B实现，B接线设计可准备，S1/增补/S2.1放行不撤回。未改开发分支生产实现/合并/恢复CI。


- 2026-10-18：#129 PR #152 S2.2-A R3 head 516eabdc 复审，R2类型支持边界与跨owner激活两项关闭并resolved，原R2五探针逐字一致转绿；CRUD/手写信封确实共用EmitEnvelopeDeclaration，架构提取成立。但余1 P2 S22A-R3-HTTP129-01（原06线程继续）：旧CRUD string? IfMatch接共享core后变global::System.String，丢可空注解；缺header仍null。真实Attribute/CRUD model/emitter+ordinary envelope+官方STJ单driver，在RespectNullableAnnotations=true且保留null输出时原产物序列化抛JsonException(Path $.IfMatch)，仅恢复?同控制绿；不是只用CS8618报问题，也未冒充完整HTTP状态验收。独立29/29、CRUD59/59、补充15过1红/16（14 nullable scalar缺失/合法/非法/required缺失路径绿+注解修复控制绿），Native fixture23/23含publish/link/run及两变异，三证据精确本head。默认native通过与strict-nullable反例分账。先保留wire属性声明NRT/CLR root identity区别，再进B；不要求关闭Host选项/default!压warning/反射fallback。review https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5562994771；报告docs/review/2026-10-18-issue-129-s22a-review-round3.md、evidence.json、emitter-probes.patch保存，20线程19resolved/1未resolved无重复新线程。未全跑506/样例/#129 B01-B04/真实Host/Native，不扩大支持声明，未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-A R4 head 82fa399c 复审，原CRUD IfMatch可空性R3-P2关闭并resolved，共同信封架构已完成；旧R2/R3 probe逐字一致，独立45/45、CRUD59/59、Native fixture23/23含linux-x64 publish/link/run及两变异，三证据精确本head。新增2 P2分别新建线程：R4-01 TypeOfDisplay以Contains(Nullable<)判BCL值类型，合法引用DTO Review.Nullable<Body>?保留外层?而typeof两处CS8639，Box<Body>?控制绿，需语义CLR identity/NRT display分离；R4-02手写RequiresConcurrencyToken且无stamp形参的合成IfMatch仍globalString/Required=false，实际binder赋null，官方STJ SerializeToElement在RespectNullableAnnotations=true/Never下JsonException(Path $.IfMatch)，header有值/仅恢复?控制绿。新增5控制3过2目标红。先修当前两边界再B实现，S1/增补/S2.1及原CRUD关闭不撤回。复审 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5566117702；报告docs/review/2026-10-19-issue-129-s22a-review-round4.md、evidence.json、r4-emitter-probes.patch保存。旧20线程全部resolved、新2未resolved；未独立全跑522/样例/#129 B01-B04/真实Host/Native，不扩大支持声明，未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-A R5 head dcae5d60 复审通过，无新增阻塞P1/P2；原R4两项已关闭并resolved，22线程全部resolved。CLR/NRT display由Roslyn类型事实分离，parameter/root携带ClrTypeFullName，移除TypeOfDisplay名称启发式；合成IfMatch声明string?/CLR string，Required=false与input-only事实不变，官方STJ严格nullable缺失/有值均过。独立原50/50（R4 probe逐字未变）、额外CLR身份8/8（引用Nullable<T>/嵌套NRT/数组/Nullable<自定义struct>，single body及route+body carrier实际BodyTypes/roots/Input Type一致和值类型未擦除）、CRUD59/59、Native fixture23/23含linux-x64 publish/link/run、15必需场景+总sentinel及两变异exit1无sentinel，三证据精确本head。S2.2-A增量放行，可按既定设计进入S2.2-B：复用CLI/Task/transport/fingerprint/stamp、ordinary Compile/manifest、显式JSON DependsOn、官方STJ同轮、生命周期/TFM/RID/外部包B01-B04；S2.3真实Host/Map校验及S2整体/PR最终验收未提前放行。复审 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5566308510；报告docs/review/2026-10-19-issue-129-s22a-review-round5.md、evidence.json、r5-clr-checks.patch保存。未独立全跑527/样例PG/#129 B/真实Host/Native，不扩大支持声明，未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-B head 3a1ebb26 统一审查 R1 暂不放行，4 P2 S22B-R1-HTTP129-01..04：JSON display 重解析使 Box<int>? 丢 Nullable、Outer<int>.Inner<string> 误报 CCHTTP004；manifest hash 只核对重新生成的预期源码而未核对实际 Compile bundle（真实 Include 后改 api/widgets→api/forged 仍构建成功）；显式 ExplicitHost 缺 ContractType 被当作 legacy 跳过（真实构建 exit0、bundle空、仅CCHTTP002警告）；双锚点在 producer ToDictionary 抛重复键，CLI Fatal/exit3，MSBuild仅CCHTTP002，未到达后续声称的CCHTTP003。独立原 JsonContracts144/144、原真实MSBuild7/7、审查探针2正向过+5目标红/7，后三项均真实build确认；CRUD Nativefixture23/23，linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel、两变异exit1无总sentinel，三证据精确绑定本head。四项闭合后复审B再S2.3；S1/增补/S2.1/S2.2-A放行不撤回。B03最后正式声明移除、B04真实引用程序集契约/DTO同轮控制仍需补齐，七例不能整体背书完整B01-B04。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5567406845；报告docs/review/2026-10-19-issue-129-s22b-review-round1.md、evidence.json、r1-probes.patch及real-build.py保存。未独立重跑535全套/样例PG/#129 Host或S5 Native，不扩大支持声明，未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-B R2 head 240e9754 复审：原R1-01符号绑定/03显式Host缺契约/04双锚点三项关闭并resolved；原7条探针逐字一致、独立7/7，JsonContracts151/151、真实MSBuild13/13（引用程序集/最后声明移除/Nullable与嵌套泛型官方STJ控制已补齐）。仍2 P2：S22B-R2-HTTP129-01延续原02线程，实际源检查用全文Contains，原始bundle仅放注释/#if false/未使用raw string时，活动改路由产物三类均真实build exit0/无CCHTTP006；普通直接篡改已正确exit1。新增S22B-R2-HTTP129-02：跨契约method/route全局检查漏RoutePrefix，不同prefix同relative误拒CCHTTP003，最终路径相同但拆分不同漏检exit0；两项均真实MSBuild确认且有正反控制。新增探针3正向过+5目标红/8；CRUD Nativefixture23/23，linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel、两变异exit1无总sentinel，三证据精确本head。27线程25resolved/2未resolved（原02+新路由），无重复线程。先闭合两项再放行S2.3；S1/增补/S2.1/S2.2-A放行保持。复审 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5568118858；报告docs/review/2026-10-19-issue-129-s22b-review-round2.md、evidence.json、r2-probes.patch及两个real-build脚本已保存。未独立全跑541/样例PG/#129 Host/Map或S5 Native，不扩大支持声明；未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-B R3 head 9399b056 复审：原R2-02路由项关闭并resolved，共享FullRoute被emitter/producer共同消费，原四组合通过；非活动文本三变异均已拒绝。R2八条探针逐字一致、独立8/8，JsonContracts159/159含原R1七条，完整真实MSBuild20/20，CRUD Nativefixture23/23（linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel，两变异exit1无总sentinel，三证据精确本head）。仍1 P2 S22B-R3-HTTP129-01延续原R1-02/R2-01：任意活动token连续匹配未绑定manifest指定FQN；原始bundle置namespace Decoy中、真实FQN保留改路由产物，两个symbol不同，当前核验仍零CCHTTP006。新增ownership探针2正向过+1目标红/3，真实build baseline0/普通篡改1+CCHTTP006/Decoy活动副本0零编译错及官方STJ完成；需绑定指定FQN自身DeclaringSyntaxReferences/范围或已识别完整bundle真实内容hash，不能只查FQN存在再搜整树。27线程26resolved/原产物线程1未resolved，无新重复线程；先闭合该项再S2.3，前序放行不撤回。复审 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5568801904；报告docs/review/2026-10-19-issue-129-s22b-review-round3.md、evidence.json、r3-ownership-probes.patch与real-build.py保存。未独立全跑548/样例PG/#129 Host/Map或S5 Native，不扩大支持声明；未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.2-B R4 head 7f60dbc3 复审通过，唯一 S22B-R3-HTTP129-01（延续 R1-02/R2-01）已关闭并 resolved，27/27 审查线程全部关闭。本轮实际对账按生产者 DeclaredTypeFullNames/metadata name 锁定当前 owner 的真实 symbol、唯一 source 声明、同一 bundle tree，再逐 FQN 比较自身完整活动 token；Decoy 活动副本不能替真实类型背书。原 R3 三条探针与补丁逐字一致且独立3/3；JsonContracts162/162（原R1七+R2八+R3三）、完整真实MSBuild21/21（错误命名空间变异拒绝CCHTTP006与恢复、引用程序集/官方STJ同轮、声明移除、生命周期、TFM/RID、外部包首消费均过）、CRUD Nativefixture23/23（linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel，两变异exit1无总sentinel，三证据精确本head）。S2.2-B放行，可按既定设计进入S2.3真实Host激活/跨Host隔离/Map期fail-closed及Asset/Procurement迁移；S2整体与Ticket/S3、legacy/S4、#129原生/S5门禁保持。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5569492268 已逐字回读；报告docs/review/2026-10-19-issue-129-s22b-review-round4.md及r4-evidence.json保存。未独立全跑549/样例PG或HTTP/#129 Host/Map/S5 Native，共享CRUD原生证据不扩大支持声明；未改开发分支生产实现/合并/恢复CI。


- 2026-10-19：#129 PR #152 S2.3 R1 head 84cf10f1 复审暂不放行，2 P2：S23-R1-HTTP129-01正式生成贡献未携带/验证必需业务契约DI，真实Procurement Host仅RemoveAll<ProcurementAppService>仍启动并映射兼容路由，submit HTTP正常而首次兼容GET 500 No service，未实现冻结增补R-04的启动CCHTTP007/零路由；S23-R1-HTTP129-02 Asset生产Program只注册AssetApplicationService未注册AssetCompatibilityProjection，自契约invoker的GetRequiredService无法解析，真实Program注册图探针在provider构建前主动停止，确认应用服务/贡献已注册但自契约不存在，无PG连接。原S2.2-B及27已关闭线程不撤回，新建2线程（PRRT_kwDOOxUy6c6t9SCD/PRRT_kwDOOxUy6c6t9SCH），29总/27resolved/2open。独立DynamicApi130/130、共享model/emitter60/60、JSON162/162、Procurement原26/26+审查2正向过1目标红（重复激活、双Host激活/拒绝隔离均过）、Asset原29/29+生产图1守卫过1目标红；Asset历史git diff用例在archive首次因无.git失败，提供现有只读Git对象库后整套通过，不记产品回归。CRUD Nativefixture23/23，linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel，两变异exit1无总sentinel，三证据精确head。自契约显式动作收口可保留，需同步仍写interface-only的Spec/fixture/XML。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5572906995 已逐字回读；报告docs/review/2026-10-19-issue-129-s23-review-round1.md、r1-evidence.json及s23-r1-host-probes.patch已保存。未独立全跑551/Asset PG兼容HTTP/Ticket或S5原生，共享CRUD原生不扩展#129支持声明；未改开发分支生产实现/合并/恢复CI。


- 2026-10-20：#129 PR #152 S2.3 R2 head abc7d4b3 复审通过，原两P2已闭合并resolved，29/29审查线程全部关闭。正式AppService贡献携带typeof契约的RequiredServiceTypes，Host聚合后bootstrap在映射循环前用IServiceProviderIsService查询注册存在性，缺失CCHTTP007含owner/contract，业务工厂不执行；Asset由业务owner显式AddScoped<AssetCompatibilityProjection>，HTTP激活不注册业务。原两份探针逐字与上轮patch一致，Procurement29/29含3探针、Asset生产图2/2、Asset原29/29、DynamicApi原130/130、额外零端点/不调用故意抛错工厂2/2、生成model/emitter+契约fixture定向61/61（含fixture9）、JSON162/162，均零skipped。CRUD Nativefixture23/23，linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel，两变异exit1无总sentinel，三证据精确本head。S2.3放行，可按既定S3推进；Ticket/legacy/S5分别验收，Asset PG兼容HTTP仍未验证，不从注册图/Procurement或共享CRUD推导支持。接口/自契约Spec、fixture、XML同步成立；Addendum两行R-05重复编号为非阻塞小项。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5579559237 已逐字回读；报告docs/review/2026-10-20-issue-129-s23-review-round2.md、r2-evidence.json和required-service-probes.patch保存。未独立全跑552/Asset PGHTTP/#129原生，未改开发分支生产实现/合并/恢复CI。


- 2026-10-20：#129 PR #152 S3第一增量 head 8b00977f 审查完成，已核实Ticket 11正式端点/capability/permission矩阵、GetAll归属与五权限目录；新增2 P2需纳入下一增量：S3-I1-R1-HTTP129-01共享root规则由已激活贡献context放宽为任意JsonSerializerContext，标量及既有void/error均可被反射facade或改wire metadata满足，独立8控制4正向过4目标拒绝红（metadata.OriginatingResolver为Default仍Map，Guid改host:N、void字段host_code/host_message仍Map）；S3-I1-R1-HTTP129-02 wire授权元数据探针仍StartsWith(api/ticket)，正式RawText带/，实际筛0而HaveCount11失败，归一完整家族独立1/1通过，实际11条全部compat.appservice.ticket.*且无IAuthorizeData，无旧拼法路由混入。原29线程不撤回，新2线程PRRT_kwDOOxUy6c6uKtOs/PRRT_kwDOOxUy6c6uKtO1，31总29resolved2open。独立DynamicApi130/130、JSON162/162；原PG fixture切到现有Podman API后wire6+F02共4过3红，两条已声明桥接待办为空鉴权body及Resolve500/目标400，另一条为新测试假红；首次默认Docker socket不可用不算产品回归。Domain/SLA仍沿用既有测试侧UoW normalization，不推导生产owner已收口。CRUD Nativefixture23/23，linux-x64 publish/link/run绿跑16PASS含15必需场景+总sentinel，两变异exit1无总sentinel，三证据精确本head。S3继续进行，失败桥接/UoW/stamp/typed validation/双租户/H01-H08待办不作为新发现，S2.3放行保持。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5579769256 已逐字回读；报告docs/review/2026-10-20-issue-129-s3-increment1-review-round1.md、r1-evidence.json与increment1-probes.patch保存且apply-check通过。未独立全跑CodeGenerator/Helpdesk，不推导Ticket原生，未改开发分支生产实现/合并/恢复CI。

- 2026-10-20：#129 PR #152 S3 统一审查 R1（精确 head `993297dbbe990690e3c19b2e53b824624b8ccfaf`）未放行：1 P1 + 5 P2。P1=真实 Header resolver 提前在请求 scope 固定 Host HelpdeskDbContext，进入 tenant-B 帧后业务仓储仍读取 Host schema；独立双 PG schema 请求顺序反例已证实，现有3控制绕开解析顺序。P2=OCE 来源丢弃导致 None/第三token/未取消请求token错误返回空504；业务 JsonException/FormatException被全局归400；固定MessageFor绕过既有converter本地化；手写领域服务直接调用缺Update/Get/Search检查（未授权Resolve/Close实际落库）；共享string root漏比converter导致改wire仍Map通过（延续旧JSON线程）。旧路由元数据假红已关闭。独立复跑：原始Helpdesk119/11/130（既有10×User创建404+1×ITenantProvider）；reviewer新增16例5过11目标红；DynamicApi原138全过（加新string控制139/1）；双库原3过+新反例1红；Web定向原15过+本地化1红；CodeGenerator定向65/65、Application177/177、JsonContracts162/162、CRUD NativeAOT23/23（三份证据sha绑定本head，绿16PASS+sentinel、两变异exit1无sentinel）。未独立重跑作者CodeGenerator全552、Procurement/Asset及Production子进程；Ticket NativeAOT仍属S5。报告 `docs/review/2026-10-20-issue-129-s3-unified-review-round1.md`，evidence JSON及便携probe patch同目录/子目录。GitHub review 5581229277；未改生产源码、未合并、CI继续暂停。

- 2026-10-20：#129 PR #152 S3 R2复审（head `710b2a485f69b9c63d6c5cde349eb55b3087b9cb`）暂不放行S3。五项已独立闭合并关闭原线程：P1租户目录独立scope（生产resolver图4/4+真实Program双schema HTTP1/1，B登录/隔离/428/409/FK回滚/stamp不变）、业务JSON/Format安全500、本地化converter权威、六个领域动作直接权限、shared string converter（DynamicApi140/140）。保留原取消项S3-R1-HTTP129-02/P2两个修订点：K/L init属性正式Pipeline未赋值，真实EF UoW deadline与kernel转发caller取消均误归NonCaller（新4控制2过2目标红，真实事务/一次调用/OCEtoken/清理前置均过）；R已取消+NonCaller仍选择JsonHttpResult，未独立传输抑制（新3控制2过1目标红，结果选择探针不声称TCP发体）。独立原始Helpdesk133/11/144，11失败FQN与993完全一致；Web定向18/1/19（原16过）；Application177/177；Capability177/178唯一取消E2E仍断TimedOut，993同条件复现同红，需随取消契约同步；CRUD NativeAOT23/23，三份sha绑定710b2a48，绿16PASS+sentinel、两变异exit1无总sentinel。未重跑全CodeGenerator/JSON单元、Procurement/Asset、独立Production进程；Ticket Native仍S5。报告docs/review/2026-10-20-issue-129-s3-unified-review-round2.md，r2-evidence及r2-probes.patch（apply-check通过）；GitHub review5581910466逐字回读；36线程35resolved1取消open。未改生产源码/合并/恢复CI。

- 2026-10-20：#129 PR #152 S3 R3复审（head `32a175bad7a232e0a6326c17b05490a1c4a8b74a`）暂不放行；保留原取消项S3-R1-HTTP129-02/P2，未新增重复线程。已验证typed snapshot桥接平层真实EF四模式4/4、共用响应抑制3/3、旧取消断言同步Capability178/178；旧五项关闭保持。剩余是组合token来源关联：嵌套Required外层取消捕获无条件覆盖内层匹配OCE的Data snapshot；正式CombineWithCurrent产出的effective与scope execution不相等，真实PG pg_sleep查询deadline/caller取消仍归NonCaller。新增8控制4过4目标红（单层deadline、内层独立deadline、第三token含scope过期均过；嵌套外层deadline/caller、操作effective deadline/caller均仅最终Kind失败）；真实事务/Required同owner/一次业务/原OCE/ambient清理等前置均过。独立原始Helpdesk137/11既有红/148，11失败FQN与上一head完全一致；Web定向19/19、Capability178/178、OrmProviders124/124、DynamicApi140/140、Application177/177、CRUD NativeAOT23/23，三证据sha精确本head，绿16PASS+总sentinel、两变异exit1无总sentinel。报告docs/review/2026-10-20-issue-129-s3-unified-review-round3.md，r3-evidence及r3-probes.patch（apply-check通过），GitHub review5582302460逐字回读，reply4322743530；36线程35resolved1取消open。未改生产实现/合并/恢复CI；未重跑全CodeGenerator/JSON单元、Procurement/Asset、独立Production进程，Ticket Native仍S5。


### #129 S3 统一复审 R4（2026-10-20，ae5eef87）

PR #152 head `ae5eef87321a15fb63d6a702498e784a03f9ffd9`：S3 暂不放行，原取消项 S3-R1-HTTP129-02/P2 保留。原 R3 8/8、R2 4/4、双租户 HTTP 1/1 均独立通过；新三层 Required 探针 3 pass/1 fail（有界来源检查复跑相同）：Capture 沿事务 owner 得 [C,A]，Merge B 后成 [C,A,B]，列表末项使根 caller 误读为 A.ExecutionToken，R 存活的外层 deadline 被误报 Cancelled。应修复共享执行父链/合并顺序。独立矩阵：SaaSHelpdesk 145/11/156（原 11 条 FQN 不变）、Web 定向 19/19、Capability 178/178、OrmProviders 124/124、UoW NativeAOT 1/1、CRUD NativeAOT 23/23（linux-x64、SHA 精确绑定；不推导 Ticket S5）。报告 `docs/review/2026-10-20-issue-129-s3-unified-review-round4.md`，证据与补丁同目录；GitHub review `5582676815`、原线程回复 `4323043792`，线程保持 unresolved。未合并、CI 保持暂停。


### #129 S3 统一复审 R5（2026-10-20，1cca837c）

PR #152 head `1cca837c600a6cf993aec76bc6f40e8985f09bd0`：原 S3-R1-HTTP129-02/P2 已闭合，本轮无新增阻塞项，S3 放行进入 S4。真实 executionParent 纳入 Required join，Capture 沿执行父链，DepthFromRoot 排序/最小深度选根；原 R4 4/4、R3 8/8、R2 4/4、双租户 HTTP 1/1 独立通过。新增四层精确 root/depth/caller 及手动 Required/RequiresNew→兄弟 scope→新根恢复控制共 5/5（正式 UoW/EF 注册、独立 PG 连接/事务；首次 HTTP fixture 共用连接限制单独记账，未计产品发现）。独立矩阵：Helpdesk 149/11/160（原11失败FQN不变）、Web定向19、Capability178、Orm124、UoW Native1、CRUD Native23全过；linux-x64原生证据sha精确本head。报告 `docs/review/2026-10-20-issue-129-s3-unified-review-round5.md`，r5-evidence与r5-probes.patch已保存。GitHub review5583015185、reply4323310454逐字回读，36线程全resolved。S4 legacy隔离归档、S5 Ticket Native/回归交接仍按计划推进；本轮未重跑全CodeGenerator/JSON/Application/DynamicApi、Procurement/Asset、Production子进程。未合并，CI保持暂停。


### #129 S4 复审 R1（2026-10-21，8f2f77ab）

PR #152 head `8f2f77ab1be721858b3e70cb3df33659c9e04c83`：S4暂不放行，4项P2+1项P3，S3放行保持。P2：旧公开AddCrestDynamicApi/MapCrestDynamicApi无allowlist映射3路由；Type.FullName清单丢程序集身份（只Allow A仍映射同名B）；raw route比较遗漏大小写/参数名等价且legacy-first→formal不拒绝（真实ASP.NET路由歧义及真实formal Map落证）；旧legacy源码守卫仍读正式包旧路径，.git根定位阻断掩盖新回归（仅补目录标记满足前置后本head Web119/1，旧1cca同条件117/117）。P3：README/pre-controller-removal快照未在版本化树，归档说明需可复核工件，不判断本地软删除。审查探针15=10过5目标红，补丁apply-check过。独立矩阵Helpdesk150/11/161且旧11FQN不变；生成器相关定向117、DynamicApi140、Json162、兼容E2E20、Package29、正式CRUD Native23全过；Boundary正确Podman端点176/178，旧head同条件同两条evidence-ledger缺项（首轮3条容器错误单列）。原生linux-x64三证据SHA绑定本head，绿16PASS+sentinel、负例exit1无sentinel；Ticket native仍S5。报告docs/review/2026-10-21-issue-129-s4-review-round1.md、r1-evidence、r1-probes已存；GitHub review5593880536及五评论逐字回读，41线程36resolved5open。先修四P2再复审S4，未合并/恢复CI。


### #129 S4 复审 R2：旧链退出（2026-10-21，154a7f90）

PR #152 head `154a7f90ec319e6972b614493a5746c372a0b57d`：三个Legacy项目/旧Add-Map/allowlist/引用确已退出，方向符合唯一主链；原S4-R1四P2+一P3按路径退休/当前守卫验证/归档工件入库关闭。但S4仍暂不放行，新增3P2：Agent.Create未声明RequiresValidator，真实已注册validator拒绝invalid-email但HTTP200且fresh-scope多1用户（同探针S3 1cca两例全过）；正式缺工具链CCHTTP002诊断随旧生成器一起归档，真实默认analyzer消费构建exit0/无贡献metadata（S3相同控制exit1+CCHTTP002），显式LegacyStatic带工具链亦静默空成功；CompatibilityHttpResultMapper仍公开三个无消费者IServiceProvider重载与反射Results.Json fallback/IL抑制，正式包旧响应支路未归档（不声称生成invoker正在调用）。修复均在正式链，不恢复Legacy，不进入S5。独立Web原102/102、generator定向120、DynamicApi140、Json162、正式E2E20、CapabilityEndpoint Native13、CRUD Native23全过；两组linux-x64原生evidence SHA精确本head，CRUD绿16PASS+sentinel、两负例各15PASS/exit1/无sentinel。Helpdesk首跑147/15/162（原11+4条Dashboard PG57P01，Dashboard独立4/4恢复），Agent新增1pass/1目标红、S3同探针2/2；响应退出2目标红；真实声明build有正向STJ和analyzer witness及S3对照。Library描述基线2/2，真实HTTP仍OpenIddictScopes缺表，不算业务验收通过；Boundary176/178同两ledger WIP。完整报告docs/review/2026-10-21-issue-129-s4-review-round2.md、r2-evidence.json、r2-probes.patch/real-build.py保存，补丁精确head cached apply-check通过，2874产品文件逐blob无差异。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5595541906 已逐字回读；44线程41resolved/3open（4333524393/4400/4407）。S3放行保持；未独立全跑441/其他未受影响全套/全解决方案或Ticket S5原生，未改开发分支生产源码、未合并、CI暂停。


### #129 S4 复审 R3（2026-10-21，2986b018）

PR #152 head `2986b018a81793129ef1135d84f2be1df208b069`（较代码4f25026b仅memory变化）：S4仍暂不放行。原R2-01 Agent与R2-03旧响应重载已关闭：Agent原样探针+API10/10、Web含原样响应探针104/104、DynamicApi141/141。原R2-02部分修复，类级LegacyStatic/隐式旧声明拒绝成立，但CCHTTP002被降Warning，真实缺transport仍exit0/无贡献metadata；旧方法级投影Attribute仍可编译，而新analyzer只查NamedType，带transport真实方法声明exit0/零warning/error/无001/002/空贡献，witness存在。需恢复Error并完整拒绝退役方法声明，不改验收标准。新增S4-R3-HTTP129-01/P2：CreateLoanDtoValidator要求领域生成的LoanDate/DueDate非空且DueDate<=Now；正常最小载荷/正常未来到期日均被真实生成invoker+validator+adapter拒绝（只有末端业务为严格Moq，不声称生产HTTP/PG），同两例154a7f90对照2/2；过去日期可通、空BookId拒绝两控制通过，metadata基线2/2。独立generator定向125、JSON162、正式E2E20全过；CapabilityEndpoint Native13/13、CRUD Native23/23，linux-x64 publish/link/run、SHA精确本head，CRUD绿16PASS+sentinel、两负例各15PASS/exit1/无sentinel。真实构建最终四例：analyzer witness、正式STJ正例、显式退役拒绝通过，缺工具链/旧方法声明拒绝仍红；原R2脚本对MSBuild“CCHTTP001 error”及precompile提前拒绝的识别局限已据完整日志校准，保留原记录，未当产品问题。报告docs/review/2026-10-21-issue-129-s4-review-round3.md、r3-evidence.json、r3-probes.patch/real-build.py保存，probe cached apply-check过，2879产品文件逐blob无差异。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5596713958 已逐字回读，45线程43resolved/2open（原诊断4333524400续回复4334461629，新Loan4334454402）。未独立全跑446/Helpdesk163/其他未受影响全套/Boundary/全解决方案/完整S2.2-B；Library生产HTTP及Ticket S5原生未验证。旧链退出、S3放行保持；未改生产源码、未合并，CI暂停，不恢复Legacy。


### #129 S4 复审 R4：放行（2026-10-21，51fc3b67）

PR #152 head `51fc3b673da18bfd717d33041c4a12cbc3fd4cee`（代码013d1188，之后仅memory变化）：S4通过，可进入S5；原诊断P2与Loan回归P2均闭合，不恢复Legacy。上轮真实消费构建脚本原样四例全满足：缺transport exit1+error CCHTTP002、方法级旧声明/LegacyStatic exit1+CCHTTP001、带transport正例exit0+真实贡献/官方STJ metadata，witness有效。Loan两条原始正常载荷探针未改、省略日期及未来到期日均经正式invoker+adapter通过；日期对照和metadata共5/5。与154a7f90相关代码一致，撤回R2误加Loan validators属于恢复迁移前无新body校验；此前要求本次迁移必须保留新增前置ID校验不成立，本轮更正，旧新增validator专属空BookId负控不作为门禁，不声称前置ID校验或生产HTTP通过。Agent原探针+API10/10，非法邮箱400/零落库；Web104、DynamicApi141、generator定向126、JSON162、正式E2E20、CapabilityEndpoint Native13、CRUD Native23全过；linux-x64原生SHA绑定本head，CRUD绿16PASS+总sentinel、两负例15PASS/exit1无总sentinel。2876产品文件逐blob无差异。新增仅非阻塞P3：Attribute顶部XML仍推荐方法级/类全部方法，需同步正式class/interface/self范围，不阻挡S5。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5597642167 正文/两闭合回复/P3逐字回读，46线程45resolved/1open(P3)。报告docs/review/2026-10-21-issue-129-s4-review-round4.md和r4-evidence.json已存。Library全HTTP仍受既有OpenIddictScopes前置、Ticket NativeAOT仍S5；未独立全跑作者163/447或其他未受影响全套/Boundary/全解决方案。下一步按S5真实Ticket服务+明确内存持久化叶子完成native/loopback/sentinel/变异/回收及最终交接；未改生产源码、未合并，CI保持暂停。


### #129 S5 复审 R1（2026-10-22，9a0c7196）

PR #152 head `9a0c71961f4937b49223b5d5c4451c276c9eff1c`（代码eb8e4807，后续docs/evidence）：S5与最终交接暂不放行，新增两项P2门禁判别力缺口，S4放行保持；未发现本切片修改生产runtime。真实Ticket契约/服务/DTO/规则和正式工具链成立；独立JIT1/1、Native3/3，linux-x64 ELF原生产物，三份SHA精确当前head：绿publish0/gate0/15PASS+sentinel，两期望变异publish0/gate1/14PASS无sentinel，fixture自身IL2026/IL3050为0。反向控制使用同一TicketNativeGate的JIT逻辑，不冒充额外native证据：01校验返回Success，真实业务进MemoryTicketRepository后才抛验证异常，仍invalid-body-zero-business PASS、15PASS+sentinel/exit0；TicketCount不变不能证明零业务/UoW，需独立计数及正向控制。02仅metadata负例Host移除真实Ticket贡献、放零端点ProblemDetails decoy，仍metadata-rejection PASS、15PASS+sentinel/exit0；需锁定真实owner/完整identities/11动作/root及精确目标错误，补N02故障控制。两patch apply-check过，临时变更均恢复，2893源/样例/fixture逐blob无差异。上轮XML P3已修正并关闭。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5607984213 正文/两inline/旧P3回复逐字回读，48线程46resolved/2open（4343475151/5156）。报告docs/review/2026-10-22-issue-129-s5-review-round1.md、s5-r1-evidence.json及probes/gate-mutations.py、late-validation.patch、decoy-metadata.patch已保存。修复仅增强fixture证据，不新增生产测试扩展点、不恢复Legacy；Library全HTTP/EF真实认证租户/其他RID仍不推导。其他runtime/Boundary/package/全解决方案未本轮重跑，S4计数仅历史证据。未合并，CI保持暂停。


### #129 S5 复审 R2：实现审查放行（2026-10-22，dbb1e2cb）

PR #152 head `dbb1e2cb4d7293254a91845171b525a5c4a0dc0d`（代码5e3878b2，后续docs/evidence）：S5及#129实现审查/本次最终交接放行，原两P2均关闭，S1–S4放行保持；未恢复Legacy。业务装饰器逐动作委托真实TicketAppService，真实UoW Begin/仓储写入口独立计数，create三项各+1、非法body400/零增量/零落库；metadata检查真实owner/完整11 endpoint-capability集合/identity数量/context/Create body+typed result roots，拒绝精确owner-action-FQN且零新增路由。独立JIT1/1、Native5/5，linux-x64一次Release publish/link、五次ELF原生产物执行，五证据SHA精确本head：正例15PASS+总sentinel/exit0；四失败控制14PASS/exit1无总sentinel，晚验证及decoy原因精确匹配，fixture自身IL2026/IL3050为0。另重放R1外部故障，不使用内置mutation开关；两旧假绿均变为目标FAIL、14PASS/exit1无sentinel（JIT共享gate证据，不并入native计数）。源码已恢复，2895文件逐blob无差异，patch apply-check过。仅非阻塞P3：实施计划顶部S4进行中/S5未开始和第60行代码SHAeb8旧文字需同步5e/current状态，不阻挡放行或要求重跑runtime。审查 https://github.com/OrchesAdam/CrestCreates/pull/152#pullrequestreview-5608279047 正文/两闭合回复/P3逐字回读，49线程48resolved/1open(P3)。报告docs/review/2026-10-22-issue-129-s5-review-round2.md、s5-r2-evidence及replay脚本/patch已存。支持仅Ticket fixture组合/所列场景/linux-x64，不推导EF/真实认证租户/整个SaaS/Library/其他RID；Library全HTTP仍OpenIddictScopes环境前置未验证，既有11红/Boundary两WIP不改口。其他全套/解决方案/Package/LocalEvent/RabbitMQ未本轮重跑，S4结果仅历史证据。本次未合并，CI保持暂停，可进入维护者人工合并流程。


### #129 已合并（2026-10-22，PR #152）

按用户明确合并指令，PR #152 已以merge commit方式合入master：`2f4c54024d8e2e9c5b8aecad1a399669dadb28a6`（2026-10-22 09:58:50 Asia/Shanghai）。最终head `13ad93ef9d59ff6e43f6e494495e123d1cb280d9` 在已审查 `dbb1e2cb` 上仅修正实施计划两行：S1–S5放行状态和证据代码SHA5e3878b2；文件全文回读一致、parent及diff核对通过，无runtime变更，沿用独立JIT1/1、Native5/5与R1外部故障重放证据。最后P3回复4343824205已闭合，49/49审查线程resolved。GitHub回读PR=MERGED、master=合并SHA；merge message Closes #129 已自动关闭Issue129（09:58:54）。三个工作流aot-validation/CI/Full Validation均disabled_manually，未恢复CI、未绕过保护。保留源分支与提交历史。#129 Controller/Legacy退出与Ticket正式AppService HTTP主链S1–S5完成；NativeAOT仅fixture组合/所列场景/linux-x64，EF/真实认证租户/Library完整HTTP/其他RID等限制仍保持。用户本地工作区原有改动未覆盖。


### #128 合并状态闭环（2026-10-22，PR #151）

已核对#128实现PR #150早于2026-10-17合入master（196b6f66），但状态文档PR #151未合并、Issue128仍open。PR151原head9b848503与master存在AGENTS/memory冲突，并仍写旧bundle待归档；在隔离副本合入master2f4c5402后保留#129全部成果，仅更正AGENTS/memory/issues log三文档（相对master8增4删，git diff --check通过），把旧链状态同步为已随#129/PR152归档，EF/其他ORM/其他RID未验证范围保持。无runtime变更，未重复运行代码测试。正常快进推送冲突解决提交62eea59e（无force），expected-head核对后PR151以merge commit `8c8a71de6a47d7c0eb94e8260e9f94035b22a477` 合入master（父2f4c5402+62eea59e，2026-10-22 10:25:17 Asia/Shanghai）；Closes #128 自动关闭Issue128（10:25:19）。GitHub回读PR151=MERGED、Issue128=CLOSED、master=8c8a71de，三个工作流仍disabled_manually。未重复合并#128实现、未回退#129、不绕过保护、不删源分支，原工作区未覆盖。

## #130 设计启动 — 2026-10-22

已从本地 master 6dd608a3 快进到 origin/master `8c8a71de6a47d7c0eb94e8260e9f94035b22a477`。同步前 memory 与九个远端同路径文档完整保留在 `99_RecycleBin/2026-10-22-issue-130-pre-pull/`（manifest 含 SHA256），正式路径使用远端版本，memory 保留本地独立审查历史。

#130 rev.1 设计与 S1–S5 计划已写入 `docs/superpowers/specs/2026-10-22-issue-130-provider-matrix-soft-delete-design.md` 和 `docs/superpowers/plans/2026-10-22-issue-130-provider-matrix-soft-delete-implementation.md`。方向：保留三个 Provider，按 Provider/数据库/能力/执行模式建立证据矩阵，不预抽共享基类；收口五删除重载、默认过滤、audit/stamp、租户及实际 UoW 参与；SDK 伪 IQueryable/未实现生成入口明确拒绝；复用 #137 内核，不扩张未实测能力。host/共享行兼容清单在 S1 冻结；FreeSql/SqlSugar 不由测试数量推导等价支持。

本轮独立基线：.NET SDK 10.0.112，OrmProviders.Tests 124/124、0 skipped；两个临时 SQLite 探针调用生产实体删除后原表计数均从1变0，确认现有 SoftDelete 测试的 null 断言允许物理删除。EF 两类仓储的 stamped Delete 也存在 ExecuteDelete 旁路（源码事实，本轮未独立执行该路径）。证据与124条FQN：`docs/review/2026-10-22-issue-130-baseline-evidence.json`，探针源码/项目保存在 `docs/review/probes/2026-10-22-issue-130-soft-delete-observation.*.txt`。当前只是设计/现状盘点，未完成目标契约验收，未更改生产 runtime；未运行新的 PG/trim/NativeAOT，不新增 ORM verified 声明。未发布 Issue 评论/创建实现 PR/合并/恢复 CI。

## #130 / PR #154 S2 独立审查 R1 — 2026-10-22

精确 head `b7f1d349d570133dccb5bb64add30fafe70b7d34`，S2暂不放行，新增三项P2：生成 tenant OR 条件未整体加括号，host/null 重新读到已软删除行；FreeSql 删除及 SqlSugar 查询/删除 raw `IsDeleted = 0` 绕过 SDK 映射列（合法 deleted_flag 映射在真实 SQLite 报 no such column）；跨命名空间同名软实体生成重复 ConfigureRowSoftDeleteFilter，CS0111/CS0121。均是S2新路径，不作为原有S3红例。

独立原始OrmProviders174过/10失败/184，0 skipped，10失败FQN与作者S3清单完全相同，历史124与作者35条D用例均通过；原始过滤器8/8、诊断集1过3约定红/4。新增真实SQLite探针1过4目标红/5（tenant正例通过，host及三个映射列入口失败）；生成器probe1过1目标红/2（不同名正例过，同名编译失败）。生成器合并定向集10过4失败/14。2881个src/samples tracked文件逐blob保持head一致，未改生产代码；本轮未重跑453生成器全量/Boundary/S1物理版本控制/PG/trim/native，不新增ORM verified。报告 `docs/review/2026-10-22-issue-130-s2-review-round1.md`，`-s2-r1-evidence.json` 与 `probes/2026-10-22-issue-130-s2-r1-probes.patch` 已保存，补丁精确head cached apply-check通过。PR已附加本chat；仅本地审查，未发布GitHub评论或review、未改实现分支/合并/恢复CI。先闭合三P2再复审S2，S3保持未启动。

## #130 / PR #154 S2 独立复审 R2 — 2026-10-22

精确 head `b466457204ad43612f10de907ff08886f55b9b5f`（实现d593d312+666816c2），S2暂不放行；R1-1 host软删除闭合，R1-2/R1-3仍各有一个P2完整性缺口。映射物理列名裸拼WHERE不带SDK标识符引用，ISoftDelete.IsDeleted合法映射为order时，两Provider CodeFirst/插入/仓储Count均成功，DeleteAsync(id)均在near order syntax error失败；deleted_flag同构控制两条通过，新映射探针2过2目标红/4。FullName将点/加号统一替换下划线仍使A.B.Row与A_B.Row碰撞ConfigureA_B_RowSoftDeleteFilter，真实生成/编译CS0111/CS0121；A_C同构正例通过，新名称探针1过1目标红/2。

独立原始OrmProviders185过10原S3失败/195，零skip，失败FQN与R1完全相同；原5条ORM探针及新6条映射回归均过；原生成器8+2共10/10，诊断集1过3约定G红/4（合并定向11过3失败/14）。原ORM探针仅新增Collection属性、方法逐字未改，生成器probe逐字相同；registry快照/恢复及非并行隔离接受，不计产品发现。2882个src/samples文件逐blob保持head一致。未独立全跑455生成器/Boundary/PG/trim/native/in-flight取消，不新增ORM verified。报告 `docs/review/2026-10-22-issue-130-s2-review-round2.md`，r2-evidence.json及r2-probes.patch已保存，补丁cached apply-check通过。仅本地复审，未发GitHub评论或review/改实现分支/合并/恢复CI；先闭合两剩余P2再复审S2，S3未放行。

## #130 / PR #154 S2 独立复审 R3：放行 — 2026-10-22

精确 head `545f73d47cb2cd8bae80c8938908eb752d67d03f`（实现9071e99a，之后三提交仅五份文档）：R2两项剩余P2闭合，本轮未发现新增阻塞P1/P2，S2放行，可进入S3；R1-1 host软删除修复保持。FreeSql接口表达式交SDK翻译live/stamp、SqlSugar SQL builder引用物理Id/stamp/live；R2原保留字映射4/4、普通+保留字映射回归10/10。完整类型身份按ASCII字母数字保留/其余逐字符_XXXX编码；R2原A.B.Row/A_B.Row探针2/2、R1同名2/2及新显式名称测试通过。

独立OrmProviders193过/10原S3失败/203，零skip；R1 ORM5/5、R2 ORM4/4、历史124均过，10失败FQN与R2完全相同。生成器原过滤器9/9+R1/R2 probe2/2+2/2=13/13，诊断集1过3约定G红/4，合并定向14过3失败/17，失败FQN与R2相同。原R1 ORM仅Collection差异、原R1生成器/R2映射/R2生成器文件逐字相同；本轮无新增探针或生产/测试源码修改，2882个src/samples tracked文件逐blob一致、隔离副本干净。报告 `docs/review/2026-10-22-issue-130-s2-review-round3.md` 及r3-evidence.json已保存。作者458全量455/3仅作者证据，本轮未独立重跑全生成器/Boundary/PG/其他DB/ORM trim/native/in-flight取消，不新增verified。S2放行不等于整个PR/#130完成；S3十T/U与S4三G保持后续门禁。本轮仅本地复审，未发GitHub评论/review、未改实现分支/合并/恢复CI，未启动或派发S3。

## #130 / PR #154 S3 独立审查 R1：暂不放行 — 2026-10-23

精确head `8c8b24fe6869116b99aafe15ae015725a2f6de49`（实现64dad166，后续仅三份文档），S3暂不放行，2P1+2P2，S2放行保持，S4未放行。P1：两EF仓储用tracked查询读取持久归属，同上下文A→B并篡改tracked TenantId后真实写入迁移原行；同租户合法detached更新又因预读重复跟踪失败（2个tracked正例过，4目标红）。P1：SDK optional读条件复用到写，普通tenant可更新/按id删除/按predicate批删host null共享行（6host正例过，6tenant目标红）。P2：正式AddFreeSqlWithUow/AddSqlSugarWithUow DI成功解析ICurrentUserProvider身份但未接Audit hook，CreatorId落库null（2红；既有A测试手工ConfigureAudit）。P2：UoW.StartAsync后caller取消且ExecutionToken确已取消，SDK入口默认CT仍在非事务受管scope中写入1行（2红；是入库前取消，不冒充in-flight验证）。

独立原始OrmProviders216/216、零skip，原十T/U FQN全绿；过滤器/R1R2生成器探针13/13，含诊断集的定向17条14过3约定G红，失败FQN与S2相同。新增ReviewS3Probes共22条：8正例过、14目标失败；使用真实SQLite/EF拦截器/生产仓储/正式DI-UoW，独立连接回读；2886个src/samples tracked文件逐blob与head一致，未改生产源码。报告 `docs/review/2026-10-23-issue-130-s3-review-round1.md`、s3-r1-evidence.json和probes补丁已保存，精确head cached apply-check过。未独立重跑458生成器全量/Boundary/PG/其他DB/ORM trim/native/in-flight/跨进程，不新增verified。仅本地审查，未发送GitHub评论或review、未改实现分支/合并/恢复CI、未启动S4。

## #130 / PR #154 S3 独立复审 R2：暂不放行 — 2026-10-23

精确head `7b06a5fb8cd0fb77205b6353f962cd1cc4c75b70`（实现1025368e，后续仅四份文档）：R1两P1闭合（EF无跟踪持久快照6/6、SDK共享行写12/12），S2放行保持，S3仍有两P2完整性缺口，S4未放行。R1-3延续：两Provider新ApplyCreationAudit的CreatorId??=保留伪造创建人，Update全实体又把被篡改的CreatorId/CreationTime写回，违反当前身份/原始创建字段权威；正式DI真实SQLite两正常创建控制过、两伪造创建+两改创建字段目标红。R1-4延续：SqlSugar入口组合token但ExecuteCommandAsync/多处查询仍无CT；ICurrentUserProvider创建快照时同步取消、SQL尚未调用，实际写入1行，FreeSql同条件0行控制过；不是in-flight SQL取消验证。

独立串行原始OrmProviders240/240、零skip，原ReviewS3Probes逐字未改22/22、新正式跨scope审计2/2、历史ORM探针9/9及映射10/10均过；新ReviewS3R2Probes共8：3控制过5目标红。2886个src/samples文件逐blob与head一致，仅隔离副本新增测试，主工作区保留。报告 `docs/review/2026-10-23-issue-130-s3-review-round2.md`、s3-r2-evidence.json和probe patch已保存，精确head cached apply-check过。本轮Tooling/测试未变，未重复CodeGenerator；作者458/455/3、Boundary176/178仅历史，不算独立复验；PG/其他DB/ORM trim/native/in-flight/跨进程未验证范围保持。仅本地审查，未发GitHub评论/review、未改实现分支/合并/恢复CI、未启动S4。先闭合两P2再复审S3。


## 2026-10-23 — Issue #130 S3 independent review R3

- PR #154 exact head `f6adf610f44a78c593fd7f87e402b12f0532d375`, implementation `733bea45`; original ORM 249/249, original R1/R2 probes byte-identical and all green.
- Audit finding closed; two additional detached EF controls confirm creation-field protection in both repository entries.
- One P2 remains from cancellation finding: FindPersistedForTenantCheckAsync has no token argument and calls FirstAsync() without CT. Deterministic cancellation after entry check but before SQL causes a SELECT, then later OCE with zero writes. GetAsync(id) control checks cancellation before launching SQL. New controls 5/6; S3 not released, S4 not started.
- Both test calls serial; 2886 tracked src/samples blobs unchanged in isolated review copy. No CodeGenerator/Boundary/PG/ORM native/in-flight/cross-process revalidation.
- Report: `docs/review/2026-10-23-issue-130-s3-review-round3.md`; evidence: `docs/review/2026-10-23-issue-130-s3-r3-evidence.json`; reproducible patch: `docs/review/probes/2026-10-23-issue-130-s3-r3-probes.patch`. No GitHub review/comment, merge, implementation-branch edits or CI reenable.


## 2026-10-23 — Issue #130 S3 independent review R4 approved

- PR #154 exact head `19997ea48fc87f0a36ddf161f3a5687512ef7362`, implementation `40940559`; final P2 closed: SqlSugar ownership pre-read receives/checks effective token and passes it to FirstAsync at all four callers. No new blocking findings.
- Independent serial ORM run 255/255, 0 skipped; original S3 R1/R2/R3 probes byte-identical and 36/36. Historical S2 ORM probes 9/9 and mapped-column regressions 10/10. Exact-head isolated copy clean; 2886 tracked src/samples blobs match.
- S3 approved within verified SQLite scope, S2 approval maintained. S4 may proceed per plan but remains unstarted here; whole-PR merge approval awaits remaining S4/S5. No CodeGenerator/Boundary/PG/ORM trim/native/in-flight/cross-process revalidation or expanded support claim.
- Report: `docs/review/2026-10-23-issue-130-s3-review-round4.md`; evidence: `docs/review/2026-10-23-issue-130-s3-r4-evidence.json`. No production changes, GitHub review/comment, merge or CI reenable.


## 2026-10-23 — Issue #130 S4 independent review R1

- PR #154 exact head `824da858012b706f9ca6f8c18325d63e491800cc`, implementation `84f25b8e` + PG `9c62a626`; G diagnostics and enum-name decoding confirmed, affected generator subset 25/25 including real MSBuild 3/3.
- Serial independent positives: CRUD non-native 23/23, native publish/link/run gate 3/3 (1m50s, green + two failing native controls), PG UoW 4/4, ORM 255/255. Native persistence is memory fixture, not EF/ORM. Full CodeGenerator 461 and Boundary counts remain author evidence.
- Two P2 acceptance gaps in new Q01: (1) removing Price, CreationTime or explicit Sorts individually still passes original query assertions; (2) removing both UoW registrations still passes original Create/fresh-context assertions through repository auto-save. No new runtime data bug reproduced. Independent copied-bed control 1 normal pass / 4 target sensitivity failures.
- S4 not released, S5 unstarted. S2/S3 approval maintained. Fix actual Q01 data/assertions and EF transaction/failure controls, then repeat fault sensitivity against updated gates. Frozen review patch demonstrates old gate gaps and is not a required unchanged runtime regression.
- Report: `docs/review/2026-10-23-issue-130-s4-review-round1.md`; JSON: `docs/review/2026-10-23-issue-130-s4-r1-evidence.json`; patch: `docs/review/probes/2026-10-23-issue-130-s4-r1-probes.patch`. 2887 tracked src/samples blobs match exact head; no production edits or external GitHub review/comment, merge or CI reenable.


## 2026-10-23 — Issue #130 S4 independent review R2 approved

- PR #154 exact head `037153db9d07d6c06f1e8b97ef6b3510daea85c1`, implementation `1f8e592e`; both R1 P2 Q01 acceptance gaps closed. No new blocking findings; S4 approved, S2/S3 maintained. S5 may proceed under existing plan but remains unstarted here; no whole-PR merge approval.
- Fresh serial CRUD non-native 25/25, including Q01 5/5. Independent copied updated main gate: normal bed passes; removing Price/CreationTime/Sorts or UoW causes expected xUnit assertion failure, 5/5 controls. Current 28 total = 25 non-native + 3 native, avoid double-counting.
- Only Q01 test/docs changed. Product and native/G/PG/ORM inputs/tree identities unchanged; prior independent generator 25, native 3, PG UoW 4, ORM 255 counts are carried, not freshly executed. Native evidence JSONs/ELF hashes revalidated. Full generator 461 and Boundary 176/178 remain author/previous evidence. Support limits unchanged.
- Report: `docs/review/2026-10-23-issue-130-s4-review-round2.md`; JSON: `docs/review/2026-10-23-issue-130-s4-r2-evidence.json`; patch: `docs/review/probes/2026-10-23-issue-130-s4-r2-probes.patch`. 2887 tracked src/samples blobs match exact head; no production edits or GitHub review/comment, merge, CI reenable or S5 execution.


## 2026-10-23 — Issue #130 S5 / unified final review R1 not approved

- PR #154 exact head `73d4775e57f584db2b256aa8b13ed666aff3a8a4`, S5 implementation `e57abee5`; original ORM 257/257 (retired hooks 2/2). S5 hook rejection works.
- Two new P1 defects in previously uncovered EF paths: both EF repository entries allow unstamped optional-tenant batch update to move a hidden tenant-a row to tenant-b and entity-list batch delete to remove it; platform EfCoreRepositoryBase ordinary GetList clears generated filters, leaking tenant-b and soft-deleted rows.
- Canonical independent probes 10 total / 4 pass / 6 target failures with generated-model and generic-EF read controls plus legal single-update controls. First harness read prechecks exposed the base read leak; final read/write probes isolate failures. No product changes.
- P2 final matrix overclaims PostgreSQL two-repository abandon/Complete and full generated write/UoW combination; PG evidence is raw-context requiresNew/isolation plus generated query only. Also align 28 total CRUD = 25 non-native + 3 native and stale PR summary counts.
- Whole PR not approved for merge; historical S2/S3/S4 covered-scenario evidence remains. 2887 tracked src/samples blobs match. Existing unaffected G/CRUD/native/PG evidence carried, not freshly run. No CI reenable, GitHub review/comment, merge or post-merge sync.
- Report: `docs/review/2026-10-23-issue-130-final-review-round1.md`; JSON: `docs/review/2026-10-23-issue-130-s5-r1-evidence.json`; reproducible patch: `docs/review/probes/2026-10-23-issue-130-s5-r1-probes.patch`.


## 2026-10-23 — Issue #130 unified final R2 approved

- PR #154 exact head `2ea73e0da27c268720198b8225124f157b0c90c2`, implementation `162bdbee`; final technical review approved within corrected support matrix, no new blocking finding. No merge executed and CI unchanged.
- Both P1s closed: tenant UpdateRange and both DeleteRange forms reject before enumeration/tracking/query/write in both EF entries; platform ordinary query starts from generated-filtered native query. Original ReviewS5Probes byte-identical and 10/10. Matrix P2 closed: PG reads/raw-context UoW are separated from unverified generated writes and two-repository abandon/Complete.
- Fresh serial ORM 267/267 and CRUD non-native 25/25 (Q01 5/5), 0 skipped. Checkout clean, 2887 product src/samples blobs match. Tooling/native inputs unchanged; prior generator/native/raw-PG evidence carried, not fresh. Native JSON/ELF hashes rechecked. Full generator 461/461 and Boundary 176/178 remain author/historical evidence.
- Report: `docs/review/2026-10-23-issue-130-final-review-round2.md`; JSON: `docs/review/2026-10-23-issue-130-final-r2-evidence.json`. Minor SHA/command/title editorial alignment remains non-blocking. No production edits, GitHub review/comment, merge, CI reenable or post-merge synchronization.


## 2026-10-23 — Issue #130 merged and closed

- Explicit user instruction authorized merging PR #154 and completing/closing Issue #130. Before merge, verified final docs head `5a5c6ff75675e0b7f515ef0a07f600a2c7a2f862` differs from approved `2ea73e0d` only in three documentation files.
- GitHub merge method merge, expected head locked; confirmed merge commit `348c4d3c35b8682e6b47b6c2dd6058b046c1113a`, target master. PR state closed/merged.
- Issue #130 body preserves the original scope, checks all acceptance items, and adds delivery summary, exact merge/review SHAs, independent versus carried test evidence, supported/unverified boundaries and immutable evidence links. Closed with state_reason completed; final readback confirmed body/state.
- CI not changed; no new test execution during merge/closure. Local checkout was not reset or pulled over existing review files. Post-merge AGENTS/cross-Issue matrix synchronization remains separately deferred as previously agreed.

## 同步保留的远端合并前记录 — 2026-10-23

以下为远端提交中的实施阶段记录；PR #154 的最新已合并状态以上方交付记录为准。

- 2026-10-23（#130 S5 最终）：ORM Provider 支持矩阵/软删除/租户/UoW 在 PR #154 完成 S1–S5（分支，未合并）。最终矩阵落 `docs/Feature/OrmProviderSupportMatrix.md`。S1 基线 124/124 → S2 删除/查询闭环 → S3 租户/装配 → S4 生成期拒绝与 EF CRUD Q01；最终 OrmProviders 267/267（含最终审查 10 条探针）、CodeGenerator 461/461（G 红例闭合，含真实 MSBuild 消费控制）、GeneratedCrud 非原生 25/25（项目总 28 = 25 + NativeAOT 3）、PG UoW 4/4、Boundary 176/178（2 条既有 #69）。支持声明按矩阵逐项；SQLServer/MySQL、ORM trim/NativeAOT、PG SDK 细节、in-flight 取消、跨进程并发未验证。所有审查轮次（S2 R1/R2、S3 R1/R2/R3、S4 R1、S5 R1）已闭合；S5 R1 修复 EF 租户批次写与平台基类普通读，矩阵已拆分 PG 查询/写入/UoW 范围；PR 未合并、CI 保持暂停。

## Remote sync — 2026-10-23

- Fresh `git fetch origin` followed by fast-forward from `8c8a71de` to `348c4d3c` (44 commits).
- All local uncommitted files were snapshotted before synchronization; three colliding #130 local
  documents were archived under `99_RecycleBin/2026-10-23-remote-sync-20261023T094409Z/collisions/`.
- Preserved #131 design/plan/inventory byte-for-byte and retained both sides of memory history.
  Backup archive and SHA-256 manifest are in the same backup directory. No source code edits,
  test/build execution, new commit, push or CI change in this synchronization turn.

## 2026-11-06 — Giant implementation split, staged (review mid-term 8)

Source: round-2 review item 8. Public APIs unchanged; no test file was modified.

- `LocalDeadLetterReplayExecutor` (branch `refactor/giant-implementations-staged-20261106`, PR #165):
  split into preflight / execution / settlement / state-writer / facts collaborators. The execution phase
  owns the whole attempt frame (scope, ambient activation, admission, prepare, MarkRetrying, execute,
  release, settlement) so AsyncLocal activation is not lost to an awaited collaborator. Evidence:
  LocalEvent integration 116/116, LocalEvent NativeAOT gate 1/1.
- `RabbitMqConsumer` (branch `refactor/rabbitmq-consumer-split-20261106`, PR #166): 694 → 318 lines;
  topology, delivery processor, delivery settlement and failure settlement collaborators. Public surface and
  reflection-observed private members (`_consumerChannel`, `_settlementGate`, nested `DeliveryContext`) kept
  so existing regression tests stay meaningful. Evidence: unit 58/58, integration 37/37 (podman RabbitMQ),
  RabbitMQ NativeAOT gate 2/2.
- UoW kernel (branch `refactor/unitofwork-kernel-split-20261106`): `UnitOfWorkManager.cs` 1206 → 244 lines.
  Extracted `UnitOfWorkScopePreflight` (options / join compatibility / provider / isolation capability /
  tenant snapshot), `UnitOfWorkScopeBootstrapper` (synchronous root and requiresNew owner creation),
  `UnitOfWorkScope` (state carrier, caller-frame activation, provider transaction start, cancellation
  snapshot), `UnitOfWorkScopeSettlement` (complete / rollback / termination classification),
  `UnitOfWorkScopeNotification` (post-commit notify), `UnitOfWorkScopeRelease` (termination + cleanup on
  dispose), `UnitOfWorkExecutionTokenPolicy` (deadline / linked-token composition) and
  `UnitOfWorkDiagnostics` (Exception.Data attachment). Creation stays synchronous in the caller frame
  (AsyncLocal activation invariant); diagnostic keys, exception types, state transitions and outcome
  semantics are unchanged. Evidence: OrmProviders 271/271, `UnitOfWorkPostgresIntegrationTests` 4/4,
  Data.Abstractions NativeAOT gate 1/1 (all local, `~/.dotnet/dotnet` 10.0.114 + podman socket).
- CRUD emitter (branch `refactor/crud-emitter-split-20261106`): `CrudArtifactEmitter.cs` 1563 → 134 lines.
  The public facade keeps `Emit`, `EmitBundleArtifacts`, `EmitBundle`, `DeclaredTypeFullNames`,
  `EmitHostActivation` and `AssemblyActivationOwnerKey` unchanged; per-artifact-family internal emitters
  (`CrudDtoEmitter`, `CrudPermissionEmitter`, `CrudMappingEmitter`, `CrudServiceContractEmitter`,
  `CrudServiceImplementationEmitter`, `CrudTypedQueryAdapterEmitter`, `CrudCapabilityEmitter`,
  `CrudHostActivationEmitter`) plus `CrudArtifactWriter` now own the text. Unused private constants/helpers
  (`JsonRoot*`, `BindingMethodName`, `ResultMapperName`, `InputBindingModel`) were removed. Emitted bytes,
  artifact order and bundle assembly are unchanged (the writer primitives were copied verbatim). Evidence:
  CodeGenerator 461/461, JsonContracts.BuildTasks 162/162, GeneratedCrud fixture 28/28 (incl. NativeAOT
  gate), CompatibilityProjection E2E 20/20 (local, `~/.dotnet/dotnet` 10.0.114 + podman socket).
- Merge closeout (2026-11-06): PR #165 → `652703a6`, PR #166 → `8036301a`, PR #167 → `05dc7a55`,
  PR #168 → `3ca5248c`. All four giant implementations named by the review are split and merged.

## 2026-11-06 — Sample host composition (round-2 mid-term 9)

- Both golden hosts now enter through 40-line `Program.cs` files (declaration + activation + Map);
  composition lives in `AssetHostModule` / `ProcurementHostModule` (`ModuleBase` contributors) instead of
  top-level statements. Host-specific policy/catalog/persistence/identity choices stay in the host; the
  generic pieces became framework helpers:
  - `AddCapabilityInputValidationPolicy<TPolicy>()` (CrestCreates.Capability) — the host policy replaces
    the permissive default regardless of registration order. `TPolicy` carries
    `DynamicallyAccessedMembers(PublicConstructors)`; without it NativeAOT trimmed the policy constructor
    and the Asset gate failed at runtime.
  - `CapabilityRegistryComposition.BuildFromHostCatalog(...)` (CrestCreates.DynamicApi) — builds the
    authoritative capability registry from the static provider bag + host catalog + activated
    contributions; an already-built registry is verified and a missing host capability fails closed.
  - `AddCrestHttpJsonResolver(...)` (CrestCreates.DynamicApi) — inserts the host's combined resolver before
    the untouched reflection resolver (or appends it) and rejects unmapped members.
- `Program.cs` line counts: Asset 249 → 40, Procurement 223 → 40. No business/handler/HTTP behavior change;
  the `Services.Replace` policy registration and handler service locator were already closed in the round-2
  fix commit `39c2de9b`.
- Evidence (local, `~/.dotnet/dotnet` 10.0.114 + podman): Capability 180/180, DynamicApi 145/145, Asset unit
  29/29, Procurement unit 29/29, Procurement E2E golden process 1/1, Asset E2E 128 passed / 2 live-skip
  (local PG `crestcreates-asset-pg-local`), Asset NativeAOT 3/3, Procurement NativeAOT 9/9. GitHub
  workflows remain manually disabled; this is execution evidence, not a CI run.

## 2026-11-06 — PR merge closeout (round-2 mid-term 8/9 + stale docs PR)

- PR #166 (RabbitMQ consumer split) merged as `8036301a`; the only conflict against master was `memory.md`
  (kept master's LocalEvent section and the branch's RabbitMQ section).
- PR #169 (sample host composition) merged as `77fccdb7`.
- PR #153 (docs: record #129/PR #152 merge status) merged as `3710a59d`. The two-week-old branch conflicted
  in `AGENTS.md`/`memory.md`; resolution kept master's current content (AGENTS `最后更新` stays 2026-11-06)
  and absorbed the branch's S5 corrections: native gate 3/3 → 5/5, the #129 merge record, and the evidence
  README binding note.
- No open PRs remain. Post-merge verification on `3710a59d` (local, `~/.dotnet/dotnet` 10.0.114): full
  `CrestCreates.slnx` build 0 errors / 433 warnings (59s); server-side and sample unit suites sequential —
  Capability 180/180, DynamicApi 145/145, RabbitMQ 58/58, Asset sample 29/29, Procurement sample 29/29.
  GitHub workflows remain manually disabled; this is execution evidence, not a CI run.


## 2026-11-06 — Round 3 review resynchronized to a1dc4914

- Fast-forwarded local master from user-selected 64aeb1bd to user-selected a1dc4914.
  Local plan, reference index and memory were preserved in
  `99_RecycleBin/2026-11-06-pre-a1dc4914-sync/`; earlier pre-64aeb1bd backup remains.
- Updated all 54 issue task cards without renumbering or losing the 234 acceptance assertions.
  Permission AOP implementation is fixed; Library migration/seed closure is fixed in source;
  retired generic CRUD/Clone stubs, four implementation splits and sample composition must not
  be implemented again. Remaining safety/concurrency/Provider findings retain their evidence limits.
- Fresh SDK 10.0.114 source-build targeted checks: PermissionMo + AOP UoW 7/7, compile-time-only
  and OpenIddict seed-closure guards 4/4. Initial sandbox IPC failures retried serially with
  escalation; no diagnostic suppression. No full suite, real PG startup or native execution.
- Report: `docs/review/2026-11-06-round3-a1dc4914-recheck.md`; plan:
  `docs/superpowers/plans/2026-11-06-round3-review-fix-plan.md`; commands/TRX:
  `docs/review/probes/round3-a1dc4914-sync/`. No product edits beyond merged commits, no commit/push.
