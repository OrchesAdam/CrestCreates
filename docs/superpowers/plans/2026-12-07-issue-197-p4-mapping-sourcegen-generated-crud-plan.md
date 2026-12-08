# Issue #197 P4 实施计划：映射、SourceGen 与 Generated CRUD 接入

- 状态：计划阶段（S1 起 TDD 实施）
- 上游：master `0f1b1f3d`（P1 证据 #204、G0 证据 #203、P2 #205、P3 #207 均已合入；
  PalORM feed crest.3）
- 设计依据：`docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md`
  §2 / §3.1 / §3.2–§3.5 / §6 / §7；P3 计划裁定 D2/D5（映射只走 plain 列、
  `[TenantAware]/[SoftDelete]/[ConcurrencyCheck]` 注解禁用、闭包求值 JIT-only 的
  P4 退出路径）
- 门禁：G4 = 真实声明→诊断→生成链（独立 NuGet/MSBuild 消费者 + 编译顺序断言）
  + Trim/Native publish-link-run（真实 PG）+ 映射负控
- 证据目标：`logs/issue-197-p4/g4/README.md`

## 1. 范围

交付物（spec §3.5）：

1. **PalORM 映射对位（D1）**：`[Entity]` 生成链的 PalORM 分支；映射注解
   `[Table]/[Key]/[Column]`（+`[NotMapped]`）**在实体源码声明**（理由见 D1），
   Crest 侧生成「等价编译期映射描述 + 校验」（`{Entity}PalOrmMapping.g.cs`），
   EF 路径（`{Entity}Mapping : IEntityTypeConfiguration<T>`）零 diff。
2. **仓储生成分支（D6）**：`EntitySourceGenerator.GenerateRepositoryImplementation`
   新增 `"PalOrm"` 分支，生成 `{Entity}Repository<TProvider> : PalOrmRepository<{Entity},{Key},TProvider>`；
   `RepositoryGeneratorDiagnostics` 把 PalOrm 从 `CCCREPO001` 拒绝面移出，
   新增映射负控诊断 `CCCREPO003/004/005`；EF 的 `I{Entity}Repository` 接口生成对
   PalOrm 跳过（其签名是 EF 表达式形状）。
3. **Generated CRUD typed adapter 参数化（D4/D5）**：`CrudTypedQueryAdapterEmitter` 与
   `CrudServiceImplementationEmitter` 按 Provider 分叉；EF 输出逐字节不变；PalORM
   变体输出**值优先** typed query 调用（静态、编译期生成、无表达式翻译、无伪
   `IQueryable`），执行走 async builder。
4. **PalORM typed query 公共 seam（D3）**：`CrestCreates.Data.PalORM.Query` 新增
   `IPalOrmQuerySource<TEntity>` / `IPalOrmTypedQuery<TEntity> : IQueryableBuilder<TEntity>`，
   值 + 操作符直接构造参数化 `PalOrmSqlFragment`（列名经 `ResolveColumn`，
   LIKE 以 `ESCAPE '!'` 转义，空集合 IN 按 EF 语义，enum 按默认 TEXT 存储）。
5. **Provider 选择机制（D2）**：项目级 MSBuild 属性 `CrestCreatesCrudQueryProvider`
   （`EfCore`（默认）/`PalOrm`）流入输入清单、任务、工具、模型与增量指纹；未知值
   确定性失败（CCCRUD009）。
6. **预编译映射校验（D7）**：`CrudGenerationModelBuilder` 在 PalOrm 模式下校验
   实体映射形状（`[Table]`/恰一 `[Key]`/租户列非空/枚举别名与 `StoreAs`），
   错误确定性阻断构建，无静默空映射。
7. **JSON/注册闭合（D8）**：复用 `AddGeneratedCrud` 激活与 JsonContracts root 闭合；
   PalORM 变体不引入运行时反射或宽泛 preservation root。
8. **G4 测试与证据（D9）**：golden/单元、真实 MSBuild NuGet 消费者、真实 PG 集成
   套件、NativeAOT publish-link-run 门禁；证据归档 `logs/issue-197-p4/g4/`。

不做（P4 边界）：

- 不做 P5 业务金链（AssetManagement 接入、Outbox/CAP 组合）——路线 §3.6。
- 不扩展 PalORM fork；不新增迁移框架；`MigrateAsync` 仅限测试夹具/专属容器。
- 不为 PalORM 变体实现 Include/JOIN/GroupBy/Distinct/原生查询透传、任意表达式翻译；
  不支持 `[Column(StoreAs=…)]` 枚举与别名枚举的过滤（D7 诊断拒绝）。
- 不改变 EF 路径的任何生成产物（golden 逐字节断言）；不改 `RepositorySourceGenerator`
  死代码（spec §3.5 明确不动）。

## 2. 裁定记录

### D1 映射声明来源：实体源码 authored 注解 + Crest 生成校验描述（偏差登记）

事实约束：

1. PalORM SourceGen 经 `ForAttributeWithMetadataName("PalORM.TableAttribute")` 发现实体，
   只认**源码语法树**中的注解（同轮生成器输出不可见）。
2. C# partial 类只能在**类级**补充注解；`[Key]`/`[Column]` 是属性级注解，无法在另一个
   partial 声明中补加；`[Key]` 又是 PalORM 生成的硬性要求（`TableModel` 枚举属性 +
   `SourceGenerationValidation.CanGenerateEntity` 恰一 `[Key]`）。
3. 因此「生成 `[Table]/[Key]/[Column]` 声明」在属性级上不可实现；spec 提供的替代路线是
   「或**等价的编译期映射描述**」。

裁定：

- PalORM 映射注解（`[Table(name)]`、恰一 `[Key]`、逐列 `[Column(name)]`、域事件
  `[NotMapped]`）由**实体源码**声明，是 PalORM SG 的唯一发现来源（P3 D2 已限定
  plain 列，`[TenantAware]/[SoftDelete]/[ConcurrencyCheck]` 一律禁用）。
- `EntitySourceGenerator.GenerateOrmMappings` 新增 `"PalOrm"` 分支：读取实体符号上的
  已声明注解，生成 `{Entity}PalOrmMapping.g.cs` —— 等价编译期映射描述：`const` 表名、
  属性→列名的静态映射、Crest 侧约定对照（表名 vs `[Entity(TableName)]`、
  `IMustHaveTenant.TenantId` 非空且已映射、`IHasConcurrencyStamp.ConcurrencyStamp`
  已映射）。该描述供 G4 漂移夹具（`ValidateSchemaAsync`）与测试消费，不冒充 PalORM SG 输入。
- 编译顺序验收改为断言真实事实：PalORM 注册来自源码声明（消费者编译产物中
  `DataSession.From<T>` 可用），CRUD bundle 经 #128 前置物化进入 `Compile`（既有
  manifest 顺序断言保留），且映射缺失时确定性失败（D6/D7 诊断），无静默空映射。

### D2 Provider 选择：项目级 MSBuild 属性

- 新属性 `CrestCreatesCrudQueryProvider`（`EfCore` 默认 / `PalOrm`），在
  `CrestCreates.JsonContracts.Build.Common.props` 设默认值；未知值 → `CCCRUD009`
  确定性失败（manifest 阶段或工具阶段，二者同码）。
- 流入链：props → `WriteCrestCrudInputManifest.QueryProvider`（增量指纹）+
  `GenerateCrestCrudArtifacts.QueryProvider` → `CrudPrepareRequest.QueryProvider` →
  `CrudPrecompileEngine.Run(..., queryProvider)` → `CrudGenerationModelBuilder.Build(
  compilation, assemblyName, queryProvider)` → `CrudGenerationModel.QueryProvider`。
- 输入清单 schema 若被读者严格校验，则升级 `crud-inputs-v2`（随实现确认）；
  Provider 切换必须使 bundle 失效重建。
- IDE 诊断一致性：props 声明 `<CompilerVisibleProperty
  Include="CrestCreatesCrudQueryProvider" />`；`CrudServiceSourceGenerator` 从
  `AnalyzerConfigOptionsProvider` 读取 `build_property.CrestCreatesCrudQueryProvider`
  后传给同一 `Build`，保证 analyzer 与工具同码同判。
- 否决的替代：按 `[Entity].OrmProvider` 推断（CRUD 服务声明不要求实体有 `[Entity]`，
  Widget 夹具即无）；按消费者程序集引用推断（不可靠且有歧义）。

### D3 PalORM typed query 公共 seam（值优先、无表达式翻译）

`src/Persistence/CrestCreates.Data.PalORM/Query/` 新增公共契约：

```csharp
public enum PalOrmFilterOperator
{ Equals, NotEquals, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual,
  Contains, StartsWith, EndsWith, In, NotIn, IsNull, IsNotNull }

public interface IPalOrmTypedQuery<TEntity> : IQueryableBuilder<TEntity> where TEntity : class
{
    IPalOrmTypedQuery<TEntity> WhereValue<TKey>(
        Expression<Func<TEntity, TKey>> selector, PalOrmFilterOperator op, TKey value);
    IPalOrmTypedQuery<TEntity> WhereValues<TKey>(
        Expression<Func<TEntity, TKey>> selector, PalOrmFilterOperator op, IReadOnlyList<TKey> values);
    IPalOrmTypedQuery<TEntity> WhereNull<TKey>(
        Expression<Func<TEntity, TKey>> selector, bool isNull);
}

public interface IPalOrmQuerySource<TEntity> where TEntity : class
{
    IPalOrmTypedQuery<TEntity> CreateTypedQuery();
}
```

- 实现者：`PalOrmQueryableBuilder<TEntity,TProvider>`（internal）实现 typed 接口；
  `PalOrmRepository` 公开实现 `IPalOrmQuerySource<TEntity>`，`CreateTypedQuery()` 与
  `CreateBuilder()` 同源注入强制谓词（租户/软删/数据权限）。
- 语义：selector 仅取成员名（静态解析，null/非成员选择器确定性
  `NotSupportedException`），值直接进入 `PalOrmSqlFragment` 参数槽——**不构造表达式树、
  不触发闭包求值**（P3 D5 的 P4 退出路径），NativeAOT 安全。
- 操作符 SQL 形状（与 bounded translator 语义对齐，集中在本 seam）：
  `= / <> / > / >= / < / <=`；字符串 `Contains/StartsWith/EndsWith` →
  `LIKE {0} ESCAPE '!'`（`!`/`%`/`_` 转义）——不用反斜杠规避 MySQL 字符串转义歧义；
  `In/NotIn` → `IN (…)`，空集合恒假/恒真（EF 语义）；`IsNull/IsNotNull` →
  `IS NULL / IS NOT NULL`；Equals/NotEquals 值为 null 时退化为 `IS [NOT] NULL`
  （与 translator 一致）。
- 枚举：按 PalORM 默认存储（`EnumStorageKind.AsString`，TEXT）传 `ToString()` 值；
  `[Column(StoreAs=Int32/Int64)]` 与别名枚举在声明侧被 D7 诊断拒绝，不做静默转换。
- 不在 seam 内的成员沿 `IQueryableBuilder` 的既有确定性 `NotSupportedException`。

### D4 typed adapter 发射器参数化（EF 零 diff）

`CrudTypedQueryAdapterEmitter` 按 `model.QueryProvider` 分叉：

- `EfCore`：现文件输出**逐字节不变**（golden 基线断言），仅做代码组织上的抽取。
- `PalOrm`：生成 `ExecuteAsync(IPalOrmTypedQuery<TEntity> query, ListRequest input,
  CancellationToken ct)`：
  - `ApplyFilters`：字段 switch 保留（未知字段/操作符仍 `QueryPlanException`，同码同文案），
    每个 case 用既有 `FilterValueReader` 读值后调用 `WhereValue/WhereValues/WhereNull`；
  - `ApplySorts`：排序 case 输出 `query.OrderBy/OrderByDescending/ThenBy/ThenByDescending`
    （成员 selector，无闭包），默认稳定序与 EF 变体相同（CreationTime desc + Id desc，
    无 CreationTime 时 Id desc）；
  - 总数/分页：`await query.CountAsync(ct)` 与
    `await query.Skip(input.GetSkipCount()).Take(input.PageSize).ToListAsync(ct)`；
  - 投影复用既有 `{Entity}ObjectMappings.ToTarget`，返回同形 `PagedResultDto<TDto>`。
- 使用说明：PalORM 变体的 usings 指向 `CrestCreates.Data.PalORM.Query` +
  `CrestCreates.DbContextProvider.Abstract`（消费者选择 PalOrm 时必然引用）。

### D5 服务发射器读路径（UoW 与数据权限内核不动）

`CrudServiceImplementationEmitter` 按 Provider 分叉：

- `EfCore`：现输出逐字节不变。
- `PalOrm`：
  - 新增私有助手 `CreateTypedQuery()`：
    `Repository is IPalOrmQuerySource<TEntity> source ? source.CreateTypedQuery() :
    throw new InvalidOperationException(…)`（fail-closed，消息指明 PalORM seam）；
  - `GetByIdAsync`：typed 查询 `WhereValue(e => e.Id, Equals, id).FirstOrDefaultAsync(ct)`，
    不再有闭包谓词；
  - `GetListAsync`：**不调用** `ApplyDataPermissionFilterAsync`（仓储已注入强制谓词，
    重复应用会产生双重过滤/语义漂移）；`ConfigureListQueryAsync` 钩子签名参数化为
    `IPalOrmTypedQuery<TEntity>`；返回 `await {Adapter}.ExecuteAsync(query, input, ct)`；
  - 写路径（`InsertAsync/GetAsync/UpdateAsync/DeleteAsync`）、审计 stamp、`[UnitOfWorkMo]`、
    权限检查与既有内核绑定不变——PalORM 仓储的条件写与 0 行 `CrestConcurrencyException`
    语义由 P3 承担。

### D6 仓储生成 PalOrm 分支与诊断

- `ExecuteGeneration`（`EntitySourceGenerator.cs:94-97`）：`GenerateRepository=true` 且
  `OrmProvider=="PalOrm"` 时，跳过 EF 形状的 `GenerateRepositoryInterface`，调用
  PalOrm 实现生成；EfCore 维持现状。
- `GenerateRepositoryImplementation` PalOrm 产物（`{ns}.PalOrm.Repositories`）：

  ```csharp
  public class {Entity}Repository<TProvider>
      : PalOrmRepository<{Entity}, {Key}, TProvider>
      where TProvider : IDbProvider
  {
      public {Entity}Repository(PalOrmUnitOfWork<TProvider> unitOfWork,
          ICurrentTenant? currentTenant = null, ICurrentUser? currentUser = null,
          ICurrentUserProvider? currentUserProvider = null,
          DataFilterState? dataFilterState = null)
          : base(unitOfWork, currentTenant, currentUser, currentUserProvider, dataFilterState) { }
  }
  ```

  泛型 provider 参数使派生类无需项目级 provider 知识；DI 由消费者按
  `AddScoped<ICrestRepositoryBase<{Entity},{Key}>, {Entity}Repository<PostgreSqlProvider>>()`
  显式绑定。
- `RepositoryGeneratorDiagnosticCodes` 新增（error，无 fallback）：
  - `CCCREPO003` PalOrmMappingMissing：`OrmProvider="PalOrm"` 的实体缺少 PalORM
    `[Table]`（或编译中找不到 PalORM 注解类型）；
  - `CCCREPO004` PalOrmKeyInvalid：`[Key]` 数量 ≠ 1 或主键不可写；
  - `CCCREPO005` PalOrmTenantShapeInvalid：实现 `IMustHaveTenant` 但 `TenantId`
    缺失/可空/未映射。
- `RepositoryGeneratorDiagnostics.Create` 调整：`"PalOrm"` 返回上述形状校验结果
  （通过则 null），`FreeSql/SqlSugar` 仍 `CCCREPO001`，未知值仍 `CCCREPO002`；
  现有 `Issue130ProviderDiagnostics*` 基线测试同步扩展（PalOrm 通过 + 三个负控）。

### D7 预编译模型校验（映射负控）

`CrudGenerationModelBuilder.Build(compilation, assemblyName, queryProvider)`：

- 未知 provider → `CCCRUD009`（error，"unknown CRUD query provider"）。
- `PalOrm` 模式逐模型校验：
  - 实体（或其基类链）有 PalORM `[Table]`；恰一 `[Key]`；
  - 实现 `IMustHaveTenant` → `TenantId` 存在、非空、未 `[NotMapped]`；
  - 过滤/排序字段为 plain 可映射列；枚举字段不得带 `[Column(StoreAs=…)]`
    或含别名成员的枚举（`CCCRUD009`，消息指出字段）；
  - 表名与 `[Entity(TableName)]` 显式值不一致 → `CCCRUD009`（防静默漂移）。
- `EfCore` 模式：不新增校验，输出保持。
- analyzer 侧（`CrudServiceSourceGenerator`）经 CompilerVisibleProperty 取得同一
  provider，复用同一 `Build`（D2）。

### D8 注册与 JSON 闭合

- 复用每程序集激活（`AddGeneratedCrud` 贡献 + handler module + per-Host JSON
  configurator）与 JsonContracts 预编译 root 闭合；PalORM 变体只改变服务体与 adapter
  的查询调用形状，DTO/契约/权限/映射种子零变化。
- 不新增运行时反射、不新增 preservation root；NativeAOT 门禁断言消费者工程零
  IL2026/IL3050 归属告警（沿用 `GeneratedCrudNativeHttpGateTests` 的门禁口径）。
- 仓储注册（`AddPalOrmUnitOfWork` + `AddScoped<ICrestRepositoryBase<…>>`）由 Host 负责，
  生成激活不替代。

### D9 G4 测试与证据矩阵

| 层 | 套件 | 断言 |
| --- | --- | --- |
| 单元/golden | CodeGenerator.Tests：`Issue130ProviderDiagnosticsBaselineTests` 扩展；EntitySourceGenerator 映射描述/负控 | PalOrm 仓储生成、`{Entity}PalOrmMapping` 形状、CCCREPO003/004/005、EF 输出零 diff |
| 单元/golden | CrudGeneration 发射器测试（新增 `CrudTypedQueryAdapterPalOrmTests`、服务变体测试） | PalOrm adapter 文案/结构、未知字段 fail-closed、EF 变体逐字节基线 |
| 模型 | `CrudGenerationModelBuilder` 测试 | Provider 进模型/指纹、CCCRUD009 负控（未知 provider/缺 [Table]/缺 [Key]/租户可空/别名枚举/StoreAs/表名漂移） |
| 真实 MSBuild 消费者（NuGet） | 复用 `Build.PackageTests` 基建，新增 PalORM 消费者用例 | 声明→诊断→生成链（缺映射构建失败；合法映射生成仓储+bundle）；编译顺序断言（manifest/bundle 进 `Compile`；PalORM 注册随源码声明生效）；Provider 切换触发增量重建 |
| 真实 PG（JIT） | `tests/Framework/Web/CrestCreates.IntegrationTests/PalOrm/PalOrmGeneratedCrudContractTests`（cc-197-pg 专属） | 生成服务全矩阵：CRUD、过滤（string eq/contains/starts/ends、int/decimal/guid/bool/enum/date、in/notin、null）、排序、分页+count、stamp 更新/删除、租户/软删/数据权限、未知字段拒绝 |
| NativeAOT（真实 PG） | 新夹具 `tests/Framework/Api/CrestCreates.GeneratedCrud.PalOrmFixture(.Domain/.Feature/.Tests)`；门禁 `PalOrmGeneratedCrudNativePipelineTests` | Release publish（NativeAOT）→ link → 原生进程内跑 CRUD 场景矩阵（真实 PG）→ 逐场景 sentinel + 总 sentinel + `EXIT=0`；消费者工程零 IL2026/IL3050；负控 mutation 使门禁失败并回收进程 |
| 漂移 | 门禁/集成内 `ValidateSchemaAsync` 夹具 | 生成映射描述 vs 真实表列集一致；列漂移产出差异列表 |

串行执行（一次一个套件），证据日志本地归档 `logs/issue-197-p4/g4/`（运行日志含元数据头
`# run/# head/# branch/# start/# cmd/# end/# exit`；`logs/` 已 gitignore、不入库）。
可复现信号由 CI 承载：PackageTests（`run-json-contract-contract-gates.sh`）、PalORM
JIT 集成（`CREST_PALORM_TEST_PG_CONNECTION`）与 PalORM native 门禁（native 区段，
证据 JSON 进 `tests/artifacts/aot-native-evidence/` artifact）。

### D10 风险与诚实边界（计划期登记）

- LIKE 的排序规则差异：PG `LIKE` 大小写敏感、MySQL 默认排序规则大小写不敏感；
  EF (Npgsql) `Contains` 常译为 `strpos`。P4 统一采用 LIKE + `ESCAPE '!'`，等值语义
  在 PG 与 EF 对齐；MySQL 大小写行为以方言为准，登记为边界而非缺陷。
- NativeAOT 面：seam 不构造表达式树、不求值闭包；排序 selector 仍为静态成员表达式，
  由 PalORM 自身编译期映射解析。若 AOT 门禁暴露 PalORM 侧表达式路径问题，按 P3 D5
  退出路径处理（生成器发强类型取值器），不降级到闭包求值。
- `[Key(AutoIncrement=false)]` 与 Guid 主键是夹具基线；数值自增主键的 CRUD 语义不在
  P4 声明内（Generated CRUD 的 Id 走路由解析，夹具覆盖 Guid）。
- 继承/值转换/nullable：nullable 列过滤与对位覆盖；EF 值转换（PalORM 无对应）不进
  PalORM 映射，实体侧用 plain 列（P3 D2）。
- 多程序集模型：PalOrmFixture 至少两个 Feature 程序集（镜像 AotFixture 双 Feature），
  验证激活聚合与 JSON root 闭合不因 provider 变化。
- 真实表 drift 由测试夹具承担，不引入第二迁移框架（PORM-I08）。

## 3. 实施步骤（TDD，按序）

- **S1 计划落库**：本文件 + 分支 `feat/issue-197-p4-generated-crud-typed-adapter-20261207`。
- **S2 seam 与单测（Crest 适配器）**：`IPalOrmTypedQuery/IPalOrmQuerySource/
  PalOrmFilterOperator` + `PalOrmQueryableBuilder` 实现 + 既有 P3 单测实体上的
  `PalOrmTypedQueryTests`（运算符矩阵、LIKE 转义、空 IN、null 退化、非成员 selector
  拒绝、强制谓词并存）。RED 先行（接口缺失 → seam 测试红）。
- **S3 仓储生成分支**：诊断码 + `RepositoryGeneratorDiagnostics` + `EntitySourceGenerator`
  PalOrm 分支（接口跳过、实现生成、映射描述）+ SG 测试（基线/负控/golden）。
- **S4 模型与预编译管道**：`CrudGenerationModel.QueryProvider` + 校验（CCCRUD009）+
  MSBuild 属性/任务/运输/引擎/清单指纹 + 测试（模型单测 + 增量指纹测试）。
- **S5 发射器参数化**：typed adapter 与 service emitter 分叉；EF golden 零 diff 断言；
  PalORM 变体输出断言（含未知字段 fail-closed、async 执行形状）。
- **S6 真实 PG 集成**：PalOrmFixture 领域/服务程序集（实体带 authored 映射、双 Feature）+
  `PalOrmGeneratedCrudContractTests`（cc-197-pg）。
- **S7 Native 门禁**：`CrestCreates.GeneratedCrud.PalOrmFixture` Host（gate 模式）+
  `PalOrmGeneratedCrudNativePipelineTests`（publish/link/run、sentinel、负控）。
- **S8 独立 NuGet/MSBuild 消费者**：PackageTests 基建扩展（打包 BuildTasks/CodeGenerator/
  Core.Abstractions 到本地 feed；消费者项目声明 PalOrm CRUD + 映射；断言链与编译顺序；
  Provider 切换增量）。按实现成本决定是否将 PalORM feed 包直接以 file feed 引入。
- **S9 全量串行回归**：受影响套件逐个运行（CodeGenerator.Tests、集成、PackageTests、
  Native 门禁），EF 既有 GeneratedCrud 套件零回归；地板/文档一致性按需。
- **S10 证据与 PR**：`logs/issue-197-p4/g4/` 归档（日志元数据头、sentinel、哈希、
  负控记录）+ PR（Refs #197，不合并）。

## 4. G4 验收对照

| G4 项 | 落点 |
| --- | --- |
| 真实声明→诊断→生成链 | S3/S4/S8（SG + 预编译 + NuGet 消费者） |
| 编译顺序断言 | S4/S8（输入清单/bundle 进 `Compile`；PalORM 注册来自源码声明） |
| 映射负控（缺主键/租户列可空/未知 Provider） | S3/S4（CCCREPO003/004/005、CCCRUD009） |
| Trim/Native publish-link-run + 真实 PG | S7（逐场景 sentinel + 总 sentinel + EXIT=0） |
| JSON/注册闭合 | S6/S7（双 Feature 激活 + JSON root；零反射/宽 root） |
| EF 零 diff | S5（golden 逐字节）+ S9（既有套件回归） |

## 5. 实施偏差记录

（实施期登记；与 D1–D10 的偏离必须在此留证并说明原因。）

- **S6 差分修复（P3 表面 gap：Insert 空 Guid 主键铸值）**：S6 集成差分发现生成 CRUD
  `CreateAsync` 不预置 Id——EF 变体由 DbContext 客户端 Guid 值生成器补齐（golden 夹具
  `Widget`/`Gadget` 同样依赖此行为），而 `PalOrmRepository.InsertAsync` 原样落库零 Guid。
  修复定在仓储层（EF 对等位置）：新增 `IEntityIdSetter<TId>`（Domain.Shared，显式
  `SetId`，保持 `IEntity.Id` get-only 对外契约），`Entity<TId>` 显式实现；PalORM 仓储
  `ApplyInsertState` 在插入前对 `Guid.Empty` 主键铸值。无反射（NativeAOT 安全）、
  无发射器改动；未实现该接口的实体维持「调用方显式赋 Id」语义（登记为契约边界）。
  回归：P3 仓储契约 37 例零回归、S6 套件 6/6。

- **S5 边界登记（非偏差，D3/D4 语义的自然结果）**：PalORM typed seam 采用 SQL 三值逻辑，
  可空字段的 `NotEquals`/`NotIn` 跳过 NULL 行；EF 变体经 C# null 补偿保留 NULL 行。生成
  adapter 按 seam 语义发射（与 bounded translator 对齐），该差异与 D10 的 LIKE 排序规则
  同列，作为 provider 方言边界登记，不做静默模拟。
- **S5 golden 落地方式**：EF 逐字节基线取发射器产物（`CrudArtifactEmitter.Emit` 的
  `ProductAppService.g.cs` 与 `ProductTypedQueryAdapter.g.cs`），检入
  `tests/Tooling/CrestCreates.CodeGenerator.Tests/CrudServiceGenerator/Baselines/`；
  `CREST_UPDATE_CRUD_GOLDEN=1` 才允许重写，任何非预期 EF 输出变化都会使测试失败。

- **S7 Native 门禁落成**：Host 以 `--palorm-gate` 模式跑 11 场景（双 Feature 激活计数
  按宿主语境修正为 runtime legacy module + 2 生成 = 3；SecondFeature 未织入
  `[UnitOfWorkMo]`，故其场景只覆盖激活与 typed seam 只读路径，写路径留在主 Feature），
  逐场景 `{name}:PASS` + 总 sentinel `CRESTCREATES_PALORM_GENERATED_CRUD_NATIVE_OK`；
  `PalOrmGeneratedCrudNativePipelineTests` JIT 冒烟（11/11 + sentinel + EXIT=0；
  负控 `CREST_PALORM_GATE_MUTATION=wrong-expectation` → EXIT≠0 + create:FAIL + 无
  sentinel）与 NativeAOT publish-link-run 套件 2/2 通过（实测 `ilc` 发布预算内，
  fixture 自属项目零 IL2026/IL3050）。gate 值 JSON 手工最小转义（宿主反射禁用）。

- **S8 独立消费者落成**：PackageTests 基建扩展为可表达 PalORM CRUD 消费者（仓库相对
  ProjectReference/AnalyzerProjectReference、`Id@Version` PackageReference、额外包源、
  消费者属性注入）；`PackAsync` 增包 `CrestCreates.CodeGenerator`（analyzer 包，
  `SuppressDependenciesWhenPacking=true`，与 Core.Abstractions 同法）。新增 5 例
  （`CrudPalOrmConsumerContractTests`）：Repository 变体全链（bundle 含
  `IPalOrmTypedQuery`/`PalOrmFilterOperator` + inputs 指纹 PalOrm + outputs 所有权 +
  JSON 根含 `WidgetDto`（证明 CRUD bundle 先于 JSON 输入采集进 `Compile`）+ 分析器产出
  `WidgetPalOrmRepository.g.cs`）；Package 变体仅凭打包 toolchain/analyzer + vendored
  PalORM feed 成功生成；负控 `CCCRUD009`（未知 Provider，precompile 任务直报）与
  `CCCREPO003`（缺 `[Table]`，分析器直报）；Provider 切换（EfCore→PalOrm→EfCore）
  逐步重建 bundle 且回切后逐字节复原（Provider 进入增量指纹）。实现取舍：CRUD 消费者
  引用完整框架图，故不隔离 globalPackagesFolder（改用机器缓存 + nuget.org 源），避免
  每次夹具重复下载；Repository 变体用项目引用分析器镜像 Feature，Package 变体用
  analyzer 包验证真实 NuGet 分发。回归：PackageTests 34/34（含既有 29 例）。

- **S9 全量串行回归（终跑，2026-12-07）**：PackageTests 34/34、OrmProviders.Tests 532/532、
  CodeGenerator.Tests 510/510、IntegrationTests(`~PalOrm`) 69/69、EF GeneratedCrud
  AotFixture.Tests 28/28（含 EF Native 门禁正负控；首次 27/28 仅因缺
  `CREST_GENERATED_CRUD_TEST_PG_CONNECTION` 环境变量，指向 cc-197-pg 后全绿）；
  S7 PalORM Native 门禁 2/2。全程串行、一次一个套件。

- **S10 证据归档**：`logs/issue-197-p4/g4/`（README + 10 条日志，头部含
  run/head/branch/start/cmd/end/exit 元数据）。提交与 PR（Refs #197，不合并）经用户
  明确指示后执行（commit `16a9606c`，PR #208）。随后按用户指示将 `logs/` 加入
  `.gitignore` 并 `git rm -r --cached` 去跟踪（commit `4a0af84d`，磁盘文件保留）；证据
  改为本地归档，仓库内可复现性由 S11 的 CI 接入承担。

- **S11 评审整改（PR #208 审查 P1/P2）**：
  - P1-1 缓存隔离：toolchain/analyzer 包版本改为 fixture 每次运行唯一
    （`ToolchainPackageVersion=1.0.0-p4-<ts>-<nonce>`），Package 消费者断言
    `project.assets.json` 绑定当次版本，机器缓存不可能再掩盖源码差异。
  - P1-2 可复现性：CI 增补 `CREST_PALORM_TEST_PG_CONNECTION`（shared PG）与
    PalORM native 门禁步骤（证据 JSON 随既有 aot-native-evidence artifact 上传）；
    PackageTests 经 `run-json-contract-contract-gates.sh` 已在 CI 执行。
  - P2-2 双源一致性：`CrudGenerationModelBuilder` 校验实体 `[Entity(OrmProvider=…)]`
    与项目级 provider 一致（缺省视为 EfCore），错配报 `CCCRUD009`，不再等到运行时。
  - P2-3 CS8629：PalORM adapter 生成文件自带 `#pragma warning disable CS8629`；
    Feature 工程移除项目级 `NoWarn`，消费者测试断言构建输出零 CS8629。
  - P2-4/P2-6 用户文档：`docs/Feature/OrmProviderSupportMatrix.md` §6 登记 nullable
    过滤语义、自定义 `IDataPermissionFilter`、读路径 UoW 三条边界。
  - P2-5 native 门禁：断言发布产物为 ELF、无 `*.runtimeconfig.json`、无托管入口
    DLL；`delete-with-stamp` 场景自带隐藏断言。
  - P3：PalORM 版本单一来源（fixture 读 `Directory.Packages.props`）；“standalone”
    用例更名以准确表述框架项目引用边界；`PublishAot` 注释与实际语义对齐。
  - 保留项（有意）：analyzer 包维持 `SuppressDependenciesWhenPacking=true`（离线
    feed 消费者需要无外部依赖图）；`git rm --cached` 未删除磁盘日志，不触发
    AGENTS.md 的 99_RecycleBin 规则（该规则约束磁盘删除）。

- **S12 第二轮复核整改（PR #208 round 2，2026-12-07）**：
  - N1（必须修）读写 UoW 口径统一：PalORM 分支生成的 `GetByIdAsync`/`GetListAsync`
    补 `[UnitOfWorkMo]`（事务帧，与写方法一致），EF 分支/golden 不动；文档 §6.3 改为
    “读写都带帧”，并登记非事务性环境作用域会因 `IsTransactional` 不匹配被拒；
    JIT 覆盖新增 `Generated_palorm_reads_open_their_own_unit_of_work`（无环境作用域
    直读，模拟 HTTP GET）；native gate 的 `get-by-id` 场景改为不带手动读作用域；
    发射器单测断言两个读方法前一行必须是 `[UnitOfWorkMo]`。
  - N2：唯一版本 nonce 改为 `Guid` 8 hex；`JsonContracts.Build` 打包改 `-o` 临时
    feed（不再落 `bin/Debug`）；`DisposeAsync` 精确删除本 run 版本在全局包缓存的
    `crestcreates.jsoncontracts.build` / `crestcreates.codegenerator` 目录。
  - N3：init-only 拒绝的注释与 PR 表述收窄为“过滤/排序映射列”。
  - N4：双源校验 XML 注释登记边界（仅实体类型上的直接 `[Entity]`；继承与
    `[GenerateRepository]` 不参与），文档 §6 同步。
  - N5：native 产物断言新增 `libcoreclr.so`/`libhostfxr.so`/`libhostpolicy.so` 缺失检查。
  - N6：`CrestCreates.PalORM.SourceGen` 版本单独读取，与 Core 不一致即抛错（防未来分版
    时静默失真）。
  - N7：§4 “CRUD NativeAOT 门禁是内存 fixture”旧表述改为 EF/PalORM 两种形态。
  - N8：native 门禁绿跑显式清空 `CREST_PALORM_GATE_MUTATION`（子进程继承环境）。
  - CI：PalORM native 步骤加 `timeout-minutes: 45`。

- **S13 第三轮复核 P3 收尾（PR #208 round 3，2026-12-08）**：
  - 读路径基准（观察项，仅登记）：读帧为真实事务，无环境作用域的每次读都会
    `BEGIN`/`COMMIT`；读路径性能基准未建立，列为 P4 后续项（文档 §6.3 同步）。
  - 发版说明：非事务性环境作用域包裹生成读方法会被 `IsTransactional` 不匹配拒绝，
    文档 §6.3 增加“发版说明（P4）”显式提示调用方处理方式。
  - N5 判别力局限：single-file self-contained IL 会把 CoreCLR host 库嵌入可执行文件，
    host 库缺失断言对其无判别力；当前路径未启用 `PublishSingleFile`，注释记录该边界。
  - `PalOrmFixture/Program.cs` 注释更正：仅主 Feature 织入 Rougamo；SecondFeature
    有意不织入、其门禁场景自带显式读作用域。
