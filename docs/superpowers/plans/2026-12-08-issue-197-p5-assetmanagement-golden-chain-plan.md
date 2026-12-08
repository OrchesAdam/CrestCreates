# Issue #197 P5 实施计划：AssetManagement 金链闭环

- 状态：计划阶段（设计先行，待维护者评审；批准后 S1 起 TDD）
- 上游：master `9faf6f03`（P4 PR #208 已合并；P0 #203、P1 #204、P2 #205、P3 #207 证据已入；
  PalORM feed crest.3）
- 设计依据：`docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md`
  §3.6 / §3.7 / §5（I09）/ §6；Issue #197 §4 P5 行、§5 矩阵（C01/C03/F01–F04/H01/H02/B02）
- 门禁：G5 = 业务主链证据（Generated endpoint → Capability 管线 → 授权/租户 → UoW
  （PalORM provider）→ 仓储/查询 → PostgreSQL → 提交后事件/Outbox 原子组合）+ 回滚/崩溃/
  commit unknown/并发/重启/重复投递 + 独立审查
- 证据目标：`logs/issue-197-p5/g5/README.md`（本地归档，`logs/` 已 gitignore，不入库）

## 1. 范围

交付物：

1. **金链持久化实体（D2）**：`CrestCreates.Sample.AssetManagement.Persistence` 新增
   `AssetRecord`——与既有 `Asset` 聚合同表同列的 PalORM authored 映射实体
   （`[Table]`/`[Key]`/`[Column]`/`[Entity(OrmProvider="PalOrm")]`），接
   `CrestCreates.CodeGenerator` 分析器 + `CrestCreates.PalORM.SourceGen`，在本程序集物化
   `AssetRecordRepository<TProvider>` 与映射描述；`Asset` 聚合与其 SQLite 默认路径零改动。
2. **领域映射适配（D2）**：`PalOrmAssetStore : IAssetStore` 在 `Asset` 与 `AssetRecord`
   之间显式映射（复用 `Asset` 现有再水化构造），使既有 AppService/工作流在 palorm 模式下
   透明运行在 PalORM 持久化之上。
3. **Generated CRUD Feature（D3）**：新增 `CrestCreates.Sample.AssetManagement.Assets.Feature`
   （`CrestCreatesCrudQueryProvider=PalOrm`、Rougamo.Fody 织入、JsonContracts root 闭合），
   `[GenerateCrudService(typeof(AssetRecord), RoutePrefix="/api/asset-records")]`；宿主经
   generated `FeatureActivation.AddGeneratedCrud` 激活，HTTP 端点走
   `MapCrestCapabilityEndpoints` 的能力管线（ContextRequirement → ExecutionFrame → 授权）。
4. **UoW 与 Outbox 共享事务（D4/D5）**：adapter 新增受控 seam
   `IPalOrmTransactionBorrower`（仅在事务型受管窗口内借用当前原生 `DbTransaction`）；
   宿主 `--palorm-golden-scenario` 模式注册 `AddUnitOfWork()` +
   `AddPalOrmUnitOfWork<PostgreSqlProvider>`（业务 schema）；`AssetOutboxAppender` 经
   borrower + `IPostgreSqlOutboxAppender.AppendAsync(NpgsqlTransaction, …)` 在同一物理事务
   写 `runtime_outbox_messages`（业务库 == Runtime 库，不同 schema）。
5. **准入守卫（D6，PORM-I09）**：PalORM × CAP 在启动期拒绝（CAP 仅 EF provider，无共享
   事务证据）；PalORM × Runtime Outbox 仅当业务连接与 Runtime 连接同库（host/port/database）
   时准入，否则初始化期 fail-fast；不引入第二事务协调器。
6. **金链场景（D7）**：AssetManagement 宿主新增 `--golden-scenario-profile=palorm`（与既有
   `asset-v2-candidate` 并列）：真实 HTTP 驱动生成端点（创建/分页过滤排序/按键读/条件更新/
   stale-stamp 拒绝/删除/删除后读 404）+ 租户/授权负控 + 同事务 Outbox 落库 + 既有金链
   断言在 PalORM store 上重跑；默认 SQLite 路径与既有两个 golden 场景不变。
7. **测试与证据（D8，G5）**：
   - `PalOrmBusinessOutboxCompositionTests`（C01）：提交原子性（业务行 + outbox 行同时可见）、
     回滚零残留、非法组合拒绝（异库/未借用/CAP 在场）。
   - `PalOrmBusinessCrashRecoveryTests`（F02/F03）：进程 kill 后重启 → outbox 恰好投递一次、
     业务行恰好一行；commit unknown 注入（D8 seam）→ 结果分类 Unknown、无 false committed
     通知、无盲重放；重启后 pending outbox 恢复。
   - 并发/stale-stamp、重复投递（dispatch store CAS 下业务副作用恰好一次）并入上述两套件。
8. **Native/Trim 门禁（D9）**：扩展 `samples/AssetManagement/scripts/run-nativeaot-golden-scenario.sh`
   的 `palorm` profile：AOT publish（沿用现有 `CrestCreatesPublishMode=aot`）→ 容器内 PG
   （同一数据库双 schema）→ 应用版本化业务 DDL → 运行 `--golden-scenario-profile=palorm`
   → sentinel；产物断言沿用 P4 复合信号（ELF 入口、无入口 runtimeconfig/托管 DLL、
   无 CoreCLR host 库）。
9. **边界文档（D10）**：`docs/Feature/OrmProviderSupportMatrix.md` §6 增补 P5 边界：
   PalORM × Outbox 同库受管事务组合的准入条件；PalORM × CAP 明确不支持并在启动期拒绝；
   `RequiresNew` 沿用 P2 拒绝面。

不做（P5 边界）：

- 不整体迁移 AssetManagement 到 PalORM：SQLite 默认 store、现有 golden/candidate/evolution
  场景、审批/人工任务/MES 组合保持既有行为；PalORM 是新增 opt-in 模式。
- 不实现 PalORM × CAP 共享事务（无真实资源证据），只做启动期拒绝与文档化（I09）。
- 不扩展 PalORM fork：不要求框架基类实体直接映射（见 D1/D2 裁定），沿用 crest.3。
- 不新增第二迁移框架；业务 schema DDL 为显式版本化脚本，由脚本/夹具在执行前应用（I08），
  宿主启动不做生产 DDL。
- 不承诺 PostgreSQL 之外的方言/RID；Native 证据只覆盖实际执行的 palorm profile。
- 不改变 EF 路径与 P0–P4 既有证据面；既有 Asset 套件与原生门禁继续为回归基线。

## 2. 裁定记录

### D1 金链切片：AssetManagement 宿主 + Asset 聚合的 PalORM 持久化模式

事实约束：

- 既有 `IAssetStore` 是宿主唯一持久化 seam（`Application/IAssetStore.cs:5-15`），默认实现
  `SqliteAssetStore`（`Persistence/SqliteAssetStore.cs:9`，内联 DDL `:26-74`），
  `AssetHostModule.cs:74,90,189` 单例注册；既有 E2E/AOT 金链均建立其上。
- 框架基类 `Entity<TId>`/`MustHaveTenantOrganizationEntity<TId>` 不能携带 PalORM 注解
  （`[Key]` 的 `AttributeUsage(Inherited=false)`、框架零 PalORM 依赖——I01），且基类
  `DomainEvents` 只读属性不在 PalORM 可映射形状内；P4 夹具的 `[Key]` 由夹具自有基类
  （`PalOrmFixture.Domain/Entity.cs:15`）提供，不是框架基类。

裁定：P5 不把 `Asset` 聚合直接交给 PalORM 映射；在 Persistence 工程新增同表持久化实体
`AssetRecord`（authored 完整注解），以 `PalOrmAssetStore` 显式映射 `Asset` ↔ `AssetRecord`。
理由：不改框架契约、不改 fork、不削弱 I01；既有业务 seam（`IAssetStore`）保持不变，
palorm 模式下真实 AppService/工作流透明运行在 PalORM 之上。诚实边界：这是**同表持久化
实体 + 领域映射适配**，不是对框架基类实体的原生映射；框架基类直映列为 P6+ 的候选增强
（需 fork 约定键/显式列选择能力与独立 RED 证据）。

### D2 同表实体与列形状

- `AssetRecord` 列 = `Asset` 全部持久状态 + 基类列（TenantId/OrganizationId/CreatorId/
  CreationTime/LastModificationTime/LastModifierId/ConcurrencyStamp）。自有列沿用 P4
  夹具的 snake_case authored 注解；继承语义列（含 `ConcurrencyStamp`）在实体上重声明为
  自有属性（不继承框架基类，避免 D1 约束），由 `PalOrmAssetStore` 双向映射。
- 主键：`[Key(AutoIncrement=false)] [Column("id")] Guid Id`。
- 值形状沿用 P4 已验证面：string/Guid 系、`AssetStatus` 按 TEXT 存储（枚举别名禁止）、
  nullable 列按三值逻辑（矩阵 §6.1 已登记）。
- DDL：`samples/AssetManagement/scripts/sql/asset_records_v1.sql`（版本化、幂等
  `create table if not exists` + 索引），由测试夹具与 native 脚本在宿主启动前应用。

### D3 Generated CRUD Feature 与能力管线接入

- 新 Feature 工程按 P4 消费者夹具形状组装：`CrestCreatesCrudQueryProvider=PalOrm`、
  CodeGenerator 分析器、Domain/Persistence/adapter 引用、`FrameworkReference
  Microsoft.AspNetCore.App`、JsonContracts Build.Repository props/targets、Rougamo.Fody。
- `[GenerateCrudService(typeof(AssetRecord), RoutePrefix = "/api/asset-records")]` 产出
  DTO/服务/typed adapter/HTTP 投影/JSON roots；生成读、写方法均带 `[UnitOfWorkMo]`
  （P4 S12/N1 口径），宿主程序集无需自开作用域。
- 宿主在 palorm 模式追加 `FeatureActivation.AddGeneratedCrud(services)`、生成仓储闭包注册
  （`ICrestRepositoryBase<AssetRecord, Guid>` 按 P4 夹具 `Program.cs:99-110` 模式）与
  `MapCrestCapabilityEndpoints` 覆盖；生成端点必须通过与既有能力描述符治理
  （`AddCapabilityDescriptorGovernance`）的校验，权限码经
  `AssetPermissionDefinitionProvider`/golden 身份角色授予；403 负控与
  `ContextRequirement`/`ExecutionFrame` 路径由金链套件显式断言。
- 若治理基线（`AssetApprovedRelease.GetBaseline()`）拒绝新增生成描述符，只允许在
  golden 模式下按既有 candidate/evolution 先例扩展基线集合；不改非 golden 路径的治理。

### D4 UoW 绑定与连接身份

- palorm 模式注册 `AddUnitOfWork()` + `AddPalOrmUnitOfWork<PostgreSqlProvider>`，业务连接
  来自 `AssetManagement:PalOrmConnectionString`（缺省回退
  `ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING` 同库、业务 schema
  `AssetManagement:PalOrmSchema`，缺省 `crest_asset_business`）。
- 语义约束：Outbox 原子组合要求业务库与 Runtime 库为**同一 PostgreSQL 数据库**（可不同
  schema）；`PostgreSqlTransactionalOutboxWriter.AppendAsync(NpgsqlTransaction, …)` 的
  既有库身份校验（host/port/database，`PostgreSqlTransactionalOutboxWriter.cs:27-39`）保留，
  不做放宽。
- `RequiresNew` 与显式隔离级别沿用 P2 拒绝面（`PalOrmUnitOfWorkServiceCollectionExtensions`
  默认能力声明）。

### D5 Outbox 共享事务 seam（adapter 新公共面）

- adapter 新增 `IPalOrmTransactionBorrower`：
  `bool TryBorrowCurrent(out DbTransaction? transaction, out string? connectionString)`；
  `PalOrmUnitOfWork` 实现之——仅当受管事务窗口活动时返回 true 且暴露当前原生事务
  （内部 `NativeTransaction` 目前 `internal`，`PalOrmUnitOfWork.cs:427`；seam 在该程序集内
  实现，公开面只给受控借用）。无活动事务/非事务窗口/终态一律 false，fail-closed。
- 宿主 `AssetOutboxAppender`（sample 侧，仿 `ErpManagement.EntityFrameworkCore/ErpOutboxAppender.cs`）：
  borrower 借用 → 断言 `DbTransaction` 为 `NpgsqlTransaction` → `IPostgreSqlOutboxAppender`
  同一事务追加；无窗口/类型不符确定性抛出，不做降级或二次连接。
- 事件面：业务域事件经 `IDomainEventPublisher`（PalORM UoW 既有的提交后通知）投递到既有
  `ILocalEventBus`；持久投递以 outbox 行为准。新增最小契约 `AssetRecordChangedEvent` +
  `[GenerateOutboxConsumerActivation]` consumer（仿 `AssetMaintenanceDecisionConsumer`），
  消费效果记录进 dispatch store 以支持重复投递断言。
- 启动期准入：palorm 模式初始化时比较 PalORM 业务连接与 Runtime 连接的
  host/port/database；不一致即抛（先于任何副作用）。CAP 在场即抛（D6）。

### D6 CAP 组合裁定（PORM-I09）

- CAP 的受管事务 provider 仅 EF（`EfCoreCapManagedTransactionProvider`），对 PalORM 组合
  当前在首次 publish 才以 `BorrowerUnavailable` 失败——不满足「准入前拒绝」。
- P5 在 palorm 模式初始化期显式拒绝 CAP 在场（`ICapIntegrationEnabled` 类检查或等价注册
  探测），保持既有 CAP/EF 契约不变；文档 §6 登记「PalORM × CAP unsupported，准入前置拒绝」。
- 不为 PalORM 实现 CAP provider；若未来要激活，按 I09 先补真实共享事务探针与独立设计。

### D7 金链场景与既有金链复用

- `--golden-scenario-profile=palorm`：在既有 golden 场景外壳内运行（loopback Kestrel、
  真实 HTTP、`AssetExecutionIdentity` 身份头、既有 sentinel 记法），步骤：
  1) 生成端点 CRUD 矩阵（create/get/list 过滤+排序+分页/update 条件戳/stale 拒绝/delete/
     删除后 404；租户隔离与未授权 403 负控）；
  2) 同请求内 Outbox 追加（业务行 + outbox 行同事务），提交后断言两行同时存在；回滚场景
     断言两行皆无；
  3) 既有金链断言在 `PalOrmAssetStore` 上重跑（审批/工作流端点透明走 PalORM 持久化），
     保留原 sentinel 语义；
  4) sentinel：`CRESTCREATES_ASSET_PALORM_GOLDEN_OK`。
- 若步骤 3 暴露既有工作流与 store 语义不兼容（例如依赖 SQLite 特性），降级方案：
  palorm profile 只覆盖 1/2 + store 双向映射回归，并在证据与文档中显式登记未覆盖项；
  不得通过放宽既有断言制造绿。
- 默认（无 profile）与既有两个 profile 完全不变。

### D8 崩溃与 commit unknown 测试器械

- 进程崩溃：仿 `PostgreSqlRuntimeCrashTests`（spawn worker → 完成「业务行 + outbox 提交」→
  kill 进程树 → 重启宿主 → 断言 outbox 恰好投递一次、业务行一行、dispatch store 无重复
  效果）。AssetManagement 已有 `GoldenScenarioProcessTests` 的独立进程先例。
- commit unknown 注入：adapter 内新增**测试专用** internal 钩子（env 门控，仿
  `PostgreSqlRuntimeTestHooks.BlockAfterCommit`）：在 COMMIT 已确认、通知未发布处阻断并
  制造连接级失败 → 断言 UoW 结算为 Unknown、无 `IUnitOfWorkCommittedNotifier` 通知、
  无盲重放；恢复后由 outbox 行（若已提交）或零行（若未提交）驱动外部对账。
- 并发：同记录双 update，后者 stale-stamp 拒绝；并发请求下租户隔离与 outbox 完整性不破。
- 重复投递：同一 outbox 行重复 dispatch/重启重放，dispatch store CAS 下消费效果恰好一次。
- 测试环境：`cc-197-pg`（PostgreSQL 16，端口 38645）；每次运行唯一 runtime/business
  schema，结束 drop；串行执行（同一时间仅一个 dotnet test 进程）。

### D9 Native/Trim 证据

- 扩展 `run-nativeaot-golden-scenario.sh`：新增 `palorm` profile（默认 `all` 纳入），
  容器 PG 同库双 schema、应用业务 DDL、AOT publish 后运行 palorm golden；sentinel 校验；
  失败即非零退出。
- 产物断言沿用 P4 复合信号（`PalOrmGeneratedCrudNativePipelineTests` 的 ELF/无入口
  runtimeconfig/无 CoreCLR host 库口径）；single-file IL 判别力盲区同为已知边界。
- Trim 与 JIT 由 E2E 套件覆盖；Native 只承诺实际执行的 profile。

### D10 诚实边界（计划期登记）

- 金链的业务实体是**同表持久化实体 + 领域映射适配**，不是框架基类实体直映（D1）。
- Outbox 原子性只在同库（host/port/database）受管事务组合下成立；异库组合准入拒绝，
  不提供跨库最终一致声明。
- CAP × PalORM 不支持；只做准入拒绝，不提供替代组合。
- commit unknown 证据以注入切点 + 真实进程 kill 覆盖；不推导未注入切点。
- Native 声明仅 linux-x64/PostgreSQL 16/palorm profile 实际执行范围。

## 3. 实施步骤（TDD，按序）

- **S1 持久化实体与仓储生成（RED→green）**：新增 `AssetRecord`（authored 注解）与
  Persistence 工程 generator/SourceGen 接线；单元断言：生成 `AssetRecordRepository`、
  映射描述包含全部列与 `id` 键、`AssetStatus` 为 TEXT；`PalOrmAssetStore` 双向映射
  round-trip（含 stamp/审计列）；既有 SQLite/Asset 套件零回归。
- **S2 Generated CRUD Feature 与宿主激活（JIT）**：Feature 工程 + `[GenerateCrudService]`；
  宿主 palorm 模式激活、仓储闭包、能力描述符治理/权限授予；断言：端点映射存在、
  403 负控、JSON root 闭合（`JsonSerializerIsReflectionEnabledByDefault=false`）、
  生成产物含 PalORM 分支与读帧。
- **S3 UoW × Outbox seam**：`IPalOrmTransactionBorrower` + `AssetOutboxAppender` +
  启动期准入（同库校验、CAP 拒绝）；单元/内存夹具先行，真实 PG 覆盖提交/回滚原子性。
- **S4 `PalOrmBusinessOutboxCompositionTests`（C01）**：真实 PG；提交后业务行+outbox 行
  同时存在；回滚后两行皆无；异库、未借用窗口、CAP 在场三类拒绝先于副作用。
- **S5 `PalOrmBusinessCrashRecoveryTests`（F02/F03）**：进程 kill 重启重放恰好一次；
  commit unknown 注入分类与无 false 通知；并发与 stale-stamp；重复投递恰好一次。
- **S6 金链场景与既有回归**：palorm golden profile 实现（D7 步骤 1–4）；既有默认/
  candidate/evolution 场景与 Asset 全套件回归全绿；失败即登记降级范围（D7 诚实边界）。
- **S7 Native/Trim 门禁**：script palorm profile + sentinel + 产物断言；`AotFixture.Tests`
  增补调用；JIT 与 native 结果分别记账（blocked/skipped 与 passed 分开）。
- **S8 文档同步**：`OrmProviderSupportMatrix.md` §6 增补 P5 组合边界与准入规则；
  plan 偏差记录；证据 README（SHA/命令/结果/故障切点/外部 DB 状态）。
- **S9 证据收口与独立审查**：`logs/issue-197-p5/g5/README.md` + JSON；G5 对照表；
  PR 只含本阶段文件，`Refs #197`，不自动合并。

## 4. G5 验收对照

| G5 要求（Issue P5 行 / 路线 §6） | 证据入口 |
| --- | --- |
| Generated endpoint → Capability（ContextRequirement/ExecutionFrame/授权）→ UoW → 仓储/查询 → PG | palorm golden profile 步骤 1；`PalOrmBusinessOutboxCompositionTests` 的 HTTP 金链用例 |
| 提交后事件/Outbox（仅共享事务） | S3/S4：同事务原子断言 + 拒绝矩阵（C01） |
| 回滚 | S4 回滚零残留（F01） |
| 崩溃恢复 | S5 进程 kill → 重启重放恰好一次（F02/F03） |
| commit unknown | S5 注入切点分类 Unknown、无 false 通知、无盲重放（F02） |
| 并发请求 | S5 stale-stamp 与会话隔离（F03/B03） |
| 重启与重复投递 | S5 dispatch store CAS 恰好一次（C01/F02） |
| Runtime/CAP 组合校验 | S3/S4 准入拒绝（I09）；CAP 不支持文档化 + 启动期拒绝 |
| 不弱化既有保证 | S6 既有场景与 Asset 套件回归；EF 路径零改动 |
| Native 证据 | S7 palorm profile（linux-x64/PG16）；产物复合断言 |
| 独立审查 | S9 审查报告 + 逐项闭环（审查轮次循环） |

## 5. 风险与待验证项

1. **能力描述符治理**：生成 CRUD 描述符与 `AddCapabilityDescriptorGovernance`/
   `AssetApprovedRelease` 基线的交互需在 S2 实测；只允许 golden 模式扩展，非 golden
   路径不变。
2. **对象映射与私有 setter**：生成 CRUD 的 `ToTarget` 映射只作用于 `AssetRecord`
   （公开 setter 的持久化实体），`Asset` 私有 setter 不进入映射链；`PalOrmAssetStore`
   的手写映射承担领域再水化，S1 以 round-trip 断言锁定。
3. **既有工作流在 PalORM store 上的兼容性**（D7 步骤 3）：如暴露 SQLite 语义依赖，
   按 D7 降级并登记未覆盖项，不放宽断言。
4. **commit unknown 注入的确定性**：注入 seam 只用于测试程序集；若与 AOT/裁剪冲突，
   该 seam 不进入 Native 发布（条件编译/测试程序集隔离），Native 只跑真实进程 kill 场景。
5. **Native 预算**：AOT publish + 容器 PG 的运行时长受既有 45 分钟级预算约束；
   palorm profile 默认并入 `all`，超预算时登记并在 CI 拆分步骤（不静默跳过）。

## 6. 下一步

- 本计划经维护者评审批准后，按 S1 起 TDD 实施；每步窄提交、串行验证、证据带 SHA。
- 若评审要求调整 D1（同表实体 vs 框架基类直映）或 D6（CAP 拒绝位置），按评审结论
  修订本计划并登记偏差后再进入 S1。
