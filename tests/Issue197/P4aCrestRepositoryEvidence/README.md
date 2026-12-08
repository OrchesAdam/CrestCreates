# P4a Gate G4a-0：Crest 侧 Repository 证据夹具（Issue #197）

本目录是**可复现证据夹具**，不是生产代码、不是测试套件：

- 不进 `CrestCreates.sln`、不进 CI、不被任何架构守卫计数（CapabilityMap / PORM-I01 只扫 `src/`；
  归档守卫只禁归档命名空间 / 退休审计类型 / 归档项目引用，本夹具均不触碰）。
- 唯一目的是闭合第三轮审查列出的 G4a-0 **Crest 侧** 7 项证据：真实
  `PalOrmRepository<Asset>` 构造与 DI、经 Crest Repository 的真实领域实体读写、
  Tenant/Audit/Concurrency/DataPermission 语义、`Rehydrate` 不重放历史事件、
  新 DomainEvents 经真实 Crest UoW 追踪、查询与额外分配成本基线对照、
  冻结 NuGet 包身份与 SHA256 清单。

## 1. 前提

| 项 | 值 |
| --- | --- |
| fork 仓库 / 分支 | `OrchesAdam/PalORM` / `crest/p4a-external-mapping-spike` |
| spike 提交 | `02249f09`（父 `c72491ea` = crest.3 来源） |
| 包版本 | `7.1.0-crest.4-spike.1`（Core / PostgreSql / SourceGen） |
| 包身份 | `spike-feed-sha256.txt`（本地 feed 位于 gitignored `logs/issue-197-p4a/g4a/sa0.1/spike-feed/`） |
| 数据库 | #197 专用 PostgreSQL（`cc-197-pg`，`127.0.0.1:38645`），每轮独立 schema，结束 `DROP SCHEMA CASCADE` |

冻结包重新生成（Core 需 `-p:EnablePackageValidation=false`：RMC 为有意 API 断代）：

```bash
# fork 侧（/home/orches/workspace/PalORM，HEAD 02249f09）
dotnet pack src/PalORM.Core       -c Release -o <spike-feed> -p:Version=7.1.0-crest.4-spike.1 -p:EnablePackageValidation=false
dotnet pack src/PalORM.PostgreSql -c Release -o <spike-feed> -p:Version=7.1.0-crest.4-spike.1
dotnet pack src/PalORM.SourceGen  -c Release -o <spike-feed> -p:Version=7.1.0-crest.4-spike.1
sha256sum <spike-feed>/*.nupkg > spike-feed-sha256.txt
```

## 2. 复现

```bash
# 还原 + 构建（nuget.config 指向本地 spike feed；必须显式传版本覆盖属性）
dotnet build tests/Issue197/P4aCrestRepositoryEvidence/P4aCrestRepositoryEvidence.csproj \
  -p:CrestCreatesPalOrmVersionOverride=7.1.0-crest.4-spike.1 \
  -p:RestoreConfigFile=$PWD/tests/Issue197/P4aCrestRepositoryEvidence/nuget.config

# 运行（串行；退出码 0 = 全部断言通过）
CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false' \
  dotnet run --project tests/Issue197/P4aCrestRepositoryEvidence/P4aCrestRepositoryEvidence.csproj \
  --no-build -p:CrestCreatesPalOrmVersionOverride=7.1.0-crest.4-spike.1
```

未传 `CrestCreatesPalOrmVersionOverride` 时，`P4aRequirePalOrmOverride` 目标以 `<Error>` 终止
（夹具只对已放松约束的 spike 包成立，不能对生产中央版本构建）。

最近一次运行输出：`evidence-run.txt`（50/50 通过）。

## 3. 最小生产改动（版本覆盖 + RMC 形状同门控）

RMC 形状（`where TEntity : class`，去掉 `new()`）只对已放松约束的 spike 包成立——
crest.3 的 `QueryBuilder<T>` 仍要求 `new()`。因此适配层 4 处约束以编译期常量门控，
默认构建（crest.3）行为与产物不变：

| 文件 | 改动 |
| --- | --- |
| `src/Persistence/CrestCreates.Data.PalORM/Repositories/PalOrmRepository.cs` | 2 处 `#if PALORM_RMC` / `#else` 约束分支 |
| `src/Persistence/CrestCreates.Data.PalORM/Query/PalOrmQueryableBuilder.cs` | 1 处同上 |
| `src/Persistence/CrestCreates.Data.PalORM/Query/PalOrmProjectionQueryableBuilder.cs` | 1 处同上 |
| `src/Persistence/CrestCreates.Data.PalORM/CrestCreates.Data.PalORM.csproj` | 条件 `PackageReference Update … VersionOverride` + `DefineConstants=PALORM_RMC` + `NuGetLockFilePath` 重定向到 `obj/` |

- 版本覆盖必然与已跟踪 `packages.lock.json` 不一致 → lock 输出改到 `obj/evidence.packages.lock.json`，
  **不改动已跟踪 lock 文件**。
- 默认构建（无属性）：`dotnet build src/Persistence/CrestCreates.Data.PalORM/CrestCreates.Data.PalORM.csproj`
  0 警告 0 错误，`git status` 无 lock 改动。
- crest.4 正式发布（F4/F5）时移除 `#if` 分支、保留放松后形状，并在此处登记迁移说明。

RMC 非运行时依赖证据：`rmc-adapter-scan.txt`——适配层 `new TEntity()` /
`Activator.CreateInstance` / `GetConstructor(` 命中 **0 处**，4 处 `new()` 全部位于
`#else` 分支，即约束为残留而非运行时依赖（R2-01）。

## 4. 证据项 ↔ 审查要求

| 审查要求 | 证据项 |
| --- | --- |
| 真实 `PalOrmRepository<Asset>` 构造与 DI | E02（DI 解析）、E03（无活动 UoW 时 PORM-I02 拒绝，无自治会话回退） |
| 经 Crest Repository 的真实领域实体读写 | E04a–E04h（插入 / 审计盖戳 / 空 Guid 铸键 / 原始 SQL 落库观测）、E05a–E05n（物化往返 / 业务更新 / 创建审计保全 / 落库） |
| Tenant 语义 | E08a–E08e（跨租户不可见、租户门、内存校验拒绝、伪造租户 guard 0 行、未改动行） |
| Audit 语义 | E04b–E04d（提交哨兵审计值被仓储覆盖 / 清空）、E05j–E05k（修改审计盖戳、创建审计保全） |
| Concurrency 语义 | E05g（戳往返）、E05i（仓储轮换）、E07a–E07c（旧戳拒绝、按键错戳拒绝、未改动行）、E12a（正确戳物理删除） |
| DataPermission 语义 | E09a–E09d（Self 只读本人 / 他人行不可见 / 归属谓词拒绝、Organization 范围） |
| `Rehydrate` 不重放历史事件 | E05h（`DomainEvents.Count == 0`）、E00c（DDL 无 Domain 列） |
| 新 DomainEvents 经真实 UoW 追踪 | E04e / E05l（提交前不发布）、E06a–E06c（提交后发布并清空） |
| 查询与额外分配成本基线 | E11a–E11d（500 行同构对照 + 谓词计数） |
| 冻结包身份与 SHA256 | `spike-feed-sha256.txt` |
| 可复现源码随 PR 提交 | 本目录全部文件 |

## 5. 本轮发现（Route B 落地约束）

1. **并发戳归属（E05i0）**：样本聚合 `Asset.Touch` 在领域方法内自轮换
   `ConcurrencyStamp`，而仓储把实体当前戳当作条件写的期望旧戳 → guard 匹配 0 行
   （fail-closed，`CrestConcurrencyException`）。Route B 直映真实领域实体时，
   **并发戳必须由仓储独占轮换**，领域方法不得自轮换；否则每次业务更新都会被
   自身 guard 拒绝。夹具中该行为以显式证据项固化（先断言拒绝，再还原持久化戳走
   正常路径），不做静默绕过。
2. **RMC 是编译前提（E01）**：真实聚合无公共无参构造，crest.3 的 `new()` 约束
   无法编译——放松不是便利性优化，而是领域实体直映的必要条件。
3. **读路径租户门取 `ICurrentTenant.Id`**：服务实例非空即启用谓词，`Id` 为 null 时
   退化为 `tenant_id IS NULL`（零行）；写路径审计盖戳取 `ICurrentUser.Id`
   （不可解析时 `CreatorId` 被盖成 null）。两者必须在首个读写前建立。
4. **物化成本（E11b/E11c，500 行）**：StaticFactory `Asset` 747.2 B/行、4.28 ms；
   ObjectInitializer 基线 599.9 B/行、3.43 ms。差额来自 `Rehydrate` 的 17 参数
   命名绑定与领域不变量校验，非映射层开销；量级与 R2-04「不引入 Record/Mapper」
   的取舍一致。

## 6. 守卫核验

`dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests` → 320/323 通过；
3 项失败（`ControlPlaneReferenceDataOrganizationSchemaTests`）在
`OrganizationSchemaFixture.InitializeAsync` 因缺 `CREST_RUNTIME_PG_CONNECTION`
环境门控抛错，与本轮改动无关（PORM-I01 / 归档守卫 / CapabilityMap 均通过）。
