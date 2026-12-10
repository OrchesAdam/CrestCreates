# Issue #197 — PalORM NativeAOT 业务持久化路线设计

日期：2026-12-03
状态：路线设计草案，待维护者评审。P0 方向裁定与证据见 [P0 ADR](../../review/2026-12-03-issue-197-p0-adr.md) 与 [P0 证据归档](../../review/2026-12-03-issue-197-p0-evidence/README.md)。
范围：CrestCreates（本仓库）+ `OrchesAdam/PalORM` fork（跨仓库）。PORM-I01…I10 不变量直接引用 Issue #197 §3，本文件只定义落点与验收方式，不重述条文。

---

## 1. 背景与既定事实

- **#198 裁定（已合并）**：EF 全宿主为 JIT-only；EF 动态模型/迁移/开放泛型仓储在 NativeAOT 下确定性 fail-fast（`AddCrestEfCoreRepositories`）。NativeAOT 业务持久化路径归 #197。
- **net11 升级（PR #201，merge `f999b048`）**：全仓 net11.0 / SDK 11.0.100 / EF Core 11.0.0 / Npgsql 11.0.0。PalORM fork（`6360a997`，7.1.0）为 `net11.0` 单目标，TFM 轴自此统一；P0 初版「双 TFM 独立候选宿主」方案作废。
- **P0 本地实验（2026-12-01，net10 契约基线的历史证据）**：fork 继承套件 1,829/1,829；`CrestCreates.PalORM.*` 独立包锁定还原 + PostgreSQL 16.16 NativeAOT ELF 执行；Crest net10 契约与双 SourceGen 组合 Trim/Native 通过；「借入外部活事务」RED 探针（退出 10）与回滚/失效事务对照成立。日志已归档 `docs/review/2026-12-03-issue-197-p0-evidence/`（net11 重基线未重跑前不得引用为 net11 结论）。
- **仓库现状**：`src/`、`tests/` 中不存在任何 PalORM 项目或适配器；新增生产 csproj 必须先过 CapabilityMap 准入（`CapabilityMapCoverageArchitectureTests` 强制 8 要素登记）。

## 2. 裁定与范围

1. **定位**：PalORM（fork）作为 NativeAOT 业务持久化 **主 ORM 进入正式路线**；EF Core 保留为 JIT 宿主默认与维护线。P6 之前默认宿主不变，PalORM **opt-in**。
2. **PostgreSQL 优先**：首期只承诺 PostgreSQL 方言；MySQL/SQLite、其他 RID、完整 LINQ 翻译、变更追踪、lazy loading、运行期 DDL 迁移均为范围外或证据触发的后续。
3. **集成形态**：新增 adapter 项目 `CrestCreates.Data.PalORM`（依赖方向 adapter → `CrestCreates.PalORM.*` 包；核心/Runtime 契约永不引用 PalORM）。方言能力由 fork 的 `CrestCreates.PalORM.PostgreSql` 提供，adapter 不另立方言包，除非 P2 RED 证明需要 Crest 目标/拦截器胶水。
4. **分发**：fork 独立包 ID `CrestCreates.PalORM.Core/PostgreSql/SourceGen`，私有 feed + 独占 source mapping + lock file；禁止同宿主混用上游同名程序集包（P0 ADR §5）。
5. **查询面**：有界、显式、编译期生成的仓储/查询契约（CRUD、键/批读、过滤、排序、稳定分页、投影、count、乐观并发、软删、租户谓词、审计 stamp）。不实现任意表达式树翻译，不提供伪 `IQueryable`（沿用 `OrmProviderSupportMatrix` 现行 unsupported 条款）。
6. **唯一真相不变**：租户/权限/审计/事件/UoW 边界的权威仍在 CrestCreates；PalORM 只执行已授权的显式 SQL。普通受管仓储不暴露 raw SQL / `IgnoreFilters` / hard-delete 逃逸入口。

## 3. 目标架构

### 3.1 项目布局（候选，P2 创建时按 CapabilityMap 八要素登记）

```text
src/Persistence/CrestCreates.Data.PalORM/
    依赖：CrestCreates.Data.Abstractions、CrestCreates.DbContextProvider.Abstract、
          CrestCreates.Domain.Shared（DataFilter/租户上下文契约）、CrestCreates.PalORM.Core
    禁止：EF Core / FreeSql / SqlSugar 任何引用（PORM-I01，架构守卫强制）
    内容：PalOrmUnitOfWork + lease provider/borrower + ambient/tenantKey 工厂 +
          PalOrmRepository / PalOrmQueryableBuilder + 注册扩展 AddPalOrmWithUow() /
          AddCrestPalOrmRepositories() + 映射/生成链集成
tests/Persistence/CrestCreates.Data.PalORM.Tests/             JIT 契约 + 真实 PG 差分/负控
tests/Persistence/CrestCreates.Data.PalORM.AotFixture.Tests/  原生门禁（模板：
tests/Persistence/CrestCreates.Data.PalORM.AotHost/           Runtime.Persistence.PostgreSql.AotFixture）
```

- 两处 **Provider 身份面**必须同批且分别定义，不能互相替代：
  - UoW 绑定枚举 `CrestCreates.Data.Abstractions.OrmProvider`（封闭三成员，`Persistence/CrestCreates.Data.Abstractions/OrmProvider.cs`）新增 `PalOrm`；`AddUnitOfWorkProvider`/绑定/租约/`UnitOfWorkScopeProvider` 均消费该枚举。
  - 生成器声明面是**字符串**：`EntityAttribute.OrmProvider`（`Framework/Ddd/CrestCreates.Domain.Shared/Attributes/EntityAttribute.cs:10`，默认 `"EfCore"`；注释列 EfCore/SqlSugar/FreeSql）。正式生成入口是 `EntitySourceGenerator`（`EntityGenerator/EntitySourceGenerator.cs:94-97` 调用、`:309` `GenerateRepositoryImplementation`），非 EF provider 由 `RepositoryGeneratorDiagnostics`（`RepositoryGeneratorDiagnostics.cs`）拒绝：FreeSql/SqlSugar → `CCCREPO001`，未知值 → `CCCREPO002`，均 error、无 EF fallback。P4 在该入口新增 `"PalOrm"` 显式分支并调整诊断策略；`RepositorySourceGenerator.GenerateRepositoryImplementation`（`:509`）是死代码（调用点 `:230` 已注释），**不是改动目标**；`Domain.Shared.Enums.OrmProvider` 无消费者，不在范围。
- 三 Provider 并存触发 `OrmProviderSupportMatrix` §5 的共享内核重评估条件：本设计显式裁定 **PalORM 仓储独立实现**（与 FreeSql/SqlSugar 同策略），理由：PalORM 是编译期生成 + 参数化链式构建模型，没有表达式翻译、没有 fake `IQueryable`，与两 SDK 的共同点不足以支撑稳定的共享抽象；若 P3 出现第二处同构缺陷，再按矩阵退出条件重开。

### 3.2 P1：fork 受管会话契约（Crest 契约先行）

先由 adapter 侧测试骨架定义期望行为，再由 fork 提供最小公共 seam（不预置投机 API）：

| 契约项 | 规则 |
| --- | --- |
| 借入 | PalORM 会话可绑定调用方持有的 `NpgsqlConnection` + 已开启 `NpgsqlTransaction`，会话不得自建第二连接 |
| 租约与身份 | 会话携带租约/身份（连接实例 + 事务本地标识）；被释放/过期会话上的读写确定性失败（fail-closed） |
| 禁降级 | 受管模式关闭重连（`RebuildConnectionIfNeeded` 类路径）、读路由、独立读连接、自治 commit/rollback/dispose、隐式回填重放 |
| 取消/清理 | 取消与连接中断分类透传；清理只释放会话自身，不处置借入资源 |
| 结算 | commit 结果三分类（Committed / KnownRollback / Unknown）可被上层观察，不得把 Unknown 标成成功或已知回滚 |

验收：fork `ManagedSessionContractTests`（owned/borrowed 双夹具）+ `ManagedSessionPostgreSqlFaultTests`（真实 PG 故障切点）+ 原生 publish/link/run；Crest 侧 P1 RED 探针（外部活事务拒绝、同连接回滚对照、失效事务拒绝）在 net11 线复验通过。

### 3.3 P2：UoW Provider 映射（复用现有内核）

现有 SPI（`UnitOfWorkServiceCollectionExtensions.AddUnitOfWorkProvider`，`Data.Abstractions`）：单一绑定索引 + 组合期 fail-fast + 执行前能力校验（`UnitOfWorkScopePreflight`）。adapter 实现：

- `PalOrmUnitOfWork`：`IUnitOfWork` + `IUnitOfWorkWithEvents` + `IUnitOfWorkAbandonable` + `IUnitOfWorkCommittedNotifier` + `IUnitOfWorkManagedResource`，形状对齐 `EfCoreUnitOfWork`（`src/Persistence/CrestCreates.Data.EFCore/UnitOfWork/EfCoreUnitOfWork.cs`）。
- 事务租约：`PalOrmTransactionLeaseProvider`（lease 语义与 EF 同口径：租约 = 当前绑定事务身份，只读），borrower 适配 P1 的借入会话；受管资源身份暴露给 `UnitOfWorkExecutionTokenAccessor` 组合。
- 能力声明（`UnitOfWorkProviderCapabilities`）：`SupportsTransactions=true`；`SupportedIsolationLevels` 按 P2 实测登记（PG ReadCommitted/RepeatableRead/Serializable 逐项证据，未验证即不声明）；abandon 语义（PromptTermination/DiscardUncommitted）按实测二选一，不满足即不声明并由 preflight 拒绝。
- `RequiresNew`：仅当 fork 能提供独立会话/连接隔离并通过套件才声明 `supportsRequiresNew + ambientContextFactory`；否则沿用 FreeSql/SqlSugar 先例，执行前确定性拒绝。
- 结算：复用内核四维结果（参与状态/事务结果/通知结果/释放），提交结果映射必须三分，不得一律记 `Unknown`：
  - **提交派发失败/响应丢失** → `Unknown`（内核既有：回滚尝试不改写 Unknown）；
  - **提交已确认、事务句柄清理（Dispose）失败** → provider 必须抛 `UnitOfWorkCommitCleanupFailureException`（`Data.Abstractions/UnitOfWorkExceptions.cs:36`）；内核固定 `Committed` + `Failed`（`UnitOfWorkScopeSettlement.cs:88-94`），不得改写为 Unknown、不得触发重放。P2 以真实 PG 验证「提交已落库、清理失败入诊断、无第二次写入」；
  - **提交前 flush/rollback-only/终结失败** → 既有 `KnownRollback`/`Unknown` 阶梯不变（含 abandon 清理失败对称语义）；
  - 提交确认后才发通知（`IUnitOfWorkCommittedNotifier`）；回滚/abandon 不得部分提交（PORM-I02/I04）。
- 注册：`AddPalOrmWithUow()`（模块 + binding + 能力），`AddCrestPalOrmRepositories()` 泛型仓储注册（`ICrestRepositoryBase<,>`/`IRepository<,>`）。与 EF 同宿主并存策略在 P2 定案：同一 UoW 只能一个 provider 绑定（内核既有 fail-fast），跨 provider 组合明确拒绝。

验收：复用既有 UoW provider 契约套件形状（EF 对照），新增 `PalOrmProviderUoWContractTests`、`PalOrmCommitOutcomeAndResourceOwnershipTests`；真实 PG 上 Required/RequiresNew/rollback-only/abandon/取消/未知提交矩阵。

### 3.4 P3：有界仓储与查询面

- `PalOrmRepository<TEntity,TKey>` / `PalOrmRepository<TEntity>` 实现 `IRepository` + `ICrestRepositoryBase`（生成 CRUD 实际依赖后者，`src/Framework/Ddd/CrestCreates.Domain/Repositories/ICrestRepositoryBase.cs`）。参照 FreeSql/SqlSugar 独立实现先例，但执行面用 PalORM 编译期生成命令 + 参数化链式查询。
- `GetQueryable()`：**确定性 `NotSupportedException`**（沿用矩阵「伪 IQueryable unsupported」条款）；`IQueryableBuilder` 由 `PalOrmQueryableBuilder` 实现，映射到 PalORM 链式构建器（参数化条件、稳定排序、`ToPagedResultAsync`、投影、count）。
- 租户/软删/审计/并发在仓储内强制执行：租户列谓词（读/写归属）、`[SoftDelete]` live-row、`[ConcurrencyCheck]` 版本化写入、审计 stamp；普通受管入口不暴露 `Raw`/`IgnoreFilters`/hard-delete。
- 数据权限（读路径）：`IDataPermissionFilter`（`Domain.Shared/DataFilter`）当前以 `IQueryable` 为形状、由生成 CRUD 服务与 `CrestAppServiceBase` 调用，不在仓储内部。P3 提供 builder 形状的过滤应用（`PalOrmQueryableBuilder` 上等价 Self/Org/租户谓词），并证明与 EF 差分等价；若 RED 证明需要独立强制谓词 seam（混合 OR/JOIN/count/分页/投影/批量无法用现有 builder 表达），才向 fork 提 `MandatoryPredicateContractTests` 对应能力。
- **写入路径强制点（评审 P1，必须随 P3/P4 交付）**：生成 CRUD 的 Update/Delete 是 `Repository.GetAsync(id)` → `ValidateDataOwnershipAsync`（默认仅租户匹配，`CrudServiceImplementationEmitter.cs:309-324`）→ `Repository.UpdateAsync/DeleteAsync`（同文件 `:157-216`），**不经过查询 builder 的数据权限过滤**；只给查询侧加 Self/Org 谓词不会约束按键写入。**预读（包括带权限谓词的读）不构成写入授权**：ReadCommitted 下预读与写入之间目标行的租户/归属可被并发修改，`ValidateDataOwnershipAsync` 通过也不代表写命令执行时仍满足约束。因此 P3/P4 必须以**最终写命令原子校验**承载数据权限——Update/Delete 编译为条件写入，WHERE 同时包含主键、租户、Self/Org 归属、软删状态与并发标记，受影响行数为 0 即按「目标不存在或不可见」fail-closed（不回读放行、不降级为无谓词写入、不重试掩盖）。唯一例外是给出证据的锁/隔离级别 + 事务边界等价保证（写命令持有覆盖归属列的锁且归属在事务内不可变，并以真实数据库并发测试证明），否则一律按原子校验实现。验收两条负控：(1) 同租户内超出 Self/Org 范围的按键 Update/Delete，断言业务入口/仓储写入调用计数为 0 且真实 DB 零写入；(2) **预读后归属变更并发负控**——在预读与写命令之间并发修改目标行的租户/归属（或置为软删），断言写命令受影响行为 0、数据库零越权写入、对外表现为「不存在或不可见」。
- 差分与负控：`PalOrmRepositoryContractTests`（对照 EF 的 observable semantics，而非语法）、`PalOrmTenantDataPermissionContractTests`（跨租户/JOIN/count/page/aggregate/update/delete/upsert 负控矩阵，fail-closed）。

### 3.5 P4：映射、SourceGen 与 Generated CRUD 接入

- 映射：`[Entity]` 生成链现有产物是 EF 专属 `{Entity}Mapping : IEntityTypeConfiguration<T>`（`EntitySourceGenerator`）。PalORM 侧**落地为外部映射声明**（路线 B，2026-12-09）：实体源码不新增 ORM 注解，消费者以 MSBuild 项 `@(CrestPalOrmMapping)`（实体全名 + `Table` 元数据）声明映射，Crest 预编译步骤校验后生成 schemaVersion-1 声明 JSON（AdditionalFile），由 crest.4 `PalORM.SourceGen` 经外部映射协议消费；`[GenerateObjectMapping]`（DTO↔实体内存映射）与持久化映射边界不变。原「Crest SG 生成 `[Table]/[Key]/[Column]` 声明」方案不再实施。
- **编译顺序（评审 P2，G4 验收条件；落地修订 2026-12-09）**：PalORM SourceGen 经 `ForAttributeWithMetadataName("PalORM.TableAttribute")` 发现实体，**看不到同一编译轮内其他生成器的输出**。落地机制满足该约束：声明 JSON 由 BuildTasks 在 `CoreCompile` 之前生成（普通 AdditionalFile 输入，沿用 #128 的 BuildTasks 前置物化模式），crest.4 SG 只消费声明文件，无 SG-to-SG 依赖；无声明项时确定性输出空集 `{"schemaVersion":1,"entities":[]}` 且被 crest.4 接受，非法声明（未知/重复/非法 JSON、工厂参数与列 CLR 类型/可空性双射、`ISoftDelete`、未知类型）由 `CCCREPO006` fail-closed 拒绝。G4 以真实 MSBuild 消费者断言发现顺序与 `CoreCompile` 输入清单（`PersistenceCompositionTests` 断言声明 JSON、生成产物与 `CrestCreates.Crud.inputs.json` 指纹）。
- 仓储生成（评审 P2 修正）：正式入口是 `[Entity(GenerateRepository=true)]` → `EntitySourceGenerator.GenerateRepositoryImplementation`（`EntityGenerator/EntitySourceGenerator.cs:94-97` 调用、`:309` 实现），诊断在 `RepositoryGeneratorDiagnostics`（非 EF → `CCCREPO001`、未知值 → `CCCREPO002`，error、无 fallback）。P4 新增 `"PalOrm"` 分支（生成 `PalOrmRepository` 派生或独立 base）并调整 `CCCREPO001` 对 PalOrm 的适用性；`RepositorySourceGenerator.GenerateRepositoryImplementation`（`:509`，switch 在 `:516-530`）是死代码（调用点 `:230` 注释），不修改。验收以真实 MSBuild 消费者验证声明→诊断→生成全链（含 netstandard2.0 生成器在消费者工程中的行为）。
- Generated CRUD 查询适配：typed adapter 当前静态生成 `IQueryable<T>` 形状（`CrudTypedQueryAdapterEmitter`：过滤器 switch → `Where` 表达式组合、`Count/Skip/Take/ToList`）。P4 将 emitter 参数化为**按 Provider 输出**：EF 保持现状；PalORM 变体输出 `PalOrmQueryableBuilder` 调用（静态、编译期生成、无表达式翻译、无伪 IQueryable）。生成服务实现（`CrudServiceImplementationEmitter`）的 `GetQueryable()` 读路径同批参数化；`[UnitOfWorkMo]` 与 `IDataPermissionFilter` 绑定维持内核路径。
- 注册与 JSON：复用现有每程序集激活（`AddGeneratedCrud` 贡献 + handler module + per-Host JSON configurator）与 JsonContracts 预编译 root 闭合；PalORM 变体不得引入运行时反射或宽泛 preservation root。多程序集模型、继承/值转换/nullable、真实表 drift（`ValidateSchemaAsync` 夹具）纳入验收。
- 部署：生产 schema 版本化沿用既有显式部署迁移路径（PORM-I08），不引入第二迁移框架；`MigrateAsync` 仅限测试夹具/专用容器。

验收（落地入口，2026-12-09）：`PalOrmGeneratedCrudNativePipelineTests`（Native publish/link/run + 真实 PG，含错误期望负控）；`PersistenceCompositionTests`（隔离 feed 的 crest.4 包身份与独立 NuGet 消费 + 真实基类实体 AOT 消费者）；`tests/Persistence/CrestCreates.PalORM.Materialization.Tests`（真实 `Asset` 聚合声明→生成→PG 运行时全链，含 R4-02 同形状基准与 R4-03 组织范围对照；已并入 solution/CI）；映射负控（未知/重复/非法声明、工厂参数双射、`ISoftDelete`、未知类型 → `CCCREPO006`，无静默回退）。

### 3.6 P5：业务金链（AssetManagement 先行）

链路：Generated endpoint → Capability 管线（ContextRequirement → ExecutionFrame → 授权）→ UoW（PalORM provider）→ 仓储/查询 → PostgreSQL → 提交后事件/Outbox（仅当物理共享事务经组合验证）。验收覆盖：回滚、崩溃恢复、commit unknown、并发请求、重启与重复投递；CAP/Runtime 组合按 PORM-I09 只认实测共享事务，否则准入前拒绝并保持既有契约。

### 3.7 组合与运行时边界

- Runtime Stores（Persistence.PostgreSql）不改写、不迁移；PalORM 不是 Runtime store 的替代。
- Outbox/事件发布：PalORM 写入与事件行只有在同一物理事务内才计原子性；否则显式非原子并拒绝声称。
- CAP：独立阶段探针，未经真实资源准入不宣称组合。

## 4. 阶段路线（Gate 映射 Issue #197 §4）

| 阶段 | 交付 | Gate 退出证据 |
| --- | --- | --- |
| P0（进行中） | fork 基线资格：net11 重基线 + fork 冻结正式候选提交/版本/包身份/CI 加固 + 上游失败根因核实 | G0：可复现基线与 go/no-go；清单见 P0 ADR §8 |
| P1 | fork 受管会话契约（borrowed connection/transaction、租约、禁降级、结算三分类） | G1：真实 PG 故障契约套件 + owned 回归 + 原生 publish/link/run |
| P2 | `CrestCreates.Data.PalORM` adapter：UoW provider + 能力 + lease/borrower + 注册；CapabilityMap 登记；`OrmProvider.PalOrm` | G2：既有 UoW provider 套件形状 + 真实 PG 故障证据；RequiresNew/isolation 逐项实测或拒绝 |
| P3 | 有界仓储/查询面 + 租户/软删/审计/并发/数据权限强制 + EF 差分矩阵 | G3：差分契约套件 + 负隔离矩阵（fail-closed），真实 PG |
| P4 | PalORM 映射生成 + `[GenerateRepository]` 分支 + Generated CRUD emitter 参数化 + JSON/注册闭合 | G4：独立 NuGet/MSBuild 消费者（真实声明→诊断→生成链 + 编译顺序断言）+ Trim/Native publish-link-run + 映射负控 |
| P5 | AssetManagement 金链闭环 | G5：业务主链证据 + 独立审查 |
| P6 | 生产资格：soak/并发/性能预算、安全/依赖/许可审计、升级/回滚指南、支持矩阵与包来源/CI | G6：APPROVED / APPROVED_WITH_NON_BLOCKING_GAPS / NOT_READY |

每阶段激活时才创建子任务/子 Issue；跨仓库引用固定到具体 commit/包版本/PR（Issue #197 激活规则）。

## 5. 不变量落点映射（PORM-I01…I10）

| 不变量 | 本仓库落点 |
| --- | --- |
| I01 依赖方向 | `CrestCreates.Data.PalORM` 引用边界 + `DependencyBoundaries.Tests` 新守卫（adapter 禁引 EF/FreeSql/SqlSugar；核心/Runtime 禁引 PalORM；AotHost 闭包无 EF） |
| I02 事务唯一权威 | 复用内核 lease/token/settlement；PalOrmUnitOfWork 不自建第二生命周期；加入既有 UoW 契约套件 |
| I03 受管会话禁逃逸 | P1 契约套件（重连/路由/独立连接/清空事务禁令）+ P2 borrower 绑定 |
| I04 未知提交语义 | 内核四维结果；PalORM commit 异常 → Unknown；`PalOrmCommitOutcomeAndResourceOwnershipTests` |
| I05 租户/权限不可弱化 | 仓储内租户/软删谓词 + builder 形状数据权限 + 混合形状负控矩阵；受管入口无逃逸 API |
| I06 等价语义 | EF vs PalORM 差分套件（observable semantics，非语法）；显式写入、无隐式客户端过滤 |
| I07 无反射/无静默回退 | SG 编译期产物 + JsonContracts root + 原生门禁 IL 断言；外部映射声明管线（`@(CrestPalOrmMapping)` → 声明 JSON，`CCCREPO006` fail-closed）与 PalORM 原生复合信号证据（`PalOrmGeneratedCrudNativePipelineTests`、`PersistenceCompositionTests`）；禁 wide preservation root |
| I08 显式 schema | 既有部署迁移路径；`ValidateSchemaAsync` 仅 drift 测试 |
| I09 组合不混淆 | CAP/Outbox 共享事务探针在 P5 独立激活；不支持组合准入前拒绝 |
| I10 fork 来源可复现 | P0 ADR §5/§8：包身份、SBOM、许可、CI 加固、上游失败登记 |

## 6. 测试骨架（仓库化命名）

```text
CrestCreates（新增，P2–P5 逐步激活）：
  PalOrmProviderUoWContractTests            P2  （复用既有 Provider/UoW 契约形状）
  PalOrmCommitOutcomeAndResourceOwnershipTests P2
  PalOrmRepositoryContractTests             P3  （对照 EF observable semantics）
  PalOrmTenantDataPermissionContractTests   P3  （负隔离矩阵 + 同租户越权按键写负控：零写入口调用/零 DB 写入）
  PalOrmWritePathScopeTests                 P3/P4（Update/Delete 最终命令原子约束：租户+Self/Org+软删+并发 WHERE；
                                             含「预读后归属变更」并发负控——预读与写命令之间并发改归属/软删，
                                             断言受影响行 0、零越权 DB 写入、对外按不可见处理）
  PalOrmDependencyBoundaryTests             P2  （或并入 DependencyBoundaries 守卫）
  PalOrmGeneratedCrudNativePipelineTests    P4  （独立包 + 原生 publish/link/run）
  PalOrmBusinessOutboxCompositionTests      P5
  PalOrmBusinessCrashRecoveryTests          P5
fork（跨仓库）：
  ManagedSessionContractTests / ManagedSessionPostgreSqlFaultTests   P1
  MandatoryPredicateContractTests（仅 P3 RED 证明需要时激活）
  PackageConsumerNativeAotTests                                     P0/P4
```

证据要求沿用 Issue §6：SHA/依赖锁/SDK/RID/fixture 版本、Case ID 映射、RED/green、命令与产物、故障切点与外部 DB 状态、原生可执行调用输出、包消费证明、负例与未支持矩阵；blocked/skipped 与 passed 分开记账。

## 7. 风险与诚实边界

- **PalORM 链式查询运行期构建 SQL**（参数化、零反射）与 EF 的语义等价只能按差分矩阵逐项声明；JOIN/聚合/投影外的复杂形状默认拒绝，不做客户端过滤。若 P3 差分暴露 builder 表达力缺口，才评估向 fork 提强制谓词/查询 seam，且须以 RED 证据为前提。
- **Generated CRUD emitter 参数化**是框架级生成器改动：EF 输出必须零 diff（既有 GeneratedCrud 夹具 28/28 = 25 非原生 + 3 NativeAOT 门禁，见支持矩阵 §2.1——不把 28 当作独立原生计数；外加 JSON 快照/typing 套件回归）；PalORM 变体只生成有界查询面，不生成通用 LINQ。
- **结算语义**：Unknown/回填/崩溃恢复在 P1/P2 逐项验证；不为 PalORM 放宽内核已收口的四维结果。
- **证据身份**：P0 日志为 net10 契约基线历史证据；net11 重基线完成前不构成 net11 结论。NativeAOT 声明只覆盖实际执行的 fixture 场景（linux-x64），不推导其他 RID/方言/Provider 组合。
- **fork 上游健康**：Nightly（CI Health Check）与 Performance Gate（Restore）失败根因未核实；不以其 CI 结果作 fork 验收，也不静默禁用失败门禁。

## 8. 立即下一步

1. **P0/G0（本设计 PR 之后立即执行）**：fork 冻结正式候选提交（打包补丁入库、版本/tag、SBOM/包哈希）；在 net11 契约（`f999b048` 构建产物）上重跑组合 Trim/Native 与独立包资格；P1 RED 探针 net11 复验；更新 P0 ADR §8 勾稽。
2. G0 通过后按 §4 激活 P1（fork 受管会话契约）子任务；P1 与 P2 按 Issue 规定的 handshake 交错推进。
3. CapabilityMap 的 PalORM adapter 准入条目随 P2 项目创建同批提交（8 要素，门禁强制）。
