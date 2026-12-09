# Issue #197 P4a 实施计划：编译期持久化模型与 Source Generation 收敛

- 状态：计划修订 R2（2026-12-08 维护者裁定：D-A3 批准；D-A6 `REVISE_BEFORE_IMPLEMENTATION`，
  路线 B 优先评估；回执后待复审，S-A0 起 TDD；P5 保持锁定）
- 修订记录：R1 `f9adac15`（插入 P4a，处置 R1–R10）；R2 本提交（D-A3 冻结为框架语义、
  D-A6 改为路线 B 优先 + S-A0.1 前置 Gate、新增 Repository 物化兼容验收）
- 上游：master `9faf6f03`（P0 #203、P1 #204/fork#1、P2 #205、P3 #207、P4 #208 已合并；
  PalORM feed crest.3）
- 设计依据：PR #209 架构评估（2026-12-08）与维护者裁定（2026-12-08，§1.1）、
  `docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md`
  §3.7/§5、Issue #197
- 门禁：G4a = 编译期持久化层结构性重构验收（真实框架基类实体映射、生成职责收敛、
  EF 契约零回归、CRUD 暴露边界、Repository 物化兼容、AOT/多程序集消费）
- 证据目标：`logs/issue-197-p4a/g4a/README.md`（本地归档，`logs/` 已 gitignore，不入库）

## 1. 评审处置（PR #209 架构评估）

采纳评审结论：暂停 P5 实施，在 P4 与 P5 之间插入 P4a；保留运行时成果
（ManagedSession/UoW/Repository 执行层/Runtime Persistence/Outbox），只对编译期持久化层
做有边界的结构性重构；不整体重写 Source Generator。

| 评审发现 | 处置 | 落点 |
| --- | --- | --- |
| R1 真实框架实体无法映射（`[Key]` `Inherited=false`、PORM-I01、`DomainEvents`、私有 setter） | 采纳 → 物化契约 + 传输裁定 | D-A6、S-A6 |
| R2 EntitySourceGenerator 集中多 ORM、产物所有权不清 | 采纳 → 持久化 emitter 拆分与所有权表 | D-A4、S-A3 |
| R3 Generated CRUD 感知 ORM 实现细节 | 采纳 → provider emitter 收敛，业务语义单源 | D-A5、S-A5 |
| R4 实体元数据三处解析入口 | 采纳 → 单一编译期模型与单一验证权威 | D-A1、S-A1/S-A2 |
| R5 P5 D1/D2 同表 Record + 可写 CRUD 绕过领域规则（P0） | 采纳 → P5 修订：聚合零 CRUD 暴露 | P5 D1/D3 |
| R6 P5 D5 裸 `DbTransaction` 借用（P1） | 采纳 → 复用 lease 与资源身份契约 | P5 D5 |
| R7 P5 D8 commit unknown 与已确认提交后的通知失败混淆（P1） | 采纳 → 两类结果分开建模与注入 | P5 D8 |
| R8 P5 D8「恰好投递一次」表述（P1） | 采纳 → 投递 at-least-once + 消费效果幂等 | P5 D8 |
| R9 P5 D7 降级后仍可宣称 G5（P1） | 采纳 → 未全绿即不得宣称闭环 | P5 D7 |
| R10 测试夹具必须使用真实 `Entity<TId>` 基类 | 采纳 → S-A0 RED 证据 + S-A6 验收夹具 | S-A0/S-A6 |

### 1.1 维护者裁定（2026-12-08，PR #209）

| 裁定项 | 结果 | 落点 |
| --- | --- | --- |
| P4a 插入 P4 与 P5 之间 | 批准 | 维持 |
| D-A3 `CrudExposure` 默认 `None` | 批准 | D-A3（冻结为框架语义） |
| D-A6 物化传输 | `REVISE_BEFORE_IMPLEMENTATION` | 路线 B 设为优先目标架构，路线 A 降为可验证替代；A/B Spike 前移至 S-A0.1，Gate 先于模型定稿 |
| Repository 物化兼容 | 新增独立验收项 | D-A11/RMC（§3.7、S-A0.1、S-A6） |
| P5 | 继续锁定 | G4a 全绿前不实施 |

裁定要点（逐条落入计划）：

1. 不以 fork 只读这一临时执行环境权限作为长期架构依据；fork 独立工作包获授权（验证
   crest.4），范围限定为通用 External Mapping Declaration、显式属性选择、继承/约定主键、
   Static Factory Materialization；禁止 PalORM 反向依赖 CrestCreates；不整体重写
   PalORM SG 或 Crest SG。
2. Mapping Declaration 必须经普通源文件、AdditionalFiles 或其他明确编译输入传输；
   禁止同轮 SG-to-SG 依赖。路线 B 不要求消除 BuildTask，但必须消除中间 Record 和
   运行时 Mapper。
3. 允许必要的最小运行时适配（RMC），但不得重新设计已通过验收的 P0–P4 运行时语义。
4. 路线选择以实际构建、NuGet、多程序集、NativeAOT 及运行时组合证据为依据；证据不足时
   选择 A 也须满足 D-A6 的附加证明条件。

## 2. 范围

### 2.1 做（结构性重构）

1. **单一编译期实体模型**：Roslyn-free 的 `EntityCompilationModel`（Identity/Property/
   Persistence/Behavior/CrudExposure/Materialization），由单一 `EntityModelReader` 从符号
   读取，analyzer 与 build task 源链接共享同一实现。
2. **单一验证权威**：PalORM 契约（`CrudGenerationModelBuilder.cs:653`）、映射描述属性枚举
   （`EntitySourceGenerator.cs:743`/`:801`）合并为一套 `PersistenceModelValidator`；
   同一诊断 ID、同一判定。
3. **持久化 emitter 拆分与产物所有权**：EfCore/PalORM/SqlSugar/FreeSql 映射从
   `EntitySourceGenerator` 迁出为独立 emitter；`RepositorySourceGenerator` 只保留遗留
   `[GenerateRepository]/[GenerateEntity]` 家族与注册；每类产物只有一个责任方。
4. **CRUD 暴露边界**：`[Entity]` 新增 `CrudExposure`；仅 `None`/`Full` 两个有效值，默认
   `None`；`[GenerateCrudService]` 要求显式 `Full`；`Full` 需要 CRUD 可写形状（写字段
   公共/内部非 init setter + 可物化构造）；域聚合声明 `None`，不生成通用写入口。
5. **CRUD provider emitter 收敛**：服务实现与 typed query adapter 拆为 neutral 骨架 +
   `ICrudProviderEmitter`（EfCore/PalOrm）；业务语义（过滤/排序/分页/所有权/授权/事务帧）
   单源；双 provider 一致性套件。
6. **领域实体物化契约与传输**：`[EntityMaterializer]`（Domain.Shared，非 ORM 专属）标注
   静态工厂（如既有 `Asset.Rehydrate`）；按参数名映射持久化属性；传输按 D-A6 先验证
   路线 B（PalORM 原生直映，fork crest.4），路线 A（Crest 预生成 record/mapper）保留为
   替代实现。
7. **Repository 物化兼容（RMC）**：显式处理 `PalOrmRepository<TEntity, TKey, TProvider>`
   的 `new()` 约束及 `TEntity` 承载的租户/审计/并发/数据权限/领域事件语义；允许最小
   内部适配，冻结 P0–P4 运行时行为（D-A11）。
8. **打包与消费**：CodeGenerator/BuildTasks 包、PackageTests 消费者（真实基类实体 +
   materializer + PalORM + AOT）、Native fixture 场景。
9. **契约冻结**：现有 EF/PalORM/SqlSugar/FreeSql 生成产物字节 golden；EF 语义零回归。

### 2.2 保留（冻结，不在本轮重设计）

- P0–P4 运行时基础设施与验收证据：ManagedSession、`PalOrmUnitOfWork`、事务 Lease、
  Repository 执行层、Runtime Persistence、Outbox。允许为 RMC（D-A11）做最小内部适配，
  但不得改变外部契约与既有验收语义。
- Capability、Workflow、Event、HTTP、MCP、JSON Contract 等既有生成链。
- 遗留 `[GenerateRepository]/[GenerateEntity]` 仓储家族及其 DI 注册。
- SqlSugar/FreeSql 映射描述按现状冻结（不迁移为全 emitter；仅迁入 Legacy 包装并加 golden）。
- EF Core 生成契约与字节基线（SG-I09）。

### 2.3 不做

- 不整体重写 Source Generator；不整体重写 PalORM Source Generator；不引入新运行时
  Descriptor 家族。
- 不要求 PalORM 反向依赖 CrestCreates；不改变 PORM-I01。
- 不建设完整 LINQ Provider、关系映射或第二迁移框架。
- fork 修改仅作为独立工作包（crest.4，已获裁定授权），独立分支/提交/审查；不在 Crest
  仓库提交内混入 fork 源码。
- 不改变 P0–P4 已发布运行时契约；新增编译期约束仅限 `CrudExposure` 暴露声明（D-A3）与
  物化契约验证（D-A6），不扩展其他生成语义。

## 3. 目标架构

### 3.1 管线

```
Roslyn Symbol Discovery（EntityModelReader）
    → Canonical Compilation Model（Roslyn-free，可哈希）
    → Validation & Generation Planning（PersistenceModelValidator）
    → Business Emitters           → Persistence Emitters
      DTO / Permission /            EF Core / PalORM /
      Capability / HTTP / MCP /     Legacy（SqlSugar/FreeSql）
      JSON Contract
    → Deterministic Artifacts（编译期诊断 + JIT / Trim / NativeAOT）
```

### 3.2 模型形状（概念冻结，字段在 S-A1 定稿）

```csharp
public sealed record EntityCompilationModel
{
    public required EntityIdentityModel Identity { get; init; }
    public required IReadOnlyList<EntityPropertyModel> Properties { get; init; }
    public required PersistenceMappingModel Persistence { get; init; }
    public required EntityBehaviorModel Behavior { get; init; }
    public required CrudExposureModel Crud { get; init; }
    public required EntityMaterializationModel Materialization { get; init; }
}
```

模型不携带 Roslyn 类型；analyzer（`CrestCreates.CodeGenerator.csproj:17` 源链接机制）与
build task（`CrestCreates.JsonContracts.BuildTasks.Core.csproj:28`）读取同一实现，避免
分析器与构建端两套规则漂移。

### 3.3 属性角色（核心不变量）

| 属性 | 持久化 | 可读取 | CRUD 可写 | 说明 |
| --- | --- | --- | --- | --- |
| `Id` | 是 | 是 | 否 | 身份由 Identity 模型拥有 |
| `TenantId` | 是 | 视契约 | 否 | 租户 gate 强制 |
| `Name` 等业务属性 | 是 | 是 | 由实体行为/暴露声明决定 | 聚合仅经领域行为修改 |
| `ConcurrencyStamp` | 是 | 是 | 仅并发控制 | 不进入业务写入口 |
| `DomainEvents` | 否 | 否 | 否 | 非持久化成员，不入映射/DTO |

规则：可持久化 ≠ 可序列化；可读取 ≠ 可 CRUD 写入（SG-I05）。

#### 3.3.1 系统字段管理权威（R4-01 冻结）

| 字段 | 管理权威 | 领域业务写入 |
| --- | --- | --- |
| `Id` | Entity / Identity Provider | 不允许任意修改 |
| `TenantId` | Tenant Context / Persistence | 按明确契约 |
| `CreationTime` / `CreatorId` | Persistence Audit | 不允许 |
| `LastModificationTime` / `LastModifierId` | Persistence Audit | 不直接管理 |
| `ConcurrencyStamp` | Persistence Concurrency | 不自行轮换 |
| `BusinessVersion`（可选，领域自定义） | 领域实体 | 允许 |
| `DomainEvents` | 领域实体 / UoW | 允许产生，不参与持久化 |

规则：一个系统状态字段只有一个管理权威。`ConcurrencyStamp` 是持久化一致性控制字段，
不是业务版本：框架 `PalOrmRepository` 与样本 Store 以旧戳做条件写、成功后轮换并回写；
领域方法不得自轮换（否则条件写 guard 必然失配）。领域若需要自己的版本号，定义独立的
`BusinessVersion`。迁移范围（R4-01）：AssetManagement 的 `SqliteAssetStore` /
`InMemoryAssetStore` 承接轮换职责，应用层 `expectedConcurrencyStamp` 契约不变，
旧快照拒绝语义保持。该权威在 `EntityCompilationModel` 中以字段角色体现，自动 CRUD
不得对上述字段赋值。样本 Store 的条件写必须整体原子（check-and-update 同临界区，
R5-01 已加锁冻结），且仍以持久化戳字符串比较，禁止以实体身份相等充当快照 CAS。

#### 3.3.2 写入结果 × 实体并发戳语义（R5-02 冻结）

条件写的结论不只有「成功/失败」，事务结果同样决定实体状态。两个 Provider 都在条件写
**之前**轮换内存戳（PalORM 先 `RotateConcurrencyStamp` 再构造 guarded update；EF 固定
`OriginalValue` 旧戳后旋转当前值），因此除成功提交外，实体一律视为不可信：

| 写入结果 | 持久化状态 | 实体并发戳 | 实体可否复用 |
| --- | --- | --- | --- |
| 提交成功 | 新戳已写入 | = 持久化新戳 | 可，同帧后续写可继续使用 |
| 条件写明确失败（`CrestConcurrencyException`） | 不变 | 已轮换 ≠ 持久化戳 | 否：同实体重试仍失败，必须重读 |
| 事务明确回滚（KnownRollback / UoW abandon） | 不变 | 已轮换 | 否：丢弃并重读 |
| 提交结果未知（Commit Unknown） | 未知 | 已轮换 | 否：以重读结果为准 |

证据：`PalOrmRepository.UpdateAsync`（轮换→条件写→0 行抛 `CrestConcurrencyException`）、
`EfCoreRepositoryBase.UpdateAsync`（`OriginalValue` 钉住旧戳，`DbUpdateConcurrencyException`
映射同一异常）；Commit Unknown 的 UoW 侧证据见 `UnitOfWorkKernelStateTests` 与
`EfCoreTransactionWrapperTests`。回归用例：PalORM 键集（失败后同实体重试仍失败 + 重读恢复；
UoW abandon 后 DB 不变、实体不可复用、重读恢复）与 EF 键集（InMemory 重试、SQLite abandon）。

### 3.4 产物所有权（唯一责任方）

| 产物 | 责任方 | 备注 |
| --- | --- | --- |
| 实体 DTO/权限/对象映射/扩展 | `EntitySourceGenerator`（业务发射器） | 与 provider 无关 |
| EF 仓储接口/实现 | `EfCorePersistenceEmitter` | 现有形状与字节 golden 不变 |
| PalORM 仓储/映射描述 | `PalOrmPersistenceEmitter` | 迁移自 EntitySourceGenerator |
| PalORM 外部映射声明（路线 B，Crest→fork） | `PalOrmMappingDeclarationEmitter`（预生成） | 普通源/AdditionalFiles 传输；不依赖同轮 SG-to-SG |
| PalORM 持久化 record + mapper（路线 A，仅 Gate 裁定后） | `PalOrmPersistenceEmitter`（预生成传输） | internal 细节，不暴露业务写入口 |
| 遗留 `[GenerateRepository]/[GenerateEntity]` 接口与注册 | `RepositorySourceGenerator` | 冻结 |
| SqlSugar/FreeSql 映射描述 | `LegacyMappingEmitter` | 原样冻结 |

`ArtifactOwnershipTests`：同一产物名只允许出现在一个发射器；新增产物必须先在所有权表登记。

### 3.5 Provider emitter 边界

```csharp
internal interface IPersistenceEmitter
{
    string ProviderId { get; }
    ValidationResult Validate(EntityCompilationModel model);
    GeneratedArtifact[] Emit(EntityCompilationModel model);
}

internal interface ICrudProviderEmitter
{
    string ProviderId { get; }
    ValidationResult Validate(CrudGenerationModel model);
    CrudServiceEmission EmitServiceImplementation(CrudGenerationModel model);
    CrudQueryAdapterEmission EmitTypedQueryAdapter(CrudGenerationModel model);
}
```

业务语义在模型与 neutral emitter；provider 只实现查询执行与事务帧注入。EF 与 PalORM 用
同一场景模型跑一致性套件，断言相同 wire 结果与拒绝语义（已登记的 nullable 三值差除外）。

### 3.6 领域实体物化与传输（D-A6，修订：路线 B 优先）

- 契约：`[EntityMaterializer]`（Domain.Shared，非 ORM 专属）标注静态工厂；模型按参数名
  对齐持久化属性；缺失/多余/类型不符/歧义重载 → 编译期诊断。既有
  `Asset.Rehydrate`（`samples/AssetManagement/src/.../Entities/Asset.cs:43`）即符合形状，
  无需改域代码。
- **路线 B（优先目标架构，fork crest.4）**：
  - fork 在既有 `TableModel → Emitter` 架构上增加通用能力（非 Crest 特判）：

    ```
    Attribute-based Mapping ───┐
                                ├→ TableModel → Materialization Strategy → Existing Emitters
    External Mapping Declaration ┘
    ```

    External Mapping Declaration 输入（普通源/AdditionalFiles）、显式属性选择、
    继承/约定主键、Materialization Strategy（P4a 仅 ObjectInitializer 与 StaticFactory；
    Constructor 不在本轮范围）；Analyzer 与新映射模型统一验证；Command/RowFactory/Registry
    emitter 复用并验证显式列。
  - Crest 把 `EntityCompilationModel` 转成 PalORM 可识别的映射声明，经普通源文件或
    AdditionalFiles 传输；PalORM SG 作为常规编译输入消费，无中间 Record、无运行时
    Mapper，不依赖同轮 SG-to-SG。PalORM 保持对 CrestCreates 零依赖。
  - 真实 `Asset` 直接作为 `TEntity`：Rehydrate 物化，私有 setter 不被触碰，DomainEvents
    仍归属领域实体；Repository 泛型边界由 D-A11 处理。
- **路线 A（替代实现，仅当 S-A0.1 Spike 证明 B 不可行且经 Gate 裁定）**：
  - 预生成 BuildTask 从模型写出 `{Entity}.PalOrmPersistence.g.cs`（internal record +
    双向 mapper）到 `obj/`，编译前以 `<Compile Include>` 加入（与既有 CRUD/JSON 预生成
    同机制，`CrestCreates.Crud.Build.Common.targets:161`）。
  - 选 A 必须额外证明：Persistence Record 不泄漏公共契约；查询适配、状态回写（审计戳/
    并发戳）与双实体转换成本可接受；Record 承载与领域实体等价的持久化语义（租户/软删/
    并发戳/创建者/组织标记），领域事件归属与分派不得由 Record 冒充。
- 两路线共同约束：域聚合 `CrudExposure.None`；物化实现是内部持久化细节，不生成对外
  业务写入接口；应用级验收与测试不变。

### 3.7 Repository 物化兼容（D-A11）

- 事实：`src/Persistence/CrestCreates.Data.PalORM/Repositories/PalOrmRepository.cs:41`
  与 Guid 便捷形态 `:933` 均要求 `where TEntity : class, IEntity<TKey>, new()`；真实
  `Asset` 为私有构造，不能直接作为泛型实参。租户/软删/并发戳/创建者/组织标记与
  `TrackDomainEvents`（`:924-928`）全部绑定在 `TEntity` 上。
- 验收（RMC）：
  1. `new()` 约束及全部调用链显式检查（仓储构造、DI 注册、CRUD/Store 适配）。
  2. 允许最小内部适配（如物化委托 seam），但 Tenant、Audit、Concurrency、DataPermission、
     DomainEvents、UoW、Outbox 语义不得回归；受修改影响的 P0–P4 回归必须重新执行，不能
     直接复用旧通过记录。
  3. 领域实体路径与 CRUD 实体路径分别验证：私有构造聚合经物化工厂创建；领域事件仍由
     领域实体携带并进入 UoW 跟踪；审计/并发戳回写不回退。
  4. 适配方案在 S-A0.1 Spike 给出可构建证据，S-A6 正式实施；不得用降级开关绕过。

### 3.8 不变量落点

| 不变量 | 落点 |
| --- | --- |
| SG-I01 一个事实一个权威来源 | 模型读取器 + 验证器（S-A1/S-A2），架构扫描测试防回流 |
| SG-I02 一个产物一个责任方 | 所有权表 + `ArtifactOwnershipTests`（S-A3） |
| SG-I03 域实体不依赖具体 ORM | `[EntityMaterializer]` 在 Domain.Shared；PalORM 仅消费（S-A6） |
| SG-I04 映射不改变领域封装 | Rehydrate 物化，私有 setter 不被生成物触碰（S-A6） |
| SG-I05 可持久化 ≠ CRUD 可写 | 角色分类 + `CrudExposure`（S-A1/S-A4） |
| SG-I06 Provider 差异不改业务正确性 | 双 provider 一致性套件（S-A5） |
| SG-I07 不依赖同轮 SG-to-SG | 普通源/AdditionalFiles 传输或 fork 直读（S-A6） |
| SG-I08 无反射/动态回退 | 既有边界测试 + fail-closed 诊断（S-A2/S-A4） |
| SG-I09 EF 契约不回归 | 字节 golden + 显式基线更新纪律（S-A0/S-A3/S-A5） |
| SG-I10 Repository 物化兼容 | `new()` 约束与 `TEntity` 语义显式验收；最小适配不改运行时契约（S-A0.1/S-A6） |

## 4. 裁定记录

- **D-A1 单一编译期模型**：新增源链接共享目录 `src/Tooling/CrestCreates.CompilationModel/`
  （Roslyn-free 模型与验证规则）+ CodeGenerator 内的 `EntityModelReader`（Roslyn）。
  `CrudGenerationModelBuilder` 与持久化 emitter 均消费模型；禁止第三处解析注解。
- **D-A2 属性角色与默认安全**：角色分类是模型一等字段；`CreateExcludedFields`/
  `UpdateExcludedFields`/`ReadExcludedFields`/`NonWireMembers` 集中到模型规则。
- **D-A3 CRUD 暴露声明（已批准，冻结为框架语义）**：
  - 枚举仅 `None = 0`、`Full = 1`，默认 `None`；不发布 `ReadOnly` 预留值。
  - 双重显式授权：`[Entity(CrudExposure = Full)]` 表达语义资格，
    `[GenerateCrudService(typeof(T))]` 表达生成请求；缺一不生成 CRUD 服务/端点。
  - 语义边界：

    | 功能 | None | Full |
    | --- | --- | --- |
    | 实体持久化 | 支持 | 支持 |
    | Repository 生成 | 独立裁定 | 独立裁定 |
    | 领域实体物化 | 支持 | 支持 |
    | 显式领域 Capability | 支持 | 支持 |
    | 显式业务查询 | 支持 | 支持 |
    | 通用 CRUD 查询/写入 | 禁止 | 允许 |
    | 自动 CRUD Capability | 禁止 | 允许 |
    | 自动 CRUD HTTP/MCP | 禁止 | 按各自暴露策略 |
    | 绕过授权与领域约束 | 禁止 | 禁止 |

  - `None + [GenerateCrudService]`、`Full` 形状不满足、非法枚举值、聚合生成通用写入口
    均编译期 fail-closed。
  - 兼容：不保留默认 `Full`；旧 CRUD 夹具显式 `Full`（既有产物字节不变）；原未授权实体
    变为 `None` 导致 CRUD 产物消失属预期安全语义变化，不计生成器回归。
  - 测试：跨 EF/PalORM 的 fail-closed 负控 + 生成产物暴露边界；`None` 下意外注册
    CRUD Capability 由架构测试拒绝。
- **D-A4 产物所有权**：按 §3.4 表收敛；SqlSugar/FreeSql 仅迁入 Legacy 包装并加 golden，
  不扩展语义。
- **D-A5 CRUD provider 收敛**：`CrudServiceImplementationEmitter`
  （`CrudServiceImplementationEmitter.cs:135/:208` 分支）与 `CrudTypedQueryAdapterEmitter`
  （`:31` 分支）拆为 neutral 骨架 + provider emitter；wire/DTO/权限/能力产物不变。
- **D-A6 物化传输（修订裁定：路线 B 优先）**：优先验证 PalORM 原生直映（fork crest.4：
  通用 External Mapping Declaration、显式属性选择、继承/约定主键、Static Factory
  Materialization）；路线 A（Crest 预生成 record/mapper）保留为可验证替代。A/B 最小
  Spike 前移至 S-A0.1，Gate G4a-0 裁定先于 Canonical Model 定稿；裁定证据覆盖构建、
  NuGet、多程序集、NativeAOT 与运行时组合。若选 A，须满足 §3.6 的附加证明条件。
  fork 工作包独立提交/审查；PalORM 不反向依赖 CrestCreates。
- **D-A7 契约冻结**：以 master `9faf6f03` 产物为基线；任何字节差异必须逐项评审批准并在
  证据 README 记录；禁止「顺手升级」生成风格。区分预期安全语义变化与生成器回归：显式
  `Full` 的旧夹具产物字节必须不变；原未授权实体转 `None` 后的 CRUD 产物消失属预期行为。
- **D-A8 诊断**：新增暴露边界与物化契约诊断（编号在实施时登记 `AnalyzerReleases.Unshipped.md`），
  全部 fail-closed；未知 provider 沿用 CCCRUD009，不静默回落 EF。
- **D-A9 包与 AOT**：CodeGenerator/BuildTasks 包升级；PackageTests 覆盖 NuGet 消费者 +
  多程序集 + AOT；Native fixture 增真实基类实体场景；路线 B 同时验证 crest.4 包身份。
- **D-A10 P5 锁定**：G4a 全绿前 P5 不实施；P5 计划在本 PR 同步修订。
- **D-A11 Repository 物化兼容（RMC）**：`PalOrmRepository` 的 `new()` 约束与 `TEntity`
  语义边界为独立验收项；允许最小内部适配，冻结 Tenant/Audit/Concurrency/DataPermission/
  DomainEvents/UoW/Outbox 语义；S-A0.1 出可构建证据，S-A6 正式实施。

## 5. 实施步骤（TDD，按序）

- **S-A0 基线冻结与 RED 证据**：捕获 master 现有全部生成产物 golden（EF/PalORM CRUD、
  PalORM 映射描述、EF/SqlSugar/FreeSql 仓储与映射）；新增真实 `Entity<TId>` 基类实体
  PalORM 夹具，复现当前构建失败（PALORM001/不可映射属性）并归档 RED 证据。不改生产代码。
- **S-A0.1 A/B 传输与 RMC 最小 Spike（Gate 前置）**：在真实 `Entity<TId>` 聚合（`Asset`）
  上并行验证两条最小路径；Spike 代码只进实验分支，不进入正式实现：
  - B：fork 实验分支提供 External Mapping Declaration + 显式属性选择 + 继承/约定主键 +
    Static Factory 物化；Crest 以普通源/AdditionalFiles 传输声明；完成映射、Rehydrate
    物化（不重放历史 DomainEvents；新事件由真实实体进入 UoW）与 RMC 最小适配
    （`new()` 约束）。
  - A：预生成 record/mapper + `<Compile Include>`；记录转换边界、查询适配、审计/并发戳
    回写与双实体成本。
  - 两侧均需真实构建、设计时构建、增量构建、多程序集、NativeAOT 与运行时组合证据；
    产出取舍矩阵与 Gate 报告。
  - **S-A0.1 收尾（R4-01，2026-12-08）**：并发戳所有权冻结为持久化独占（§3.3.1），
    `Asset` 领域方法移除自轮换；`SqliteAssetStore`/`InMemoryAssetStore` 承接轮换并保持
    应用级 expected-stamp 契约；Crest 证据夹具以「Load → 领域行为 → Repository.Update →
    UoW 提交」无补偿路径正向证明，同时保留旧快照拒绝、租户/数据权限与提交后事件证据。
- **Gate G4a-0 路线裁定（2026-12-08 PASS，路线 B 冻结）**：依据 S-A0.1 证据确认路线 B
  （默认优先）或路线 A（替代）；裁定后冻结 Canonical Model 字段与 Repository 适配面。
  未过 Gate 不进入 S-A1。第五轮复审（PR #209 @ `aa8fd379`，fork PR #2 @ `02249f09`）
  裁定 **`G4a-0 PASS` / `ROUTE_B_FROZEN` / `APPROVED_TO_PROCEED_S-A1`**：R4-01 并发戳
  所有权闭合（§3.3.1），D-A3/D-A6/D-A11 冻结，S-A0 与 S-A0.1 结束，不再开启 Spike
  审查轮次；结转义务见 §5.2。
- **S-A1 模型与读取器（Gate 后冻结字段）**：落地 `EntityCompilationModel` +
  `EntityModelReader` + `PersistenceModelValidator`；`CrudGenerationModelBuilder`/
  `EntitySourceGenerator` 改为消费；输出零差异（golden 全绿）。测试：继承身份、角色分类、
  DomainEvents 排除、冲突诊断（重复 `[Key]`、`[Entity(TableName)]` 与 `[Table]` 冲突）。
  - **S-A1 完成（2026-12-08）**：模型/读取器/验证器落地并接入两个消费方；`IEntity<TId>` 改为
    元数据名识别（显示字符串对泛型定义带类型参数，旧比较永不命中）；ESGen 身份与 PalORM 映射
    描述改由模型驱动；重复解析删除（S-A2 的「迁移验证器/映射枚举、删除重复解析」随之完成，
    S-A2 剩余架构扫描测试）。新增 `EntityCompilationModelTests` 6 例；CodeGenerator 全量
    519/519（含 CRUD golden 零差异）。
- **S-A2 单一验证权威**：迁移 `ValidatePalOrmContract` 与映射描述属性枚举；删除重复解析；
  CCCRUD009 行为不变；新增源文件架构扫描测试（持久化注解/属性解析只允许出现在读取器与
  验证器）。
  - **S-A2 完成（2026-12-08）**：最后一处重复 PalORM 解析 `RepositoryGeneratorDiagnostics`
    （CCCREPO003–005）迁移到 `EntityModelReader`，诊断代码/消息与 public getter+setter、
    直接 `[Table]` 存在性、tenant 短名接口检查谓词逐字保持；`EntityPalOrmModel` 新增
    `HasDirectTableAnnotation` 承载「实体直接携带 `[Table]`」事实。新增
    `PersistenceModelAuthorityArchitectureTests`（Boundary）：`src/Tooling` 源文件扫描中
    `"PalORM"`/`FindPalOrmAttribute`/`IsPalOrmAttribute`/属性短名字面量只允许出现在
    `EntityModelReader.cs`（注释行豁免），并附防真空控制（扫描集必含六个持久化宿主、
    读取器确含被禁 token）、双宿主共享源链接断言与模型 Roslyn-free 断言。验证：Boundary 新类
    4/4；`Issue130ProviderDiagnostics` 11/11；CodeGenerator 全量 519/519 零差异。
  - **S-A1/S-A2 复审裁定（2026-12-08，PR #209 @ `7867096a`）**：
    `APPROVED_WITH_NON_BLOCKING_GAPS` / `APPROVED_TO_PROCEED_S-A3`；S-A1/S-A2 关闭，无需额外
    S-A2 审查轮次；断言权限收敛为「注解事实解析权威收敛」，持久化决策/物化角色待 S-A6。
    非阻断项处置：A2-01（P2，`PalOrmMapped` 角色与三消费者谓词不等价）保留现状、S-A6 引入
    物化策略时收敛；A2-02（P2）守卫补 `PalORM.TableAttribute`/`KeyAttribute`/`ColumnAttribute`/
    `NotMappedAttribute` 全限定元数据名（裸 `PalORM.` 会误伤
    `using CrestCreates.Data.PalORM.Query;` 等生成代码字符串，不采用）；A2-03（P2）扫描器抽为
    纯函数 `PersistenceModelAuthorityScanner.FindViolations`，新增正控（全限定查找/显示名比较/
    `typeof` 符号引用）与负控（注释、provider 选择、合法生成代码字符串、读取器豁免）夹具；
    A2-04（P2）新增 `EntityModelReaderBoundaryTests` 7 例锁定直接/继承 `[Table]` 存在性、名称
    不可用、派生隐藏 Key 去重、可写 DomainEvents 排除、init-only Key、可空与泛型可空 TenantId
    的 CCCREPO/CCCRUD 冻结消息；`IsNullableProperty` 恢复重构前谓词（去掉额外的
    `IsReferenceType` 门槛，泛型可空类型参数回到「可空」判定，与旧 RepoGen/validator 逐点等价）。
    **有意语义变化**（唯一）：可写 `DomainEvents` 即使标注 `[Key]` 也不再计入映射列。
    S-A3 起点 commit 为该窄补充的提交。验证（2026-12-08 串行）：CodeGenerator 全量
    526/526（519 基线 + 7 新例，golden 零差异）；BuildTasks 162/162；Boundary 新增类
    10/10、全量 330/333（3 例为既有 `CREST_RUNTIME_PG_CONNECTION` 环境门控失败）。
- **S-A3 产物所有权与持久化 emitter**：拆出 `EfCorePersistenceEmitter`/
  `PalOrmPersistenceEmitter`/`LegacyMappingEmitter`；所有权表 + `ArtifactOwnershipTests`；
  所有既有产物字节不变。
  - **S-A3 完成（2026-12-08）**：`EntityGenerator/Persistence/` 新增三个持久化 emitter——
    `EfCorePersistenceEmitter`（`EfCore{Entity}Repository.g.cs`、`{Entity}Mapping.g.cs`）、
    `PalOrmPersistenceEmitter`（`{Entity}PalOrmRepository.g.cs`、`{Entity}PalOrmMapping.g.cs`）、
    `LegacyMappingEmitter`（`{Entity}SugarMapping.g.cs`、`SqlSugar{Entity}Repository.g.cs`、
    `{Entity}FreeSqlMapping.g.cs`、`FreeSql{Entity}Repository.g.cs`；legacy 仓储文本按现状保留，
    运行时仍由 provider 诊断前置拦截）。共享基座：`EntityEmissionFacts`（审计/身份/[Entity] 命名
    参数/属性枚举，原宿主私有谓词逐字搬移）、`PersistenceEmissionHelpers`（属性/审计/索引映射
    片段）、`GeneratedArtifact`（hint + source）。`EntitySourceGenerator` 只保留 provider 诊断、
    dispatcher 与 `AddArtifacts` 落盘（−718/+23 行），不再拼装持久化文本。所有权契约
    `PersistenceArtifactOwnershipTable` 冻结 provider → owner → hint 模式；`ArtifactOwnershipTests`
    5 例：每 provider 唯一 owner 与唯一 hint 集、发射 hint 与表逐项一致、同一实体的全部 provider
    产物无重复 hint、宿主产物（RepositoryBase/接口/DTO）不被 emitter 认领、无直接 `[Table]` 时
    PalORM 映射静默。字节保持：8 个搬移块的字符串字面量序列与原方法逐一比对
    `ALL-IDENTICAL`（EF repo 143、EF mapping 36、SqlSugar repo 128、FreeSql repo 131、
    PalORM repo 28、PalORM mapping 19、Sugar mapping 42、FreeSql mapping 36）；新增 Persistence
    文件不命中 S-A2 架构守卫的禁用 token。验证（2026-12-08 串行）：生成器主线路由与 provider
    基线 28/28；CodeGenerator 全量 531/531（526 基线 + 5 新例）；BuildTasks 162/162；Boundary
    全量 330/333（3 例为既有 `CREST_RUNTIME_PG_CONNECTION` 环境门控失败，与 S-A2 同口径）。
- **S-A4 CRUD 暴露边界（D-A3 冻结）**：`CrudExposure` 仅 `None`/`Full`，默认 `None`；
  双重显式授权（`Full` + `[GenerateCrudService]`）；`None` 只关闭自动 CRUD 表面，不阻止
  持久化、物化、Repository 与显式 Capability/业务查询；Full 形状校验；夹具显式 Full。
  负控：未声明默认 None、`None + GenerateCrudService`、`Full` 形状不满足、`Full` 未声明
  服务不生成、非法枚举值、聚合写入口、`None` 下意外注册 CRUD Capability（架构测试）——
  全部 fail-closed；EF/PalORM 产物按 D-A7 口径核对。
  - **S-A4 完成（2026-12-09）**：框架层新增 `CrudExposure`（`None = 0` / `Full = 1`，默认
    `None`）与 `[Entity].CrudExposure`，`None` 只关闭自动 CRUD 表面，不阻止持久化、物化、
    Repository 与显式 Capability/业务查询。Roslyn-free 模型扩展：`EntityCompilationModel.
    IsAggregateRoot`、`EntityCrestAttributeModel.{CrudExposure, CrudExposureIsValid,
    CrudExposureInvalidDetail}`、`CrudExposureModel`；`EntityModelReader` 仍是唯一读取权威
    （`ReadCrudExposure` 校验枚举类型与 0/1 值并保留非法值明细；`IsAggregateRoot` 识别
    `IAggregateRoot` 接口与 `CrestCreates.Domain.Entities` 下的 `AggregateRoot`/
    `AuditedAggregateRoot`/`FullyAuditedAggregateRoot` 基链）。`CrudGenerationModelBuilder`
    在实体读取之后、身份/形状/provider 校验之前设三门：非法暴露值 → 011（消息含实际值
    与仅支持 None/Full 的声明），非 `Full` → 010（消息指引双重授权
    `[Entity(CrudExposure = Full)]` + `[GenerateCrudService]`），聚合根 + `Full` → 012；
    三者均 `return null`、不产生任何产物。诊断全链路登记：`CrudDiagnosticIds`、
    `CrudServiceDiagnosticCodes`、`CrudServiceDiagnostics`（Error，CrudService 类目）、
    `CrudServiceSourceGenerator.MapDescriptor`、`AnalyzerReleases.Unshipped.md`。provider 一致性
    检查保持严格（不放松为 explicit-only）：既有「默认 OrmProvider=EfCore 与 PalOrm 项目矛盾
    必须 CCCRUD009」单测不动，PalOrm 夹具显式 `OrmProvider = "PalOrm"`，EF 默认测试使用
    无 pin 变体。夹具：4 个真实 fixture 显式 Full（AotFixture `Widget`/`Gadget`；PalOrmFixture
    `PalItem`/`PalTag`）、14 个测试声明源补双重授权；MSBuild 探针实体补审计成员
    （`GenerateAuditing` 保持默认，`GenerateRepository=false, GeneratePermissions=false`）；
    外部二进制消费者探针的 `lib/` 增补 `Microsoft.EntityFrameworkCore*`（`[Entity]` 映射产物
    的编译闭包）。新增 `CrudExposureBoundaryTests` 9 例：EF/PalOrm 双 provider 正控、未声明
    默认 None、显式 None、非法枚举值 `(CrudExposure)7`、聚合根 `AggregateRoot<Guid>` + Full、
    Full 形状不满足（私有无参构造 → 004）、Full 无服务声明零产物、None 不阻 Repository/映射
    生成且产物名不含 Crud。验证（2026-12-09 串行）：受影响定向 92/92（含 9 新例）；
    CodeGenerator 全量 540/540（非 MSBuild 491 + MSBuild 49；既有 golden 与 EF 字节基线零
    差异）；BuildTasks 162/162；Boundary 330/333（3 例既有 `CREST_RUNTIME_PG_CONNECTION`
    环境门控，与 S-A2/S-A3 同口径）；PackageTests `CrudPalOrmConsumerContractTests` 5/5。
- **S-A5 CRUD provider emitter 收敛**：neutral 骨架 + EfCore/PalOrm emitter；一致性套件
  （同场景双 provider 相同 wire 结果/拒绝语义）；golden 不变。
  - **S-A5 完成（2026-12-09）**：neutral 骨架与 provider emitter 落地。`CrudQueryPlan`
    （neutral）：算子家族矩阵（String→Equality/StringMatch/In；Bool→Equality；
    Guid/Enum→Equality/In；Int32/Int64/Decimal/Double/DateTime→Equality/Comparison/In；
    其余 kind fail-closed 抛错）、filter/sort case 收集（声明序、去重、Unsupported 过滤）、
    稳定默认排序（`CreationTime` desc + `Id` desc；无 `CreationTime` 仅 `Id` desc）、
    `FilterValueReader` 标量/同型数组 reader 单源、拒绝 case 框架与消息单源
    （`Crest.Crud.InvalidFilterField`/`UnsupportedFilterOperator`/`InvalidSortField`）。
    Typed adapter 拆为 `EfCoreTypedQueryAdapterEmitter`（静态 switch → `IQueryable` 表达式；
    decimal 经 `Equals`/`CompareTo` 规避 AOT 操作符解析；nullable null 分支）与
    `PalOrmTypedQueryAdapterEmitter`（值优先 seam `WhereValue/WhereValues/WhereNull`、
    nullable 非 string selector 显式 cast、`#pragma warning disable/restore CS8629`）；
    `CrudTypedQueryAdapterEmitter` 仅保留 provider 调度。Service implementation 拆为
    neutral 骨架 + `CrudServiceQueryPath` 抽象：`EfCoreServiceQueryPath`
    （`Repository.GetQueryable()` + `ApplyDataPermissionFilterAsync` + `.Execute(query, input)`）、
    `PalOrmServiceQueryPath`（`CreateTypedQuery()` fail-closed seam（`IPalOrmQuerySource<T>`）+
    `.ExecuteAsync(query, input, cancellationToken)` + 读方法 `[UnitOfWorkMo]`）；写路径、审计
    stamp、数据所有权、权限与扩展钩子全部单源，`ConfigureListQueryAsync` 按 provider 查询媒介
    参数化（`IQueryable<T>` / `IPalOrmTypedQuery<T>`）。一致性套件
    `CrudQueryProviderConsistencyTests` 4 例：同一场景双声明（EF 无 pin；PalOrm
    `[PalORM.Table/Key/Column]` + `OrmProvider = "PalOrm"`；同一字段集含 Unsupported `byte[]`、
    tenant 与 concurrency stamp）——(1) 两 provider 构建同一查询计划（Queryable/Filterable/
    Sortable 顺序、Kind/IsNullable/EnumTypeDisplay、CreationTime/ConcurrencyStamp/TenantId
    事实相等）；(2) adapter 同字段同算子矩阵顺序（逐字段提取 `case FilterOperator.X:` 序列
    比较；Unsupported 双方无 case；reader/数组 reader 文本双方存在）；(3) 同码同文拒绝
    （5 条精确消息、3 个码、`throw new QueryPlanException(`、无 `QueryExecutor` 回退）；
    (4) 排序/分页/投影/写语义共享（默认排序、Skip/Take、`PagedResultDto`、`ToTarget`、
    service 侧写/审计/所有权/`CrestPreconditionRequiredException`/`expectedStamp!`/扩展钩子；
    EF `.Execute` vs PalORM `.ExecuteAsync`；PalORM service 无 `Repository.GetQueryable()`
    与二次数据权限过滤）。字节保持：预/后捕获两 provider 全产物（52 文件：per-model
    artifacts + bundle + assembly activation）`diff -r` 零差异；EF golden 基线未改动
    （`CREST_UPDATE_CRUD_GOLDEN` 未触发）。验证（2026-12-09 串行）：一致性套件 4/4；
    CodeGenerator 544/544（非 MSBuild 495 + MSBuild 49）；BuildTasks 162/162；Boundary
    330/333（3 例既有 `CREST_RUNTIME_PG_CONNECTION` 环境门控，与 S-A2/S-A3/S-A4 同口径）；
    PackageTests `CrudPalOrmConsumerContractTests` 5/5。
- **S-A6 领域实体物化（按 Gate 裁定实施）**：`[EntityMaterializer]` 契约与校验；路线 B：
  fork crest.4 正式包 + Crest 声明发射 + RMC 适配；路线 A：预生成 record/mapper + RMC
  适配。真实基类实体夹具转绿：映射成功、Rehydrate 物化、DomainEvents 不入库且仍归属
  实体、私有 setter 不被触碰、聚合 CRUD 暴露为 None、审计/并发/租户语义不回退。
  - **S-A6 完成（2026-12-09，PR #209，`156c645c`/`3446cf77`/`a1856ad2`）**：冻结 crest.4
    正式包（Core/PostgreSql/SourceGen `7.1.0-crest.4`，vendored 于 `third_party/palorm-feed/`
    并附 SHA256；fork `OrchesAdam/PalORM` @ `9b34c4bb`），移除
    `CrestCreatesPalOrmVersionOverride`、lock 文件重定向与全部 `#if PALORM_RMC`。声明管线
    （路线 B，无同轮 SG-to-SG）：`@(CrestPalOrmMapping)` → CRUD 预编译 → 元数据符号解析
    （真实实体，internal setter 不可达）→ CCCREPO006 fail-closed（未知/重复/非法 JSON、
    factory 参数数/CLR 类型双射、`ISoftDelete` 拒绝）→ schemaVersion-1 声明 JSON 作为
    AdditionalFile → crest.4 源生成器同轮 CoreCompile 生成 RowFactory/Migration；无映射项
    的工程发射确定性空声明（`{"schemaVersion":1,"entities":[]}`，crest.4 解析器接受）。
    真实聚合证据 `P4aMaterialization`（S-A6 时在 solution 外；R4-05 已迁入
    `tests/Persistence/CrestCreates.PalORM.Materialization.Tests` 并接入 solution/CI）8/8：
    17 列 snake_case、key `Id`、
    factory `Rehydrate`、tenantAware、无 `DomainEvents`；`CrudExposure.None` → 输出清单
    `Entries: []`；PG（`cc-197-pg`）运行时断言 schema 校验、私有 setter 不受触碰的往返
    物化、DomainEvents 归属聚合/提交后发布/从不入库、戳轮换与陈旧写拒绝、审计与租户 gate
    无回归。负控 `PalOrmExternalMappingPrecompileTests` 7/7（CCCREPO006 为 build-task 专属
    诊断，按设计不入 `AnalyzerReleases.Unshipped.md`）。串行回归全绿：CodeGenerator
    551/551（18.6 min）、BuildTasks 162/162、PackageTests 34/34、OrmProviders 532/532、
    IntegrationTests `~PalOrm` 70/70（`cc-197-pg`）。证据归档
    `logs/issue-197-p4a/sa6/phase2/`（gitignored）。
- **S-A7 打包与 AOT/多程序集**：PackageTests 消费者（真实基类实体 + materializer +
  PalORM + AOT）；路线 B 同时验证 crest.4 包身份与 feed 消费；Native fixture 实跑；
  产物断言沿用 P4 复合信号。
  - **S-A7 完成（2026-12-09）**：`PersistenceCompositionTests` 两例。测试 A
    `Package_consumer_pulls_crest4_from_the_local_feed_and_emits_the_mapping_declaration`：
    Package 运输消费者仅经 `third_party/palorm-feed` 还原 crest.4 三包（隔离
    globalPackagesFolder），`project.assets.json` 断言三包 `{id}/{version}` 同版本且
    packageFolders 指向隔离缓存（包身份 + feed 消费证明）；`@(CrestPalOrmMapping)` →
    声明 JSON 全字段（type/table/key=`Id`/factory=`Rehydrate`/tenantAware/
    softDelete=false/snake_case 列集）且文本不含 `DomainEvents`；`EmitCompilerGeneratedFiles`
    产物含表名与 `Rehydrate`；`CrestCreates.Crud.inputs.json` 的 `palOrmMappings` 含
    `FeedConsumer.FeedMappedItem -> p4a_sa7_feed_items`。测试 B
    `Native_consumer_materializes_the_real_base_entity_and_keeps_the_p4_native_signal`：
    真实基类实体（`MustHaveTenantOrganizationEntity<Guid>` + 11 参 `Rehydrate`，私有 ctor）
    经外部映射走完 AOT 发布（`PublishAotAsync`，消费者工程自身 `PublishAot=true`；全局
    `-p:PublishAot=true` 会流入所有仓库工程引用，令 netstandard2.0 分析器工程
    NETSDK1207）；产物断言沿用 P4 复合信号（ELF magic、无入口 `runtimeconfig.json`、
    无入口托管 DLL、无 `libcoreclr/libhostfxr/libhostpolicy`）；原生运行断言
    `table/columns/materialize/ddl:PASS` + 总 sentinel
    `CRESTCREATES_PALORM_EXTERNAL_MAPPING_NATIVE_OK`（工厂经 `DbDataReader` 逐列物化、
    `CreateTableSqlByDialect` PostgreSQL DDL 就位）。**AOT 弃包缺陷（已修复，诊断为
    计划偏差）**：.NET 11 SDK `ResolvePackageAssets` 对 `PackageReference
    PrivateAssets="all"` 的库输出 `CopyToPublishDirectory=false`，publish 双通道均剔除 →
    ILC 输入缺 `PalORM.Core` → 模块初始化器静态判定必抛
    `Failed to load assembly 'PalORM.Core'`（运行期 FileNotFoundException）。基建原先对
    spec 全部包引用硬编码 `PrivateAssets="all"`；新增 `ConsumerSpec.RuntimePackageReferences`
    通道（运行时包不带私有），测试 A/B 的 PalORM Core/PostgreSql 迁入该通道，SourceGen 与
    JsonContracts.Build 保持私有（构建时）。Native fixture 实跑：`NativeAotGate` 2/2
    （crest.4，含负控）。验证（2026-12-09 串行）：PackageTests 全量 36/36（4m38s）。
    诊断与证据归档 `logs/issue-197-p4a/sa7/`（gitignored）。
- **S-A8 文档与偏差**：`OrmProviderSupportMatrix.md` 增补编译期模型/暴露边界/物化契约；
  路线 B 落地时同步路线设计 §3.5/§5 的映射发现机制；计划偏差记录；Issue #197 roadmap
  建议（P4a 插入，由维护者同步 Issue）。
  - **S-A8 完成（2026-12-09）**：`OrmProviderSupportMatrix.md` 新增 §7（映射发现/暴露边界/
    物化契约/包与 AOT 消费边界，含 `PrivateAssets="all"` 运行时包在 .NET 11 下被
    publish/ILC 剔除的消费者打包注意事项）；路线设计 §3.5 映射与编译顺序两条落地修订、
    §3.5 验收入口同步、§5 I07 落点补外部映射声明管线与原生复合信号证据。
  - **计划偏差记录（S-A4–S-A7）**：
    - 映射发现：原 §3.5 预设「Crest SG 生成 `[Table]/[Key]` 声明」，路线 B 冻结后落地为
      外部映射声明 JSON（`@(CrestPalOrmMapping)` → `CCCREPO006` → crest.4 SG）；已同步
      §3.5。
    - 诊断登记：`CCCREPO006` 是 BuildTasks 前置诊断（先于 `CoreCompile`），无 analyzer
      descriptor，按实际形态不登记 `AnalyzerReleases.Unshipped.md`（D-A8「编号在实施时
      登记」仅适用于 analyzer 诊断）。
    - 测试落点：§6 原列 `PersistenceCompositionTests`（S-A6/S-A7）；实际 S-A6 证据落在
      `tests/Issue197/P4aMaterialization`（8/8；R4-05 已迁至
      `tests/Persistence/CrestCreates.PalORM.Materialization.Tests`）与
      `PalOrmExternalMappingPrecompileTests`（7/7 负控），S-A7 落在 PackageTests
      `Composition/PersistenceCompositionTests`。
    - AOT 属性注入口径：全局 `-p:PublishAot=true` 会流入 netstandard2.0 分析器工程
      （NETSDK1207），测试 API 改为消费者工程自身 `PublishAot=true`（`PublishAotAsync`）。
    - 测试基建缺陷（S-A7，已修复）：PackageTests 对 spec 包引用硬编码
      `PrivateAssets="all"`；.NET 11 `ResolvePackageAssets` 对其输出
      `CopyToPublishDirectory=false`，publish/ILC 输入丢 `PalORM.Core` → 原生
      `FileNotFoundException`。新增 `ConsumerSpec.RuntimePackageReferences` 通道，
      运行时 PalORM 包迁入；Build/SourceGen 包保持私有。
  - **Issue #197 roadmap 建议（由维护者同步 Issue）**：在 roadmap 登记 P4a 子项（P4 与 P5
    之间），状态「实施中（PR #209）」；P5 唯一启动门禁为完整 G4a，含 §5.2 结转义务
    （R5-01/R5-02/R4-02/R4-03/R4-05、P0–P4 重跑、环境门控 Boundary 用例）与 S-A9 独立
    审查。
- **S-A9 证据收口与独立审查**：`logs/issue-197-p4a/g4a/README.md` + JSON；G4a 对照表；
  PR 窄提交、`Refs #197`、不自动合并；审查轮次循环。
  - **S-A9 证据收口（2026-12-09）**：`logs/issue-197-p4a/g4a/README.md` +
    `G4aEvidenceLedger.json`（gitignored）落盘：计划 §6 全部 23 项对照（22 PASS / 1 DEFERRED
    至 P5/G5）与 §5.2 结转义务状态（R5-01/R5-02/R4-02/R4-03/R4-05 OPEN、P0–P4 重跑
    PARTIAL、环境门控 3 例 BLOCKED）；阶段证据索引 S-A0–S-A9。收口裁定：
    G4a-0 `PASS/ROUTE_B_FROZEN`、完整 G4a `PENDING_INDEPENDENT_REVIEW`、P5 `BLOCKED`；
    不自我认证。审查轮次循环待独立审查启动。
  - **S-A9 结转义务闭合（2026-12-09）**：§5.2 全部结转项按 §5.2.1 完成记录闭合
    （R5-01/R5-02/R4-02/R4-03/R4-05 完成；受影响套件串行重跑全绿，含 Boundary
    333/333 环境门控 3 例）；`g4a/r4/README.md` 为对应证据索引。完整 G4a 仍
    `PENDING_INDEPENDENT_REVIEW`、P5 仍 `BLOCKED`，裁定权在独立审查。
  - **R6 独立审查修复（2026-12-09）**：R6 裁定 `PENDING_FINAL_FIX`（0 P0/1 P1/3 P2），
    四项发现按 §5.2.2 修复并验证；证据摘要见
    `docs/superpowers/plans/2026-12-09-issue-197-p4a-g4a-evidence-manifest.md`。
    完整 G4a 仍待下一轮窄范围证据审查，P5 仍 `BLOCKED`。
  - **完整 G4a 裁定（2026-12-09，维护者）**：维护者裁定「代码 APPROVED。进入下一步
    开发」——G4a 验收关闭（R6 修复提交 `28d28ae3` 为批准输入），P5 解锁并按 #197
    路线图启动 P5/G5（Golden Business Mainline Closure，AssetManagement 候选主链）。

### 5.1 S-A0.1 执行约束（R2-01–R2-04）

- **R2-01 跨仓库物化兼容**：RMC 覆盖 Crest 与 PalORM 两侧完整泛型调用链；Spike 必须验证
  PalORM DataSession/QueryBuilder/Bulk 的 `new()` 是否为真实运行时依赖、最小必要泛型约束
  调整、StaticFactory 直接物化、主键/审计/并发令牌回写、原有 POCO 兼容、受影响的 P0–P4
  回归重跑。禁止无证据全局移除约束；禁止为兼容 ORM 开放领域实体私有构造或 setter。
- **R2-02 路线硬门禁**：B 全部硬门禁通过才选 B；B 失败且 A 全部硬门禁与附加证明通过才可
  选 A；两者均失败保持 BLOCKED；Spike 失败不构成降级实现的自动授权。Spike 开始前固定
  fork 实验分支与包版本（`crest/p4a-external-mapping-spike`，本地 feed
  `7.1.0-crest.4-spike.1`），范围限于本轮 Asset 读写与 RMC，不提前实施 crest.4 全量能力。
- **R2-03 物化语义**：DomainEvents 不进入持久化映射；Rehydrate 不产生或重放历史领域事件；
  新事件由真实领域实体进入 UoW；持久化/物化/读取/CRUD Create/CRUD Update/系统管理字段
  使用独立角色，不合并为单一 `CanWrite`；`Full` 是开发者的语义承诺，setter 形状只做静态
  可判定校验。
- **R2-04 范围与门禁**：不实现本轮未使用的 Materialization Strategy（P4a 仅
  ObjectInitializer 与 StaticFactory）；路线 B 不引入额外 Persistence Record 或运行时
  Mapper；P5 唯一启动门禁是完整 G4a（G4a-0 仅裁定路线）；受修改影响的 P0–P4 测试必须
  重新执行，不得复用旧通过记录。

### 5.2 Gate G4a-0 裁定与完整 G4a 结转义务（第五轮，2026-12-08）

裁定：`G4a-0 PASS` / `ROUTE_B_FROZEN` / `APPROVED_TO_PROCEED_S-A1`（PR #209 @
`aa8fd379`）。以下为完整 G4a 义务，非 G4a-0 阻断项：

- **R5-01（P1）`InMemoryAssetStore` 条件写原子性**：`TryGetValue + 比较 + 写回` 非原子；
  正式验收前改为锁或正确比较语义的 CAS，禁止以实体身份相等（`Entity.Equals`）充当快照
  版本比较；新增双快照并发写入负控。
- **R5-02（P2）并发戳有效性契约**：区分「成功提交 / 条件写明确失败 / 事务明确回滚 /
  Commit Unknown」四种写入结果下实体并发戳的语义并跨 Provider 验证一致；可在失败后
  要求丢弃实体，不要求立即重构 `PalOrmRepository`。
- **R4-02**：同形状实体、不同物化策略的隔离多轮基准（替代当前跨形状单轮观测）。
- **R4-03**：Organization 范围正负对照（本组织可见 / 他组织不可见）。
- **R4-05**：永久回归夹具并入测试体系（夹具迁入常规测试工程并接入 CI）。
- 重跑受影响的 P0–P4 回归套件；补齐环境门控的 Boundary 用例
  （`CREST_RUNTIME_PG_CONNECTION`）。
- **协调义务**：External Mapping Declaration 的正式 schema 契约须在 emitter 集成前与
  Crest Canonical Model 协调定稿，避免双协议独立演进后再引入适配层；fork F01–F06 为
  独立工作流；S-A6/S-A7 冻结并消费正式 crest.4 包，同时移除临时版本覆盖与
  `#if PALORM_RMC` 条件编译。

#### 5.2.1 结转义务完成记录（2026-12-09）

证据索引：`logs/issue-197-p4a/g4a/r4/README.md`（gitignored，含全部套件日志）。

- **R5-01 完成**：`InMemoryAssetStore.UpdateAsync` 的 check-and-update 加 `lock`，快照 CAS
  以持久化 `ConcurrencyStamp` 字符串比较（禁用实体身份相等）；新增
  `InMemoryAssetStoreConcurrencyTests`（旧戳拒绝 + 行不变 + 戳轮换；Barrier(2) 100 轮
  双快照并发写恰一胜者）。套件 `CrestCreates.Sample.AssetManagement.Tests` 31/31。
- **R5-02 完成**：四结果契约（成功提交 / 条件写明确失败 / 事务明确回滚 / Commit Unknown）
  按计划 §3.3.2 落为可判定语义：失败/回滚后实体与快照不可复用、须重读恢复。PalORM
  `PalOrmRepositoryContractTests` 新增 2 例（过滤 21/21，`cc-197-pg`）；EF Core
  `EfCoreConcurrencyTests` + `EfCoreUnitOfWorkDatabaseTests` 各新增 1 例
  （`OrmProviders.Tests` 534/534）。
- **R4-02 完成**：`BaselineAssetRow : MustHaveTenantOrganizationEntity<Guid>` 与 Asset
  同基类链、同 17 列形状，第二策略为**外部映射 factory 键省略 → 对象初始化器物化**
  （协议修正见下）。基准 `MaterializationBenchmarkTests`：500 行/策略、6 轮交替顺序、
  进程级 `GC.GetTotalAllocatedBytes(precise:true)`、禁并行；硬断言 = 行数 + 逐轮稳定
  （max/min ≤ 1.25）+ Asset ≤ 2× Baseline，时间仅记录。实测均值 StaticFactory
  781.8 B/row vs ObjectInitializer 793.5 B/row（比 ~0.985）。
  - **归因限定（R6-02）**：测量覆盖**端到端 Repository 物化路径**（SQL 查询、驱动读取、
    仓储与异步机制、集合分配），不是纯 RowFactory 微基准；进程级计数器无法完全排除宿主
    后台线程干扰。结论限定为「同 CLR 基类链、同列形状、端到端物化路径的分配预算对照，
    未观察到 StaticFactory 的明显分配劣化」，不宣称 StaticFactory 本身更快或更省内存。
    若稳定性断言将来出现 Flaky，应优先改善测量隔离，不随意放宽预算。旧跨形状单轮观测
    （750.7 vs 600.0，不可归因）不再引用。
  - **协议修正**：crest.4 解析器拒绝 present-but-null 的 `factory`（PALORM060）；Crest
    emitter 改为 `FactoryMethodName` 为 null 时省略整个 `"factory"` 键（fork 语义：
    缺省 = 对象初始化）。`MappingArtifactsTests` 同步断言 factory 键缺省；S-A7
    `PersistenceCompositionTests` 与 `PalOrmExternalMappingPrecompileTests` 不受影响。
- **R4-03 完成**：`MaterializedAssetRuntimeTests` 新增同租户两组织正负对照：Organization
  范围下列表仅含本组织行、他组织 `GetAsync` 为 null、本组织非 null。
- **R4-05 完成**：`git mv tests/Issue197/P4aMaterialization →
  tests/Persistence/CrestCreates.PalORM.Materialization.Tests`（csproj/RootNamespace/
  AssemblyName/namespace 更名）；加入 `CrestCreates.slnx` `/tests/Persistence/` 与 CI
  步骤 `Test — Persistence / PalORM materialization (S-A6 fixture, R4-02/R4-03/R4-05)`
  （shared-pg）。迁移后套件 10/10。
- **受影响 P0–P4 套件重跑（串行，不复用旧记录）**：CodeGenerator 551/551、
  JsonContracts.BuildTasks 162/162、BuildTasks 133/133、PackageTests 36/36、
  OrmProviders 534/534、AssetManagement 31/31、Materialization 10/10、IntegrationTests
  `~PalOrm` 72/72（含 R5-02 新增 2 例）、Boundary 333/333（含 3 例
  `CREST_RUNTIME_PG_CONNECTION` 门控用例；此前本地 330/333 为门控未执行，11m17s）。
  全量 IntegrationTests（175 例）本地因 ERP PG/AMQP/RabbitMQ 容器、health PG17/Redis
  等共享外部服务已停止而门控失败（93F/82P，全部为夹具构造期环境缺失）；该矩阵在 CI
  侧执行，本地按 S-A6 影响面口径只认 `~PalOrm` 子集。
- **收口口径**：以上完成不构成 G4a 全绿自我认证；完整 G4a 裁定权在独立审查，P5 维持
  BLOCKED。

#### 5.2.2 R6 独立审查修复记录（2026-12-09，HEAD `abd8402c` → 本轮）

裁定输入：`PENDING_FINAL_FIX`，0 P0 / 1 P1 / 3 P2（R6）。Route B FROZEN、
Compile-time Persistence Architecture APPROVED 保持不变；未重开已冻结架构决策。

- **G4A-R6-01（P1）Commit Unknown × 并发戳组合验证**：
  - EF Core：`ConcurrencyStampOutcomeContractTests`（OrmProviders.Tests）——真实
    `UowTestDbContext`/SQLite 事务 + 真实内核 + 确定性结局替身构造两个持久化世界：
    `UnknownOutcome_DatabaseRetainsOldStamp`、`UnknownOutcome_DatabaseContainsNewStamp`、
    `UnknownOutcome_DoesNotPublishCommittedNotification`（服务器已提交也不得发出提交后
    通知）、`UnknownOutcome_RecoveryUsesFreshPersistenceSnapshot`（新 UoW/新 Context
    重读恢复；未知结算后无自动重放；实体戳不作为提交权威证据）。
  - PalORM：`PalOrmCommitUnknownStampContractTests`（IntegrationTests，真实 PG）——旧戳
    世界由 managed session 内 `pg_terminate_backend` 真实产生（结算 Unknown、零落库）；
    新戳世界先直接 `NativeTransaction.CommitAsync()` 再由 UoW 结算失败（等价丢失 COMMIT
    回执），断言 `TransactionOutcome = Unknown`、服务器含新戳、无通知、事件队列保留、
    恢复走新 scope 重读。B3 帧化约束：作用域生命周期收在单帧辅助方法内。
  - 口径：不要求 unknown 后旧实体重试必然并发失败（新戳世界内存戳可与已提交戳相等）；
    未修改 ORM 内核、未新增实体失效状态机、未扩为 P5 崩溃恢复。
- **G4A-R6-02（P2）R4-02 归因限定**：计划 §5.2.1、Support Matrix §7 验收入口与
  `MaterializationBenchmarkTests` 类注释统一为「同 CLR 基类链、同列形状、端到端
  Repository 物化路径（含 SQL/驱动/仓储/异步/集合分配）的分配预算对照，未观察到
  StaticFactory 的明显分配劣化」；不宣称 StaticFactory 更快/更省；稳定性断言出现
  Flaky 时优先改善测量隔离，不随意放宽预算。
- **G4A-R6-03（P2）External Mapping Wire 协议冻结**：Support Matrix §7.3 增补
  schemaVersion-1 wire 契约表（ObjectInitializer 省略 `factory`；StaticFactory 合法
  方法名；Invalid 不产出声明；`factory: null`/空串为非法协议）；
  `PalOrmExternalMappingDeclaration` XML 注释记录同一契约；
  `PalOrmExternalMappingPrecompileTests` 新增 ObjectInitializer 精确 JSON 回归
  （`Prepare_crud_omits_the_factory_key_for_the_object_initializer_strategy`），核心协议
  断言不再只存在于 PG 集成夹具。Canonical Model 未改、schemaVersion 未升级。
- **G4A-R6-04（P2）证据闭环**：新增入库的简洁 Evidence Manifest
  `docs/superpowers/plans/2026-12-09-issue-197-p4a-g4a-evidence-manifest.md`
  （ReviewedHead/SDK/包版本/每套件命令/计数/环境/ExitCode/日志引用），保持本地
  REPORTED_PASS、环境阻塞与 NOT_RUN 的区分；远端 CI 仍 NOT_RUN（该分支无 Check Runs），
  CI 运行或等价完整环境验证留待最终门禁认证前执行，不将 NOT_RUN 晋升为 PASS。
- **本轮验证（串行，不复用旧记录）**：OrmProviders 538/538（534+4）、IntegrationTests
  `~PalOrm` 76/76（72+4，`cc-197-pg`）、`PalOrmExternalMappingPrecompileTests` 定向
  8/8、CodeGenerator 全量 552/552（551+1，18m53s）、Materialization 10/10；全解构建
  在上一收口轮已按 CI 口径绿（本轮 src 仅注释变更）。
- **测试清理核查**：全仓检索 spike/RMC 残留、旧 `tests/Issue197` 路径、`factory:null`
  断言与与旧 Unknown 口径重复的测试——未发现本轮变更导致的过时测试，无文件移入
  `99_RecycleBin/`。
- **收口发现并修复（S-A4 夹具回归）**：全解决方案构建（`dotnet build CrestCreates.slnx`，
  CI 口径）在 `CrestCreates.GeneratedCrud.AotFixture.Domain` 报 16 个 CS0246/CS0234——
  S-A4（`e854d998`）为双授权给该极简 Domain 夹具加 `[Entity(CrudExposure = Full)]` 后，
  全局注入的实体生成器开始把 EF 映射/Validator/DTO/仓储基类发射进只引用
  `Domain.Shared` 的工程。修复：该工程声明 `CrestCreatesCodeGeneration=false`
  （既有开关，`Directory.Build.Aot.props:41-44` 据此不注入分析器），恢复 #128 S4 既定
  架构——CRUD 表面由 Feature 侧预编译物化，Domain 只持聚合根与暴露声明（属性保留，
  双授权不受影响）。修复后 Domain 单工程与全解决方案构建均绿；受影响套件
  `GeneratedCrud.AotFixture.Tests` 重跑见证据索引。此前 S-A4–S-A9 窗口均未执行全解决
  方案构建（只跑受影响套件），CI 未在该分支产生检查结果，故该回归直至本次收口才暴露；
  如实登记，不计入 R4 变更。

## 6. 验收（G4a）

| Design Case | 期望 | 证据入口 |
| --- | --- | --- |
| Gate A/B 传输 Spike | 有真实构建/NuGet/AOT 证据的路线裁定 | S-A0.1 + Gate G4a-0 |
| Happy 普通 CRUD Entity | 两种 Provider 均可生成 | S-A5 一致性套件 |
| Happy 真实框架基类实体 | AOT 映射成功 | S-A6/S-A7 |
| Boundary Protected Id Setter | 正确生成主键映射 | S-A6（真实基类 `Entity<TId>`） |
| Boundary Private Setter | 不破坏领域封装 | S-A6（Rehydrate 物化） |
| Boundary DomainEvents | 不进入数据库映射，事件仍归属领域实体 | S-A1/S-A6 |
| Boundary Repository `new()` 私有构造聚合 | RMC 适配后映射成功、语义不回退 | S-A0.1/S-A6（D-A11） |
| Boundary 审计/并发戳回写 | 领域实体路径零回归 | S-A5/S-A6 |
| Boundary 持久化可读但业务不可写 | 不生成通用写入口 | S-A4 |
| Failure 未声明 `CrudExposure` | 默认 None，不生成 CRUD | S-A4 |
| Failure `None` + `[GenerateCrudService]` | 编译期拒绝 | S-A4 |
| Failure `Full` 形状不满足 | 编译期拒绝 | S-A4 |
| Failure `Full` 未声明生成服务 | 不生成 CRUD 服务/端点 | S-A4 |
| Happy `None` + 显式 Capability/业务查询 | 正常生成 | S-A4 |
| Failure 非法 `CrudExposure` 枚举值 | 编译期拒绝 | S-A4 |
| Failure 聚合经 Mapper 生成通用写入口 | 编译期拒绝 | S-A4 |
| Failure `None` 下意外注册 CRUD Capability | 架构测试失败 | S-A4 |
| Failure 重复映射声明 | 编译期拒绝 | S-A1 验证器 |
| Failure 缺失物化构造契约 | 编译期拒绝 | S-A6 验证器 |
| Failure 未声明支持的 ORM 映射 | 不静默降级 | CCCRUD009 + S-A2 |
| Composition 继承 + 映射 + SG | 正确生成 | S-A6 |
| Composition Domain Command + UoW + PalORM | 原生执行成功 | P5/G5（P4a 提供夹具） |
| Composition NuGet + 多程序集 + AOT | 独立消费成功 | S-A7 |

测试落点：`EntityCompilationModelTests`（S-A1）、`PersistenceEmitterContractTests`
（S-A3/S-A5）、`CrudQueryProviderConsistencyTests`（S-A5，双 provider 一致性）、
`CrudExposureBoundaryTests`（S-A4）、
`RepositoryMaterializationCompatibilityTests`（S-A0.1/S-A6）、
`PersistenceCompositionTests`（S-A6/S-A7）。

### 6.1 G4a-0 硬门禁（路线裁定）

| 验收项 | 路线 B | 路线 A |
| --- | --- | --- |
| 真实领域实体完整读写 | 必须 | 必须 |
| 私有构造与私有 setter | 必须 | 必须 |
| NativeAOT 实际执行 | 必须 | 必须 |
| NuGet 独立消费 | 必须 | 必须 |
| 跨程序集消费 | 必须 | 必须 |
| 增量构建及设计时构建 | 必须 | 必须 |
| Tenant/Audit/Concurrency 语义 | 必须 | 必须 |
| 领域事件与 UoW 语义 | 必须 | 必须 |
| 无反射、无动态回退 | 必须 | 必须 |
| 无中间 Record 和 Mapper | 必须 | 不适用 |
| Record 不泄漏公共契约 | 不适用 | 必须 |
| 双实体状态一致性 | 不适用 | 必须 |
| 查询适配与额外分配成本 | 基线对照 | 必须验证 |

裁定：B 全绿→B；B 失败且 A 全绿+附加证明→A；均失败→BLOCKED。B 的失败不等同于 A 通过。

## 7. 风险与诚实边界

1. **路线 B（优先）与 fork 工作包**：fork 修改为独立仓库/独立审查，存在与上游分叉和包
   发布成本；以通用能力（非 Crest 特判）限定范围，crest.4 冻结包 + 证据门控；S-A0.1
   Spike 不通过则按 Gate 记录降级到路线 A，不得静默切换。
2. **路线 A（替代）的转换边界**：双实体表示、Record 泄漏、查询适配与审计/并发戳回写
   成本必须在选 A 前证明；仅生成双向 Mapper 不足以宣称语义等价（R5 类风险）。
3. **RMC `new()` 约束**：`PalOrmRepository` 要求公开无参构造，真实聚合不满足；允许最小
   内部适配，但不得重写 P0–P4 运行时契约；适配证据未出前不得进入 S-A1。
4. **默认 `CrudExposure=None` 的兼容影响**：已批准为 breaking change；不保留默认 Full；
   旧 CRUD 夹具显式 Full、既有产物字节不变；未授权实体的 CRUD 产物消失属预期安全语义
   变化，需与生成器回归分开记账。
5. **golden 字节保真 vs 结构调整**：只允许评审批准的重排；显式 Full 夹具必须零字节差异。
6. **范围膨胀**：SqlSugar/FreeSql 只做 Legacy 冻结；关系映射、LINQ Provider、PalORM SG
   全量重写、Crest SG 全量重写均不在 P4a。
7. **对 P5 的传导**：P5 保持 blocked，G4a 全绿后才启动 S1；避免在未收敛的生成层上继续
   堆业务代码。

## 8. 下一步

- 本修订（R2）随 PR #209 提交复审；按裁定，复审通过后从 S-A0 → S-A0.1 开始，Gate G4a-0
  裁定路线 B/A 后再冻结模型；P5 保持 blocked。
- fork 工作包（crest.4）与 Crest 实施分仓提交、分别审查；Crest 侧只消费冻结 feed。
