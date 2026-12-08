# Issue #197 P4a 实施计划：编译期持久化模型与 Source Generation 收敛

- 状态：计划阶段（设计先行；PR #209 修订版；待维护者评审批准后从 S-A0 起 TDD）
- 上游：master `9faf6f03`（P0 #203、P1 #204/fork#1、P2 #205、P3 #207、P4 #208 已合并；
  PalORM feed crest.3）
- 设计依据：PR #209 架构评估（2026-12-08）、
  `docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md`
  §3.7/§5、Issue #197
- 门禁：G4a = 编译期持久化层结构性重构验收（真实框架基类实体映射、生成职责收敛、
  EF 契约零回归、CRUD 暴露边界、AOT/多程序集消费）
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

调整项：评审 §4.3 建议的 PalORM fork 直映能力（外部 Mapping Declaration、继承/约定主键、
显式属性选择、私有 setter 物化、Rehydrate Factory）列入 D-A6 路线 B；本计划以 Crest 侧
预生成传输为主选（路线 A，fork 保持 crest.3），fork 工作包为可替换的后续优化，需单独授权
（fork 目录在当前离线环境为只读，不在本计划内修改）。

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
4. **CRUD 暴露边界**：`[Entity]` 新增 `CrudExposure`；默认 `None`；`[GenerateCrudService]`
   要求显式 `Full`；`Full` 需要 CRUD 可写形状（写字段公共/内部非 init setter + 可物化构造）；
   域聚合声明 `None`，不生成通用写入口。
5. **CRUD provider emitter 收敛**：服务实现与 typed query adapter 拆为 neutral 骨架 +
   `ICrudProviderEmitter`（EfCore/PalOrm）；业务语义（过滤/排序/分页/所有权/授权/事务帧）
   单源；双 provider 一致性套件。
6. **领域实体物化契约与传输**：`[EntityMaterializer]`（Domain.Shared，非 ORM 专属）标注
   静态工厂（如既有 `Asset.Rehydrate`）；按参数名映射持久化属性；传输见 D-A6。
7. **打包与消费**：CodeGenerator/BuildTasks 包、PackageTests 消费者（真实基类实体 +
   materializer + PalORM + AOT）、Native fixture 场景。
8. **契约冻结**：现有 EF/PalORM/SqlSugar/FreeSql 生成产物字节 golden；EF 语义零回归。

### 2.2 保留（冻结，不在本轮重设计）

- P0–P4 运行时基础设施与验收证据：ManagedSession、`PalOrmUnitOfWork`、事务 Lease、
  Repository 执行层、Runtime Persistence、Outbox。
- Capability、Workflow、Event、HTTP、MCP、JSON Contract 等既有生成链。
- 遗留 `[GenerateRepository]/[GenerateEntity]` 仓储家族及其 DI 注册。
- SqlSugar/FreeSql 映射描述按现状冻结（不迁移为全 emitter；仅迁入 Legacy 包装并加 golden）。
- EF Core 生成契约与字节基线（SG-I09）。

### 2.3 不做

- 不整体重写 Source Generator；不引入新运行时 Descriptor 家族。
- 不要求 PalORM 反向依赖 CrestCreates；不改变 PORM-I01。
- 不建设完整 LINQ Provider、关系映射或第二迁移框架。
- 不在本计划内修改只读 PalORM fork（路线 B 需单独授权）。
- 不改变 P0–P4 已发布运行时契约；唯一新增编译期约束是 `CrudExposure` 声明（D-A3）。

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

### 3.4 产物所有权（唯一责任方）

| 产物 | 责任方 | 备注 |
| --- | --- | --- |
| 实体 DTO/权限/对象映射/扩展 | `EntitySourceGenerator`（业务发射器） | 与 provider 无关 |
| EF 仓储接口/实现 | `EfCorePersistenceEmitter` | 现有形状与字节 golden 不变 |
| PalORM 仓储/映射描述 | `PalOrmPersistenceEmitter` | 迁移自 EntitySourceGenerator |
| PalORM 持久化 record + mapper（路线 A） | `PalOrmPersistenceEmitter`（预生成传输） | internal 细节，不暴露业务写入口 |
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

### 3.6 领域实体物化与传输（D-A6）

- 契约：`[EntityMaterializer]`（Domain.Shared，非 ORM 专属）标注静态工厂；模型按参数名
  对齐持久化属性；缺失/多余/类型不符/歧义重载 → 编译期诊断。既有
  `Asset.Rehydrate`（`samples/AssetManagement/src/.../Entities/Asset.cs:43`）即符合形状，
  无需改域代码。
- 路线 A（主选，fork 保持 crest.3）：预生成 BuildTask 从模型写出
  `{Entity}.PalOrmPersistence.g.cs`（internal record + 双向 mapper）到 `obj/`，并在编译前
  以 `<Compile Include>` 加入（与既有 CRUD/JSON 预生成同机制，
  `CrestCreates.Crud.Build.Common.targets:161`）。PalORM SG 以普通源消费，不依赖同轮
  SG-to-SG。spike 门槛：增量构建、设计时构建、AOT、跨程序集包消费。
- 路线 B（评审 §4.3；需单独授权）：fork crest.4 提供外部 Mapping Declaration +
  Rehydrate 物化 + 继承/约定主键 + 显式属性选择；Crest 侧只替换传输，应用代码与测试不变。
- 两条路线共同约束：域聚合 `CrudExposure.None`；record/mapper 是内部持久化实现细节，
  不生成对外业务写入接口。

### 3.7 不变量落点

| 不变量 | 落点 |
| --- | --- |
| SG-I01 一个事实一个权威来源 | 模型读取器 + 验证器（S-A1/S-A2），架构扫描测试防回流 |
| SG-I02 一个产物一个责任方 | 所有权表 + `ArtifactOwnershipTests`（S-A3） |
| SG-I03 域实体不依赖具体 ORM | `[EntityMaterializer]` 在 Domain.Shared；PalORM 仅消费（S-A6） |
| SG-I04 映射不改变领域封装 | Rehydrate 物化，私有 setter 不被生成物触碰（S-A6） |
| SG-I05 可持久化 ≠ CRUD 可写 | 角色分类 + `CrudExposure`（S-A1/S-A4） |
| SG-I06 Provider 差异不改业务正确性 | 双 provider 一致性套件（S-A5） |
| SG-I07 不依赖同轮 SG-to-SG | 预生成传输或 fork 直读（S-A6） |
| SG-I08 无反射/动态回退 | 既有边界测试 + fail-closed 诊断（S-A2/S-A4） |
| SG-I09 EF 契约不回归 | 字节 golden + 显式基线更新纪律（S-A0/S-A3/S-A5） |

## 4. 裁定记录

- **D-A1 单一编译期模型**：新增源链接共享目录 `src/Tooling/CrestCreates.CompilationModel/`
  （Roslyn-free 模型与验证规则）+ CodeGenerator 内的 `EntityModelReader`（Roslyn）。
  `CrudGenerationModelBuilder` 与持久化 emitter 均消费模型；禁止第三处解析注解。
- **D-A2 属性角色与默认安全**：角色分类是模型一等字段；`CreateExcludedFields`/
  `UpdateExcludedFields`/`ReadExcludedFields`/`NonWireMembers` 集中到模型规则。
- **D-A3 CRUD 暴露声明**：`[Entity]` 新增 `CrudExposure`（`None`/`Full`；默认 `None`；
  `ReadOnly` 预留并在 P4a 明确拒绝）。`[GenerateCrudService]` 要求 `Full`；`Full` 需 CRUD
  可写形状；域聚合声明 `None`。兼容影响：无已知外部消费者；测试夹具显式声明 `Full`；
  EF/PalORM 既有生成产物字节不变（声明变化不改变 Full 产物）。
- **D-A4 产物所有权**：按 §3.4 表收敛；SqlSugar/FreeSql 仅迁入 Legacy 包装并加 golden，
  不扩展语义。
- **D-A5 CRUD provider 收敛**：`CrudServiceImplementationEmitter`
  （`CrudServiceImplementationEmitter.cs:135/:208` 分支）与 `CrudTypedQueryAdapterEmitter`
  （`:31` 分支）拆为 neutral 骨架 + provider emitter；wire/DTO/权限/能力产物不变。
- **D-A6 物化传输**：主选路线 A（Crest 预生成，fork 冻结）；路线 B 为可替换后续（需授权）。
  S-A6.0 spike 设定时间盒与切换判据；无论路线，应用级验收与测试不变。
- **D-A7 契约冻结**：以 master `9faf6f03` 产物为基线；任何字节差异必须逐项评审批准并在
  证据 README 记录；禁止「顺手升级」生成风格。
- **D-A8 诊断**：新增暴露边界与物化契约诊断（编号在实施时登记 `AnalyzerReleases.Unshipped.md`），
  全部 fail-closed；未知 provider 沿用 CCCRUD009，不静默回落 EF。
- **D-A9 包与 AOT**：CodeGenerator/BuildTasks 包升级；PackageTests 覆盖 NuGet 消费者 +
  多程序集 + AOT；Native fixture 增真实基类实体场景。
- **D-A10 P5 锁定**：G4a 全绿前 P5 不实施；P5 计划在本 PR 同步修订。

## 5. 实施步骤（TDD，按序）

- **S-A0 基线冻结与 RED 证据**：捕获 master 现有全部生成产物 golden（EF/PalORM CRUD、
  PalORM 映射描述、EF/SqlSugar/FreeSql 仓储与映射）；新增真实 `Entity<TId>` 基类实体
  PalORM 夹具，复现当前构建失败（PALORM001/不可映射属性）并归档 RED 证据。不改生产代码。
- **S-A1 模型与读取器**：落地 `EntityCompilationModel` + `EntityModelReader` +
  `PersistenceModelValidator`；`CrudGenerationModelBuilder`/`EntitySourceGenerator` 改为
  消费；输出零差异（golden 全绿）。测试：继承身份、角色分类、DomainEvents 排除、
  冲突诊断（重复 `[Key]`、`[Entity(TableName)]` 与 `[Table]` 冲突）。
- **S-A2 单一验证权威**：迁移 `ValidatePalOrmContract` 与映射描述属性枚举；删除重复解析；
  CCCRUD009 行为不变；新增源文件架构扫描测试（持久化注解/属性解析只允许出现在读取器与
  验证器）。
- **S-A3 产物所有权与持久化 emitter**：拆出 `EfCorePersistenceEmitter`/
  `PalOrmPersistenceEmitter`/`LegacyMappingEmitter`；所有权表 + `ArtifactOwnershipTests`；
  所有既有产物字节不变。
- **S-A4 CRUD 暴露边界**：`CrudExposure` 属性与默认值；Full 形状校验；None 拒绝生成；
  夹具显式 Full；负控（私有 setter 声明 Full、未声明 Full 的服务、聚合写入口）全部在
  编译期拒绝；EF 产物不变。
- **S-A5 CRUD provider emitter 收敛**：neutral 骨架 + EfCore/PalOrm emitter；一致性套件
  （同场景双 provider 相同 wire 结果/拒绝语义）；golden 不变。
- **S-A6 领域实体物化**：`[EntityMaterializer]` 契约与校验；S-A6.0 传输 spike（时间盒）；
  按判据选择路线 A/B 实施；真实基类实体夹具转绿：映射成功、Rehydrate 物化、DomainEvents
  不入库、私有 setter 不被触碰、聚合 CRUD 暴露为 None。
- **S-A7 打包与 AOT/多程序集**：PackageTests 消费者（真实基类实体 + materializer +
  PalORM + AOT）；Native fixture 实跑；产物断言沿用 P4 复合信号。
- **S-A8 文档与偏差**：`OrmProviderSupportMatrix.md` 增补编译期模型/暴露边界/物化契约；
  计划偏差记录；Issue #197 roadmap 建议（P4a 插入，由维护者同步 Issue）。
- **S-A9 证据收口与独立审查**：`logs/issue-197-p4a/g4a/README.md` + JSON；G4a 对照表；
  PR 窄提交、`Refs #197`、不自动合并；审查轮次循环。

## 6. 验收（G4a）

| Design Case | 期望 | 证据入口 |
| --- | --- | --- |
| Happy 普通 CRUD Entity | 两种 Provider 均可生成 | S-A5 一致性套件 |
| Happy 真实框架基类实体 | AOT 映射成功 | S-A6/S-A7 |
| Boundary Protected Id Setter | 正确生成主键映射 | S-A6（真实基类 `Entity<TId>`） |
| Boundary Private Setter | 不破坏领域封装 | S-A6（Rehydrate 物化） |
| Boundary DomainEvents | 不进入数据库映射 | S-A1/S-A6 |
| Boundary 持久化可读但业务不可写 | 不生成通用写入口 | S-A4 |
| Failure 重复映射声明 | 编译期拒绝 | S-A1 验证器 |
| Failure 缺失物化构造契约 | 编译期拒绝 | S-A6 验证器 |
| Failure 未声明支持的 ORM 映射 | 不静默降级 | CCCRUD009 + S-A2 |
| Composition 继承 + 映射 + SG | 正确生成 | S-A6 |
| Composition Domain Command + UoW + PalORM | 原生执行成功 | P5/G5（P4a 提供夹具） |
| Composition NuGet + 多程序集 + AOT | 独立消费成功 | S-A7 |

测试落点：`EntityCompilationModelTests`（S-A1）、`PersistenceEmitterContractTests`
（S-A3/S-A5）、`PersistenceCompositionTests`（S-A6/S-A7）。

## 7. 风险与诚实边界

1. **预生成传输可行性**：路线 A 依赖 BuildTask 在编译前生成源并加入 Compile；已有
   CRUD/JSON 预生成同机制先例，但需 spike 验证增量构建、设计时与 AOT；不通过则切路线 B
   （需 fork 授权），不得以降级开关掩盖。
2. **默认 `CrudExposure=None` 的兼容影响**：无已知外部消费者；测试夹具需显式 `Full`；
   EF/PalORM 生成产物字节不变。若评审认为须保持旧默认，则改为默认 Full + 聚合显式 None，
   但会削弱默认安全（需评审裁定，见 D-A3）。
3. **golden 字节保真 vs 结构调整**：只允许评审批准的重排；任何语义变化视为回归。
4. **fork 只读**：路线 B 不在本计划内直接修改 fork；需维护者单独授权并冻结 crest.4。
5. **范围膨胀**：SqlSugar/FreeSql 只做 Legacy 冻结，不迁移为全 emitter；关系映射、LINQ
   Provider 明确不在 P4a。
6. **对 P5 的传导**：P5 保持 blocked，G4a 全绿后才启动 S1；避免在未收敛的生成层上
   继续堆业务代码。

## 8. 下一步

- 本计划与修订后的 P5 计划在本 PR（#209）一并评审；批准后从 S-A0 开始，按步骤窄提交、
  串行验证、证据带 SHA。
- 若评审要求 fork 直映（路线 B）作为 P4a 阻断项，则先执行 fork 工作包（外部 Mapping
  Declaration + Rehydrate 物化 + 继承/约定主键 + 显式属性选择），Crest 侧步骤 S-A1–S-A5
  不变，仅 S-A6 传输与 S-A7 包消费改为 crest.4。
