# Issue #197 P5 实施计划：AssetManagement 金链闭环（修订 R1：P4a 前置）

- 状态：计划修订 R3（2026-12-09 维护者裁定「代码 APPROVED。进入下一步开发」：完整 G4a
  关闭（R6 修复提交 `28d28ae3`），P5 激活，从 S1 起 TDD）
- 上游：master `9faf6f03`（P0–P4 已合并）；P4a 计划
  `docs/superpowers/plans/2026-12-08-issue-197-p4a-compile-time-persistence-convergence-plan.md`
  （本 PR 同时提交）
- 前置门禁：**G4a**——真实框架基类实体物化、`CrudExposure` 边界、持久化/CRUD provider
  emitter 收敛、EF 契约零回归、AOT 消费
- 设计依据：路线设计 §3.6、PR #209 架构评估、Issue #197 P5 行
- 门禁：G5 = 业务主链证据（Generated endpoint → Capability 管线 → 授权/租户 → UoW
  （PalORM provider）→ 仓储/查询 → PostgreSQL → 提交后事件/Outbox 原子组合）+ 回滚/崩溃/
  commit unknown/并发/重启/重复投递 + 独立审查
- 证据目标：`logs/issue-197-p5/g5/README.md`（本地归档，不入库）

## 0. 修订记录（PR #209 架构评估处置）

| 评审项 | 原计划 | 修订后 |
| --- | --- | --- |
| R5（P0）同表 Record + 可写 CRUD 绕过领域规则 | 手写 `AssetRecord`，生成 CRUD 直接写它 | 删除手写 Record；`Asset` 声明 `CrudExposure.None`，写入只经领域行为；生成 CRUD 只作用于显式 CRUD 实体（D1/D3） |
| R6（P1）裸 `DbTransaction` 借用 | `IPalOrmTransactionBorrower` 直接借句柄 | 复用既有 lease 与资源身份契约：`TryAcquireCurrentLease` → 校验 `IsValid`/资源身份 → Provider 专属借用；无裸句柄公开面（D5） |
| R7（P1）commit unknown 与已确认提交后的通知失败混淆 | 单一注入断言 Unknown | 两类结果分开建模、分开关注入与断言（D8） |
| R8（P1）「恰好投递一次」 | Outbox 恰好投递一次 | 投递 at-least-once；消费效果幂等（dispatch store CAS）（D8） |
| R9（P1）降级后仍可宣称 G5 | 允许降级并宣称闭环 | 任一轨未绿即不得宣称 G5；只登记缺口（D7） |
| R10 测试夹具必须用真实基类 | P4 夹具自有基类 | P5 夹具使用真实 `Entity<TId>`，由 P4a 物化传输提供支撑（S1） |

维护者裁定（2026-12-08）：D-A3 批准；D-A6 `REVISE_BEFORE_IMPLEMENTATION`——P4a 优先验证
路线 B（PalORM 原生直映），路线 A 为替代，A/B Spike 前移至 P4a S-A0.1，并新增
Repository Materialization Compatibility 验收。P5 设计与锁定不变；下文路线引用按此口径。
R2-01–R2-04 执行约束以 P4a §5.1/§6.1 为准；P5 仅在完整 G4a 通过后启动。

## 1. 范围

P5 在 P4a 收敛后的编译期持久化模型上完成 AssetManagement 金链，分两轨：

1. **Generated CRUD 轨**（满足「Generated endpoint」链）：AssetManagement 新增一个显式
   CRUD 分类的 reference-data 实体（`AssetCatalogEntry`，`[Entity(CrudExposure = Full)]`，
   公开 setter，独立表），由新 Feature 工程生成端点；链路：真实 HTTP → Capability 管线
   （ContextRequirement → ExecutionFrame → 授权/租户）→ UoW（PalORM provider）→ record
   仓储/查询 → PostgreSQL → 同事务 Outbox。
2. **Domain aggregate 轨**（满足真实业务语义）：`Asset` 聚合声明 `CrudExposure.None`，
   经 P4a 物化契约（Rehydrate 工厂）与 `PalOrmAssetStore : IAssetStore` 持久化；写入只经
   领域行为/AppService；回滚、崩溃、commit unknown、并发、重启与重复投递在此轨验证。

约束与交付：

- Outbox 共享事务：业务库与 Runtime 库同一物理 PG 数据库（可不同 schema）；lease 借用
  同一 Npgsql 事务；异库/未持有 lease/CAP 在场均在启动期或借用点拒绝。
- 金链 profile：`--golden-scenario-profile=palorm` 同时跑两轨；默认与既有两个 profile 不变。
- Native：`run-nativeaot-golden-scenario.sh` 增补 `palorm` profile，AOT 产物断言沿用 P4
  复合信号。
- 文档：`OrmProviderSupportMatrix.md` §6 登记 P5 边界（暴露分类、物化契约、Outbox 组合、
  CAP 不支持、lease 借用规则）。

不做：

- 不为 `Asset` 生成任何写入口（含同表 record 的通用 CRUD）；不手写持久化实体副本。
- 不实现 PalORM × CAP 共享事务；只做启动期拒绝与文档化（PORM-I09）。
- 不改既有 SQLite 默认 store 与既有 golden/candidate/evolution 场景行为。
- 不新增第二迁移框架；业务 DDL 仍为显式版本化脚本（I08）。
- 不承诺 PostgreSQL 之外的方言/RID；Native 只承诺实际执行的 profile。
- 不弱化既有保证；任一轨未全绿即不宣称 G5 闭环（R9）。

## 2. 裁定记录

### D1 金链切片与写入边界（修订）

- `Asset`：`CrudExposure.None`；持久化走 P4a 物化传输（按 P4a Gate 裁定：路线 B 原生
  直映优先；路线 A 预生成内部 record + mapper 为替代），`PalOrmAssetStore` 仅做
  `Asset` 与存储的薄适配（路线 B 下不生成额外持久化实体和 Mapper）；写入仍由
  `Asset.Assign/Transfer/RequestMaintenance/...` 等领域方法完成。生成 CRUD 永不接触
  `Asset`。
- `AssetCatalogEntry`：显式 `Full`，公开 setter，无领域行为；生成 CRUD 端点是本轨的唯一
  写入入口。该实体是新样例实体，不修改既有 `AssetCategory` 语义。
- 两轨共享同一 UoW 绑定、Outbox 组合与金链 profile；证据分别记账。

### D2 持久化形状与 DDL（修订）

- 持久化记录与列形状由 P4a 编译期模型生成（`PersistenceMappingModel`），不再手写
  `AssetRecord`；列名/键/并发戳/租户列均来自同一权威。
- 业务 DDL：`samples/AssetManagement/scripts/sql/asset_records_v1.sql` 等版本化脚本，
  内容由 P4a 映射描述核对生成；测试夹具与 Native 脚本在宿主启动前应用，宿主不做生产 DDL。
- `AssetCatalogEntry` 表独立（如 `asset_catalog_entries`），DDL 同规则。

### D3 Generated CRUD Feature 与能力管线

- 新 Feature 工程按 P4 消费者夹具形状组装（`CrestCreatesCrudQueryProvider=PalOrm`、
  CodeGenerator 分析器、Domain/Persistence/adapter 引用、JsonContracts root 闭合、
  Rougamo.Fody），`[GenerateCrudService(typeof(AssetCatalogEntry))]`。
- 宿主 palorm 模式激活 `FeatureActivation.AddGeneratedCrud`、注册生成仓储闭包、接入能力
  描述符治理与权限目录；403 负控、租户隔离与 JSON root 闭合显式断言。
- 治理基线冲突只允许按既有 candidate/evolution 先例在 golden 模式扩展；非 golden 路径
  不变。

### D4 UoW 绑定与连接身份

- `AddUnitOfWork()` + `AddPalOrmUnitOfWork<PostgreSqlProvider>`；业务连接
  `AssetManagement:PalOrmConnectionString`（缺省回退 Runtime 连接同库），业务 schema
  `AssetManagement:PalOrmSchema`（缺省 `crest_asset_business`）。
- Outbox 原子组合要求业务库与 Runtime 库为同一 PostgreSQL 数据库（可不同 schema）；
  `PostgreSqlTransactionalOutboxWriter.AppendAsync(NpgsqlTransaction, …)` 的既有库身份
  校验（`PostgreSqlTransactionalOutboxWriter.cs:27-39`）保留，不放宽。
- `RequiresNew` 与显式隔离级别沿用 P2 拒绝面。

### D5 Outbox 共享事务借用（修订：lease 优先）

- `PalOrmUnitOfWork` 实现既有 `IUnitOfWorkTransactionLeaseProvider`
  （`CrestCreates.Data.Abstractions/UnitOfWorkTransactionLease.cs:47`）：
  `TryAcquireCurrentLease` 仅在受管事务窗口活动时签发 `UnitOfWorkTransactionLease`
  （含资源身份与只读事务视图）。
- 借用顺序：appender 先取 lease → 校验 `IsValid`、`Resource.Provider == OrmProvider.PalORM`、
  `Resource.InstanceId` 与当前 UoW 一致 → 通过 Provider 专属借用面取得原生事务，且仅在
  本次调用内使用，不持有、不 Dispose/Commit/Rollback；lease 失效/过期/非活动窗口一律
  确定性拒绝。
- 既有 Outbox writer 的 host/port/database 校验继续作为第二道闸；borrower 不做降级或
  二次连接。启动期仍校验业务库与 Runtime 库同库。
- 事件面：提交后 `IDomainEventPublisher` 投递到既有 `ILocalEventBus`；持久投递以 outbox
  行为准。新增最小契约 `AssetRecordChangedEvent` + 生成消费者（仿既有 Outbox 消费者），
  消费效果接 dispatch store 以支持重复投递断言。

### D6 CAP 组合裁定（PORM-I09，不变）

- CAP 受管事务 provider 仅 EF；PalORM × CAP 在 palorm 模式初始化期显式拒绝并文档化，
  保持既有 CAP/EF 契约不变；不为 PalORM 实现 CAP provider。

### D7 金链场景与降级纪律（修订：无降级宣称）

- `--golden-scenario-profile=palorm` 在既有 golden 场景外壳内运行：
  1) Generated CRUD 轨（`AssetCatalogEntry` 的 create/get/list 过滤+排序+分页/update 条件戳/
     stale 拒绝/delete/删除后 404；租户隔离与 403 负控）；
  2) Domain aggregate 轨（`Asset` 的领域写路径、`PalOrmAssetStore` 透明持久化、既有金链
     断言重跑）；
  3) 同请求 Outbox 原子性（提交/回滚两行一致）；
  4) sentinel `CRESTCREATES_ASSET_PALORM_GOLDEN_OK`。
- 任一轨失败即登记缺口且 **P5 不宣称 G5 闭环**（R9）；不允许通过放宽既有断言制造绿，
  也不允许以「默认路径仍绿」替代本轨证据。默认与既有两个 profile 行为不变。

### D8 崩溃、commit unknown 与重复投递（修订：语义分型）

- **A 类：提交结果未知**（连接在 COMMIT 确认前断开/超时）：UoW 结算为 Unknown；不发布
  `IUnitOfWorkCommittedNotifier` 通知；不盲目重放。若 outbox 行最终存在则由外部对账驱动，
  若不存在则业务行与 outbox 行均不存在。注入切点位于提交确认之前。
- **B 类：提交已确认、提交后通知失败**：业务行与 outbox 行已持久化；不得回滚或伪装失败；
  通知/投递按 at-least-once 重试。
- 投递语义：Outbox 投递为 at-least-once；消费效果通过 dispatch store CAS 达到**效果恰好
  一次**。不得表述为「投递恰好一次」。
- 进程崩溃：spawn 宿主 → 完成「业务行 + outbox 提交」→ kill 进程树 → 重启 → 断言 outbox
  重放一次、业务行一行、消费效果无重复；另测提交前崩溃（A 类零残留）。
- 并发：同记录双 update 后者 stale-stamp 拒绝；并发请求下租户隔离与 outbox 完整性不破。
- 注入 seam 只存在于测试程序集/测试构建（条件隔离），不进入 Native 发布。

### D9 Native/Trim 证据（不变）

- AOT publish → 容器内 PG（同库双 schema）→ 应用业务 DDL → 跑 palorm profile 两轨 →
  sentinel；产物断言沿用 P4 复合信号（ELF、无入口 runtimeconfig/托管 DLL、无 CoreCLR
  host 库）；single-file 盲区登记不变。linux-x64/PostgreSQL 16 限定。

### D10 诚实边界（修订）

- 生成 CRUD 只覆盖显式 `Full` 的 CRUD 实体；`Asset` 聚合无生成写入口（这是设计约束，
  不是缺口）。
- Outbox 原子性只在同库受管事务 + 有效 lease 组合下成立；异库/无 lease 组合拒绝。
- CAP × PalORM 不支持；commit unknown 证据仅覆盖实际注入切点；Native 只承诺实际执行 profile。
- 物化路线以 P4a Gate 裁定为准：路线 B（PalORM 原生直映）优先；若为路线 A（预生成内部
  record），`Asset` 的映射是应用级物化而非 PalORM 直映，该差异在文档与证据中如实登记
  （P4a D-A6/D-A11）。

## 3. 实施步骤（TDD，按序；前置 G4a）

- **S1 持久化与 store（真实基类夹具）**：使用 P4a 物化传输把 `Asset` 映射到 PalORM；
  `PalOrmAssetStore` 薄适配（Rehydrate/反向映射）；`Asset` 声明 `CrudExposure.None`；
  断言映射 round-trip、STAMP/审计列、既有 AppService 在 store 上回归。真实
  `Entity<TId>` 基类夹具（R10）。
- **S2 CRUD 实体与 Feature**：新增 `AssetCatalogEntry`（Full）+ Feature 工程 + 宿主激活 +
  治理/权限；断言端点映射、JSON root 闭合、403 负控、生成产物含 PalORM 分支与读帧。
- **S3 lease × Outbox seam**：`IUnitOfWorkTransactionLeaseProvider` 实现 + 借用校验 +
  `AssetOutboxAppender` + 启动期同库/CAP 拒绝；内存夹具先行，真实 PG 覆盖提交/回滚原子性。
- **S4 `PalOrmBusinessOutboxCompositionTests`**：提交原子性、回滚零残留、拒绝矩阵（异库/
  无 lease/过期 lease/CAP）。
- **S5 `PalOrmBusinessCrashRecoveryTests`**：A 类/B 类注入与进程 kill 重启；并发与
  stale-stamp；重复投递效果恰好一次。
- **S6 金链 profile 与既有回归**：palorm profile 两轨实现 + sentinel；默认/candidate/
  evolution 场景与 Asset 全套件回归；缺口如实登记（D7）。
- **S7 Native/Trim**：script palorm profile + 产物断言；JIT 与 native 分别记账。
- **S8 文档同步**：矩阵 §6 增补（暴露分类、物化契约、lease 借用、Outbox 准入、CAP 不支持）。
- **S9 证据收口与独立审查**：G5 对照表 + README/JSON；窄提交、`Refs #197`、不自动合并。

## 4. G5 验收对照（修订）

| G5 要求 | 证据入口 |
| --- | --- |
| Generated endpoint → Capability → UoW → 仓储/查询 → PG | 轨 1（`AssetCatalogEntry`）+ S4/S6 |
| 提交后事件/Outbox（仅共享事务） | S3/S4 原子断言 + 拒绝矩阵 |
| 回滚 | S4 零残留 |
| 崩溃恢复 | S5 进程 kill → 重启重放（投递 at-least-once、效果一次） |
| commit unknown | S5 A 类切点：Unknown 分类、无 false 通知、无盲重放 |
| 已确认提交后通知失败 | S5 B 类切点：数据保留、通知重试 |
| 并发请求 | S5 stale-stamp 与租户隔离 |
| 重启与重复投递 | S5 dispatch store CAS 效果一次 |
| Runtime/CAP 组合校验 | S3/S4 准入拒绝（I09） |
| 不弱化既有保证 | S6 全量回归；EF 路径零改动 |
| 业务语义（域聚合写路径） | 轨 2（`Asset` + `PalOrmAssetStore`） |
| Native 证据 | S7 palorm profile |
| 独立审查 | S9 |

## 5. 风险与待验证项

1. **P4a 传导**：物化传输（路线 B 优先/A 替代）经 P4a S-A0.1 Gate 裁定前 S1 不启动；
   S1 的 store 适配面保持路线无关，仅底层物化实现按裁定替换。
2. **生成 CRUD 描述符治理**：新 CRUD 实体与既有 `AssetApprovedRelease` 基线/治理交互需
   S2 实测；只允许 golden 模式扩展。
3. **lease 借用窗口**：lease 在 scope 终态/释放后失效；appender 必须在同一受管窗口内完成，
   S3/S4 对过期窗口做负控。
4. **既有工作流在 PalORM store 上的兼容性**：如暴露语义差异，登记缺口且 G5 不闭环（D7）。
5. **Native 预算**：palorm profile 并入 `all` 后运行时长需实测；超预算时登记并拆分 CI
   步骤，不静默跳过。

## 6. 下一步

- ~~本修订与 P4a 计划在 PR #209 一并评审。G4a 全绿后从 S1 开始 TDD；每步窄提交、串行
  验证、证据带 SHA。~~
- **激活（2026-12-09）**：维护者裁定完整 G4a APPROVED（R6 修复提交 `28d28ae3`），按本
  计划从 S1 开始 TDD；每步窄提交、串行验证、证据带 SHA；G5 对照表与独立审查见 S9。
- P5 唯一启动门禁（完整 G4a）已满足；路线 B（PalORM 原生直映）按 G4a 冻结口径实施。

## 7. 执行记录

- **S1（2026-12-09）完成**：`Asset` 显式 `[Entity(CrudExposure = CrudExposure.None)]`；
  新增 `samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Persistence.PalOrm`
  （`PalOrmAssetStore` 薄适配 + `<CrestPalOrmMapping ... Table="asset_records">`，路线 B
  直映、无 Record/Mapper；仓储运行在活动工作单元帧内，PORM-I02）；版本化 DDL
  `samples/AssetManagement/scripts/sql/asset_records_v1.sql`（17 列 snake_case +
  `asset_assignments`/`maintenance_records` 子表；启动期不执行生产 DDL，PORM-I08）；
  新增套件 `samples/AssetManagement/tests/CrestCreates.Sample.AssetManagement.PalOrm.Tests`
  （真实 PG、独立 schema、`CREST_PALORM_TEST_PG_CONNECTION`）：映射列闸门 + round-trip、
  STAMP 轮换与过期写拒绝、分配/归还/维保子表同事务落库、租户 fail-closed、既有
  AppService 回归，5/5 绿。受影响回归：Boundary 333/333（330 直跑 + 3 例
  `CREST_RUNTIME_PG_CONNECTION` 门控带环境单独验证）、AssetManagement 31/31、P4a
  Materialization 10/10、整解构建 0 错误。工程入 `CrestCreates.slnx` 与 CI
  （Asset Management Golden Sample 步骤）。
- **S2（2026-12-09）完成**：Generated CRUD 轨落地——`AssetCatalogEntry`（`[Table
  ("asset_catalog_entries")]`、`[Entity(OrmProvider="PalOrm", CrudExposure=Full)]`、可写
  `[Key]` 基类链、公开 setter、无领域行为）位于新工程
  `CrestCreates.Sample.AssetManagement.Catalog.Domain`；新 Feature 工程
  `CrestCreates.Sample.AssetManagement.Catalog.Feature`（`CrestCreatesCrudQueryProvider
  =PalOrm`、`[GenerateCrudService(typeof(AssetCatalogEntry), RoutePrefix=
  "/api/asset-catalog-entries")]`、Rougamo 织入、JSON 反射关闭）；版本化 DDL
  `asset_catalog_entries_v1.sql`。宿主新增 palorm 模式（`--golden-scenario-profile=
  palorm` 或 `AssetManagement:GoldenScenarioProfile=palorm`）：业务连接/schema 绑定、
  `AddUnitOfWork` + `AddPalOrmUnitOfWork<PostgreSqlProvider>`、`ICurrentTenant` 经执行
  身份适配器、生成仓储闭包注册与 `FeatureActivation.AddGeneratedCrud`；生成贡献并入
  `BuildFromHostCatalog`，静态治理基线不扩展（非 golden 路径不变）。新套件
  `CrestCreates.Sample.AssetManagement.PalOrmHost.Tests`（真实宿主 + PG + 独立 schema）
  4/4：生成端点落库、失败体 JSON root 闭合、403 负控、跨租户隔离。受影响回归：E2E
  148/148（默认模式零变化）、Boundary 333/333（拆分环境门控）、整解构建 0 错误。
- **S3（2026-12-09）完成**：lease × Outbox 共享事务 seam——`PalOrmUnitOfWork` 实现
  `IUnitOfWorkTransactionLeaseProvider`（仅 owner 受管帧 + 活动事务签发；事务身份
  live 有效性绑定 owner State/IsReleased 与事务引用，终态/释放后即使
  `CurrentTransaction` 残留也失效；公开 lease 不携带生命周期句柄）；新增 Provider 专属
  借用边界 `IPalOrmTransactionBorrower`（lease 失效/Provider 不符/资源实例不符/窗口
  不活动确定性拒绝，句柄只在本次调用借出）；DI 侧补充 lease provider 与 borrower 注册
  （`Data.Abstractions` 对 PalORM 开 `InternalsVisibleTo`，与 EF 边界同口径）。示例
  `AssetOutboxAppender`（Persistence.PalOrm）经 lease → borrower → `NpgsqlTransaction`
  → `IPostgreSqlOutboxAppender` 双重校验（窗口外/异 Provider/非 Npgsql 各自拒绝）。
  宿主准入：palorm 模式下业务库 × Runtime 库 host/port/database 同一性启动期拒绝
  （PORM-I09/D4），`CapPublishReadinessValidator` 在场即启动期拒绝（PORM-I09）。
  新增 `PalOrmBusinessOutboxCompositionTests`（真实宿主 + PG，业务 schema 与 Runtime
  schema 分离）：提交双行原子、未完成窗口回滚两侧零残留、窗口外 append 拒绝、
  `CompleteAsync` 后 lease 失效且 borrower 停止借出，4/4。受影响回归：PalOrmHost 8/8
  （S2 CRUD 零回归）、S1 PalOrm 5/5、OrmProviders 538/538、P4a Materialization
  10/10、IntegrationTests `~PalOrm` 76/76、E2E 148/148（2 例 live 门控跳过）、
  Boundary 333/333、整解构建 0 错误。证据：`logs/issue-197-p5/s3/README.md`。
- **S4（2026-12-09）完成**：Outbox 组合拒绝矩阵——宿主工厂增加两个负控开关
  （`palOrmConnectionStringOverride`、`composeCap`）；新增
  `PalOrmBusinessOutboxRejectionMatrixTests`（同 collection 串行）：业务库指向另一
  database → 启动期抛 PORM-I09/D4「same PostgreSQL database」；把真实
  `CapPublishReadinessValidator` 注册进宿主 → 启动期抛 PORM-I09「PalORM and CAP
  cannot be composed」。另补 writer 级异库负控：Runtime options 指向
  `crest_p5_foreign_runtime` 时，受管窗口内经 borrower 借出的 `NpgsqlTransaction`
  被 writer 以「fixed PostgreSQL runtime database」拒绝（不依赖第二个物理库）。
  「无 lease/过期 lease」负控沿用 S3 用例复跑通过。PalOrmHost 套件 11/11（S2 4 +
  S3 4 + S4 3）；本步仅测试工程变更，无 src 回归面。证据：
  `logs/issue-197-p5/s4/README.md`。
- **S5（2026-12-09）完成**：崩溃/恢复与效果恰好一次。S5a：最小契约
  `AssetRecordChangedEvent`（`asset.record-changed/v1`）+ 同请求记录器
  （`AssetRecordChangeRecorder`：业务行与 Outbox 同一受管窗口）+ 消费回执 CAS
  （`asset_record_change_effects`，重复投递 Duplicate、异内容 Conflict）+
  `AssetRecordChangedOutboxHandler` + palorm 模式探针端点（`/api/p5/health`、
  `/api/p5/asset-record-change`）+ env 门控崩溃 seam（`X-P5-Crash-Seam`，
  未启用时发 seam 头确定性失败）+ 派发暂停 knob（`ASSET_MANAGEMENT_P5_OUTBOX_PAUSED`）。
  S5b：`PalOrmBusinessCrashRecoveryTests` spawn 真实宿主（`dotnet <Host.dll>`）——
  A 类（提交确认前 kill）：业务/outbox 双零残留；B 类（提交确认后 kill，outbox
  status=0 未投递）：重启后投递一次（status=2）、效果 1；模拟丢失确认重置后再次投递
  （attempt≥2）效果仍 1。JIT 链：同请求提交、重复投递单效果、并发租户隔离、stale-stamp
  拒绝。PalOrmHost 套件 17/17；S5a 回归 E2E 148/148（2 跳）、AssetManagement 31/31。
  证据：`logs/issue-197-p5/s5/README.md`。
- **S6（2026-12-09）完成**：palorm golden profile 三轨 + 总 sentinel。palorm 模式下
  `IAssetStore` 由 `UnitOfWorkAssetStore`（每次调用开/加入工作单元窗口）包装
  `PalOrmAssetStore`，既有金链断言经业务 schema 重新成立（SQLite 断言按 profile 分支，
  默认模式不变）；`AssetPalormGoldenScenario` 依序运行轨 2（既有
  `AssetGoldenScenario.RunAsync` 全链重跑）→ 轨 1（生成 CRUD 全矩阵：create/get/
  search/update/stale 拒绝/If-Match 删除/删除后 404/跨租户/403）→ 轨 3（同请求 Outbox
  提交两行一致 + 显式回滚零残留），全部通过后打印
  `CRESTCREATES_ASSET_PALORM_GOLDEN_OK`。新增 `PalOrmGoldenProfileTests` spawn 真实
  宿主执行 `--golden-scenario --golden-scenario-profile=palorm`，断言退出码 0 + sentinel。
  PalOrmHost 18/18；回归 E2E 148/148（2 跳）、AssetManagement 31/31、Boundary
  333/333、整解构建 0 错误。证据：`logs/issue-197-p5/s6/README.md`。
- **S7（2026-12-09）完成**：Native/Trim——`run-nativeaot-golden-scenario.sh` 增加
  `palorm` profile（业务 DDL 经临时 psql 容器在宿主启动前显式应用，PORM-I08；
  `conn_uri` 从 Npgsql 串提取 URI）与产物复合信号断言（ELF、无入口 runtimeconfig/
  托管入口 DLL、无 CoreCLR 宿主库）；`all` 序列 = v1 → candidate → invalid-selector →
  palorm → palorm-invalid-selector；`Program.cs` 增加 palorm 选择器守卫
  （`--golden-scenario-profile=palorm` 未配 `--golden-scenario` 即拒绝，配置路径不受
  影响）。首轮 native 在轨 3 outbox 计数处暴露场景读错 schema（配置默认而非宿主生效），
  改读 `PostgreSqlRuntimePersistenceOptions.Schema` 后 JIT 复验 1/1。native 运行：
  `palorm` 与 `all` 均 SCRIPT_EXIT=0，`all` 输出 4 条 sentinel（v1/candidate/palorm 轨
  含既有 management sentinel）、两类 invalid-selector 负控通过、产物断言通过；
  `AssetAotFixtureTests` 增 palorm sentinel 断言（预算 20 分钟）。回归：E2E 148/148
  （2 跳）、整解构建 0 错误。证据：`logs/issue-197-p5/s7/README.md`。
- **S8（2026-12-09）完成**：文档同步——`docs/Feature/OrmProviderSupportMatrix.md` §6 增加
  §6.5「P5 金链组合边界」：暴露分类（Full+GenerateCrudService 双授权、聚合 `None`、
  删除 `If-Match`）、物化契约（路线 B 直映、启动前版本化 DDL、per-call 工作单元包装）、
  lease 借用（owner 帧签发、live 失效、借用规则与拒绝面）、Outbox 准入（同库启动期
  拒绝、双闸、提交/回滚原子、at-least-once + 回执 CAS、A/B 崩溃语义、探针端点与 seam
  的激活条件）、CAP 不支持（PORM-I09）与验证入口。逐条对照 S3–S7 实现与测试。
- **S9（2026-12-09）完成**：证据收口——G5 对照表 + README/JSON 写入
  `logs/issue-197-p5/g5/`（gitignored 本地归档）；最终串行回归于 HEAD `b07a037b`：
  PalOrmHost 18/18、PalOrm 5/5、AssetManagement 31/31、E2E 148/148（2 跳）、
  OrmProviders 538/538、Materialization 10/10、IntegrationTests ~PalOrm 76/76、
  Boundary 333/333（11m41s）、整解构建 0 错误；native 证据沿用 S7（其后仅文档变更）。
  回归期间 Materialization 两次 6/10 失败，诊断为 `cc-197-pg` 上 136 个测试残留
  schema 抬高迁移末尾库级 `ANALYZE` 超过 `DbOptions.Testing` 5s 命令预算，清理后
  10/10（2s）——环境卫生事件，非代码回归；E2E 夹具的 schema 泄漏为预存问题，
  本波未改动，建议后续单独处理。诚实边界（CAP 不支持、同库约束、seam 覆盖范围、
  平台承诺、single-file IL 盲区、远端 CI NOT_RUN）汇总于 G5 README。独立审查待
  维护者经 PR 流程进行；无合并动作。
- **R1（2026-12-10）独立审查修复**：PR #209 @ `5e014710` 的 P5/G5 独立审查裁定
  `PENDING_FINAL_FIX`（0 P0 / 3 P1 / 3 P2；P5 架构 APPROVED）。窄修复闭环：
  G5-R1-01 CAP 准入改为 CAP 入口显式注册的 `DistributedTransactionCompositionMarker`
  （编译期类型解析，无 `Type.GetType`，AOT 友好；负控用与真实入口一致的 DI 形状，
  真实入口注册由 CAP 侧单测锚定）；G5-R1-02 写入探针仅显式测试宿主模式注册
  （`ASSET_MANAGEMENT_P5_TEST_HOST`/`AssetManagement:P5TestHost`，独立于 palorm
  profile），seam 参数在任何业务副作用前校验（未知/未启用/缺标记，含 after-commit，
  5 条准入负控断言零残留）；G5-R1-03 新增 `PalOrmBusinessSettlementContractTests`
  （Unknown 两世界 + 通知失败与业务行/outbox 组合；Unknown 不发已提交通知、不自动
  重放；确认提交 + 通知失败 outbox 保留且投递继续；进程 Kill 测试保留）；
  G5-R1-04 `IsCompleted` 绑定原生事务活性（复用受管会话事实）+ 3 条负控；
  G5-R1-05 回执效果身份限定 `(message_id, tenant_id, asset_id)` 并补语义测试；
  G5-R1-06 提交独立可读的
  `docs/superpowers/plans/2026-12-09-issue-197-p5-g5-evidence-manifest.md`
  （Native 执行提交与最终 HEAD 区分、远端 CI 保持 NOT_RUN）。修复提交
  `b24e8df7` / `d8d94b02` / `069d4eb7` / `a8abb49a` + 本文档提交。验证（串行）：
  PalOrmHost 34/34、DistributedTransaction 42/42、OrmProviders ~PalOrm 117/117、
  IntegrationTests ~PalOrm 76/76、AssetManagement 31/31、E2E 148/148（2 跳）、
  整解构建 0 错误、Native palorm 复跑 SCRIPT_EXIT=0（sentinel + invalid-selector
  负控 + 产物信号，`run-68g6y8`）。独立复审待维护者；无合并动作。
- **R2（2026-12-10）独立复审与新阶段裁定**：PR #209 @ `b4ee1596` 的 G5 独立复审 R2：
  R1 六项阻断/跟进映射全部 `CLOSED`，**G5 实现审查 APPROVED**；Full G5 Execution
  Certification 保持 `PENDING_CI`（远端 CI 仍 `NOT_RUN`，不提升为 PASS）。新增 3 项
  非阻断结转（P5 代码冻结，不就地开发）：G5-R2-N01 lease 签发语义——死原生事务应
  返回 `false`/`null` 而不是签发出 `IsValid=false` 的新 lease（借用方/appender 现拒绝
  不变）；G5-R2-N02 探针边界——保持仅显式测试宿主域，缺执行身份拒绝不得表述为完整
  Capability 授权，缺标记准入登记为聚焦跟进用例，生产资格必须禁止测试专属激活设置；
  G5-R2-N03 故障证据归因——先行提交原生事务的世界属确定性结算结果证据，不等于
  传输层 COMMIT 回执拦截测试。维护者裁定：**P5 产品代码停止开发，G5 实现审查正式
  APPROVED，进入 P6**；Final Gate 的未执行矩阵（远端 CI/完整验证矩阵）按 R2 条款
  作为执行义务结转 P6，`NOT_RUN` 保持。P6 设计稿：
  `docs/superpowers/plans/2026-12-10-issue-197-p6-production-qualification-plan.md`。
