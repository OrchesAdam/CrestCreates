# Issue #197 P3 实施计划：有界仓储与查询面

- 状态：S1–S9 完成（S9 串行回归：IntegrationTests 164/164、OrmProviders 509/509、Boundary 323/323；
  G3 终跑 19/19 + 12/12 + 3/3）；已提交 `b0bc1fb4`、PR #207（Refs #197）；P2 已并入 master（`ce10c692`），
  本分支已随合并基切至 master（#206 上下文裁剪：memory.md 删除、CapabilityMap 索引化）
- 上游：P2 PR #205（分支 `feat/issue-197-p2-palorm-uow-20261203`，head `1313dff2`，G2 已放行）；
  本分支 `feat/issue-197-p3-bounded-repository-20261204` 堆叠于 P2 head 之上
- 设计依据：`docs/superpowers/specs/2026-12-03-issue-197-palorm-native-persistence-route-design.md`
  §2.4/§2.5/§3.4/§3.5/§6
- 门禁：G3 = 差分契约套件 + 负隔离矩阵（fail-closed），真实 PostgreSQL
- 证据：`logs/issue-197-p3/g3/README.md`（G3 三套件 + S2 RED 探针）、
  `logs/issue-197-p3/s9/README.md`（串行全量回归）

## 1. 范围

交付物（spec §3.4）：

1. `PalOrmRepository<TEntity,TKey>` / `PalOrmRepository<TEntity>`：派生 `CrestRepositoryBase`，
   实现 `ICrestRepositoryBase` + `IRepository`（`Data.Abstractions`）；`GetQueryable()` /
   `GetQueryableUnfiltered()` / `IRepository.AsQueryable()` 的 IQueryable 面按有界契约处理。
2. `PalOrmQueryableBuilder<TEntity>`：`IQueryableBuilder<TEntity>` 的有界实现
   （参数化条件、稳定排序、Skip/Take/Page、分页结果、投影、count；其余成员确定性
   `NotSupportedException`）。
3. 仓储内强制执行租户/软删/审计/并发戳；数据权限（读路径）builder 形状应用，
   并与 EF 语义差分等价。
4. **写路径原子校验**（评审 P1，必须随 P3 交付）：Update/Delete 为条件写入，WHERE =
   主键 + 租户 + Self/Org 归属 + 软删 live + 并发戳；受影响行数 0 → 「不存在或不可见」
   fail-closed（不回读放行、不降级、不重试掩盖）。
5. 测试（真实 PG，专属实例）：
   - `PalOrmRepositoryContractTests`（对照 EF observable semantics）
   - `PalOrmTenantDataPermissionContractTests`（跨租户/JOIN/count/page/aggregate/
     update/delete/upsert 负控矩阵）
   - `PalOrmWritePathScopeTests`（两条负控：越权按键写零入口调用/零 DB 写入；
     预读后归属变更并发负控）
6. 跨仓库前置：fork `write-guard` seam（`UpdateAsync(entity, guard)` /
   `DeleteAsync(key, guard)`）+ 冻结 `crest.3` 包。

不做（P3 边界）：

- 不实现任意表达式树翻译（bounded 子集，其余 fail-closed）；不提供伪 `IQueryable`。
- 不实现 Include/JOIN/GroupBy/Distinct/原生查询透传；不暴露 `Raw`/`IgnoreFilters`/
  hard-delete 的普通受管入口。
- 不接 Generated CRUD（P4）、不做映射生成器（P4）、不新增 NativeAOT 声明。

## 2. 裁定记录

### D1 跨仓库顺序与包矩阵

1. `CrestCreates.PalORM.SourceGen` **7.1.0-crest.2** 冻结完成（fork `b711b198`，与
   Core/PostgreSql crest.2 同源同提交；SHA256
   `a569e3767a9f488f719bc6a51eb8148a84cfeff118f4771d8ebd0aa18d997413`）。P3 起消费：
   测试实体经 `[Table]` 声明由 analyzer 发 `ModuleInitializer` 注册片段。
2. 写 guard 为 fork 能力缺口，**RED 证据先行**：先在 Crest 侧以现有 crest.2 API 写两条
   写路径负控（必然红：无 guard 时越权按键写成功），再向 fork 提 seam，落地后重打
   **Core + PostgreSql 7.1.0-crest.3**（同源新提交），feed/README/`Directory.Packages.props`/
   `packages.lock.json` 同步。
3. fork seam 形状（最小公共面）：
   - `ValueTask<int> UpdateAsync<T>(T entity, FormattableString writeGuard, CancellationToken ct = default)`
   - `ValueTask<int> DeleteAsync<T>(object key, FormattableString writeGuard, CancellationToken ct = default)`
   - 语义：guard 以 `AND (<formatted>)` 追加到生成 SQL 的 WHERE 尾部；参数在既有绑定
     （SET/PK/版本）之后按 baseIndex 偏移绑定；guard 存在时跳过命令复用槽；0 行按既有
     `ApplyUpdateOutcome` 语义返回 0（无 `[ConcurrencyCheck]` 时不抛 fork 异常，由适配器解释）。
4. `ApplyUpdateOutcome` 的 fork 测试补齐真实 PG 覆盖（guard 命中 1 行 / 拒绝 0 行 /
   软删与物理删参数顺序 / 与租户后缀组合 / 参数化值不拼接文本）。

### D2 实体映射策略：显式谓词（设计偏差登记）

PalORM 原生 feature 注解与 Crest 实体模型不兼容：
`[SoftDelete]` = `deleted_at timestamptz`（Crest：`bool IsDeleted` + `DeletionTime` +
`DeleterId`）；`[TenantAware]` = 固定 `tenant_id` 会话态过滤（Crest：`IMustHaveTenant.TenantId`
显式属性）；`[ConcurrencyCheck]` = 数值版本 +1（Crest：字符串戳轮换）。

裁定：P3 测试实体与 P4 映射**只使用** `[Table]`/`[Key]`/`[Column]`（plain 列），
租户/软删/戳全部由适配器**显式谓词**承载（读与写同源），使存储形状与 EF 逐列一致
（I06 差分等价的前提）。spec §3.5「对位」按**语义对位**执行，不是注解对位。
不得给 Crest 映射实体加 `[SoftDelete]`/`[TenantAware]`/`[ConcurrencyCheck]`。

### D3 0 行写失败语义

受影响行数 0 → `CrestConcurrencyException(entityType, id)`（409）。与 EF
（`EfCoreRepositoryBase.cs:314`）和 FreeSql 一致；对外统一表现为「不存在或不可见」，
不暴露哪一条谓词失败。

### D4 受管会话获取

`PalOrmRepository` 由 DI 注入 scoped `PalOrmUnitOfWork<TProvider>`（P2 concrete 注册），
内部经 `RequireCommandSession()` 语义获取受管会话；无活动事务 → 确定性
`InvalidOperationException`（不降级为自治会话）。不新增会话获取反射/服务定位。

### D5 有界表达式翻译器

`PalOrmExpressionTranslator`（adapter 内，`Query/` 目录）：

- 支持子集：`==`/`!=`/`>`/`>=`/`<`/`<=`/`&&`/`||`/`!`；实体属性 → 列名
  （`PalORM_Runtime.PropertyToColumn`）；`null` 比较 → `IS [NOT] NULL`；
  `list.Contains(e.Prop)` → `IN (…, …)`；`string.Equals` → `=`；捕获变量/闭包常量求值；
  `Convert` 隐式提升。
- 其余（方法调用白名单外、导航属性、算术、Select 子查询等）→ 确定性
  `NotSupportedException`（bounded 契约，消息稳定）。
- 桥接：自定义 `FormattableString` 子类（动态 format 文本 + 参数数组）喂给
  `QueryBuilder.Where(FormattableString)`；参数值只进 `@pN`，绝不拼接文本。
- 闭包求值：手工树遍历（`FieldInfo`/`PropertyInfo.GetValue`），**JIT-verified only**、
  NativeAOT 未验证（与 P3 整体支持级别一致）；若后续原生门禁要求，P4+ 改为生成器
  发射强类型取值器（退出路径）。

### D6 写 guard 组合（原子校验唯一形状）

对每次写入构造 guard（全部成立才命中）：

```
pk = @k
[AND 租户]      IMustHaveTenant && ICurrentTenant.Id 非空 → TenantId = @t
[AND 归属]      DataScopeValue 派生（与 EF DataPermissionFilter 逐条等价）：
                  Self(1)        → IHasCreator 存在 → CreatorId = @user
                  Organization(2)→ IMayHaveOrganization 存在 → OrganizationId = @org
                  OrgAndSub(3)   → 同上，OrganizationId IN (@orgs…)
                  Tenant(4)/All(5)/无 claim(0) → 不加归属谓词
[AND live]      ISoftDelete → IsDeleted = FALSE
[AND 戳]        IHasConcurrencyStamp → ConcurrencyStamp = @old（写入前轮换为新值）
```

- 租户真相：`ICurrentTenant.Id`（仓库级权威），不使用 `ICurrentUser.TenantId`。
- 归属谓词仅在实体实现对应接口时施加（与 EF filter 一致）；接口缺失 ≠ 扩权，
  差分等价成立。
- 未认证/无用户上下文（后台任务）：不加归属谓词，仍强制租户/live/戳。
- Self 与 `CreatorId`：`ICurrentUser.Id` 非 GUID → 不加 Self 谓词（与 EF 一致）；写命令
  的租户谓词仍强制。
- `UpdateAsync(entity)`：先轮换戳 + 审计，再 `UpdateAsync(entity, guard)`（旧戳进 WHERE）。
- `DeleteAsync`（ISoftDelete 实体）：设置 `IsDeleted=true`/`DeletionTime`/`DeleterId`、
  轮换戳（FreeSql 先例）→ 条件 UPDATE。`DeleteAsync(id)` 先读实体再条件 UPDATE（写命令
  自带戳 + 归属 + live，预读不构成授权）。非软删实体 → `DeleteAsync(key, guard)`
  物理 DELETE（带戳实体附加戳谓词，与 FreeSql 语义对齐）。
- P1 例外条款不采用：P3 无条件写入，全部原子校验。

### D7 范围写裁定

- `UpdateRangeAsync`：租户实体、戳实体、或当前 scope 需要归属谓词（实体实现对应接口且
  DataScope ∈ {1,2,3}）→ `NotSupportedException`（无法逐行原子承载）；三者皆无 →
  `BulkUpdateAsync`。
- `DeleteRangeAsync(entities/predicate)`：租户实体/戳实体 → `NotSupportedException`
  （对齐 FreeSql 范围删拒绝）；否则条件写（软删 → `Set(IsDeleted/DeletionTime/DeleterId)`
  + WHERE 含 tenant+scope+live；物理 → `ExecuteDeleteAsync` + 同谓词；entities 形态
  以 `WhereIn(ID)` 收敛）。
- `InsertRangeAsync`：审计/租户盖章后 `BulkInsertAsync`（无需谓词）。

### D8 读路径数据权限（builder 形状）

`PalOrmQueryableBuilder` 的谓词链承载 scope 规则（同 D6 归属谓词形状），由仓储在构建
builder 时按 `ICurrentUser.DataScopeValue` 施加；分页 count 与会话 `CountAsync<T>(where)`
用同一谓词文本（两查询同谓词，无 OR 绕过）。旧 `IDataPermissionFilter`（IQueryable 形状）
不进入 adapter；差分等价以 EF `DataPermissionFilter` 的谓词形状为基准逐条断言。

### D9 测试落点

沿用 P2 先例：`tests/Framework/Web/CrestCreates.IntegrationTests/PalOrm/`，专属 PG
（`CREST_PALORM_TEST_PG_CONNECTION`，`cc-197-pg`），每套件独立 schema
（`palrepo_{guid}`）+ 结束清理。测试实体用 `[Table]` 声明（IntegrationTests 项目引用
SourceGen analyzer）。串行执行（一次一个套件）。

## 3. 实施步骤

| # | 步骤 | 产物/证据 |
|---|---|---|
| S1 | SourceGen crest.2 冻结 | feed 包 + SHA256 + README/中央包管理（已完成） |
| S2 | 测试实体 + 契约套件骨架 + **写路径负控 RED** | `PalOrm/TestEntities.cs`、`PalOrmWritePathScopeTests` 先红 |
| S3 | fork write-guard seam + fork 测试 + crest.3 冻结 | fork 提交、包哈希、README/中央包管理/lock 同步 |
| S4 | `PalOrmExpressionTranslator` + 翻译器单测（含 fail-closed 用例） | `Query/PalOrmExpressionTranslator.cs` |
| S5 | `PalOrmQueryableBuilder` 有界实现 + 单测 | `Query/PalOrmQueryableBuilder.cs` |
| S6 | `PalOrmRepository` 读路径（租户/软删/审计戳/分页/count） | `Repositories/PalOrmRepository.cs` |
| S7 | `PalOrmRepository` 写路径（guard 条件写；范围写裁定） | 同文件 + 负控转绿 |
| S8 | 差分/权限矩阵/负控三套件全绿 | G3 证据（终跑 19/19 + 12/12 + 3/3，含 S9 补的两条创建审计篡改负控，见 `logs/issue-197-p3/g3/README.md`） |
| S9 | 串行回归（IntegrationTests 全量、OrmProviders、Boundary）+ 文档同步 + 提交推送 + PR（Refs #197） | memory.md、CapabilityMap 注册说明（新项目：无；adapter 项目已登记） |

RED 证据（S2）固定在盖革用例：

1. `WritePath_SelfScope_TargetOwnedByOther_FailsClosed_NoDbWrite`——以 crest.2 API 直通
   `UpdateAsync(entity)`，越权行被更新为成功 → 红；guard 落地后 0 行抛
   `CrestConcurrencyException` 且 DB 无变更 → 绿。
2. `WritePath_OwnershipChangedBetweenPreloadAndWrite_ZeroAffected`——预读后并发改归属
   再写 → 写命令 0 行、DB 零越权写入。

## 4. G3 测试矩阵（fail-closed）

| 维度 | 用例（PalORM 侧，真实 PG） | 对照 |
|---|---|---|
| 读-租户 | 跨租户不可见；`GetAsync(id)` 跨租户 null | EF 语义 |
| 读-scope | Self/Org/OrgAndSub 谓词形状与 EF filter 等价 | EF filter 断言表 |
| 分页 | PageIndex/TotalCount/TotalPages/HasNext 顺序稳定；count 与页同谓词 | EF GetPaged |
| 聚合 | GetCount/Any 同谓词；LongCount | EF 语义 |
| 写-租户 | 跨租户 Update/Delete 0 行 → `CrestConcurrencyException`，DB 零变更 | EF 0 行行为 |
| 写-scope | 同租户越权（他人 CreatorId）按键写 → 0 行、仓储写入调用计数 0（入口前置拒绝时可测）+ DB 零写入 | P1 负控 (1) |
| 写-并发 | 预读后归属变更 → 0 行（P1 负控 (2)）；戳失配 → `CrestConcurrencyException` | EF 并发 |
| 写-软删 | 已删行 Update/Delete → 0 行；重复软删 0 行 | FreeSql 幂等语义 |
| 写-范围 | UpdateRange 租户/戳/scope 拒绝；DeleteRange 租户/戳拒绝；软删 predicate 范围删带谓词 | FreeSql |
| 翻译器 | 支持子集逐形态；不支持形态 `NotSupportedException`（稳定消息） | — |
| upsert | 不提供 upsert 主链入口 → NotSupported（矩阵条款） | — |

## 5. 风险与诚实边界

- P3 不新增 NativeAOT 声明；翻译器闭包求值为 JIT-verified only（D5 退出路径已记）。
- PalORM 无 DISTINCT/部分投影执行 → `Distinct`/`Select` 执行语义：投影按内存投影实现
  （JIT-only，已声明）；`Distinct` 确定性 NotSupported。
- `[Schema]` 被 PALORM011 拒绝 → 测试以 `Search Path` schema + 固定表名隔离。
- fork guard seam 属最小公共面；若 fork 评审要求不同形状，以 RED 用例为准调整，
  不扩大为通用条件写 DSL。

### 5.1 实施偏差记录（S2–S9 实际落地 vs 计划）

1. **仓储泛型 arity**（D1/D4）：实际为 `PalOrmRepository<TEntity,TKey,TProvider>`（public）
   + `PalOrmRepository<TEntity,TProvider>`（Guid 快捷），比计划的 `PalOrmRepository<TEntity,TKey>`
   多一个 provider 参数——构造需注入 concrete `PalOrmUnitOfWork<TProvider>`，装配面与
   `AddPalOrmUnitOfWork<TProvider>` 保持一致；不新增 provider 抽象。
2. **PORM-I01 守卫白名单演进**（P2 交付 -> P3 修订）：数据权限/租户/软删要求 adapter 引用
   `CrestCreates.Authorization.Abstractions`（`ICurrentUser`/`DataScope`）与
   `CrestCreates.MultiTenancy.Abstract`（`ICurrentTenant`）。二者均为纯契约层，与
   `CrestCreates.Data.EFCore` 同口径；守卫测试更名为
   `PORM_I01_Adapter_References_Only_DataAbstractions_Domain_And_Context_Abstractions`，
   继续禁止 ORM 兄弟/上层宿主引用。
3. **创建审计保全差分（S9 回归发现并修复）**：fork `UpdateAsync` 写全部非主键列（含
   `CreationTime`/`CreatorId`），EF `EfCoreRepositoryBase.PreserveCreationAudit` 则保证创建列
   不被 Update 覆盖。PalORM 侧以 `PreservePersistedCreationAuditAsync`（按主键跨过滤预读、
   还原持久值，同 EF `EnsurePersistedTenantOwnershipAsync` 的预读口径；预读不构成授权）
   对齐单实体 `UpdateAsync` 与软删路径；套件新增两条篡改负控
   （`Update_restores_persisted_creation_audit_when_submitted_values_are_forged` /
   `Soft_delete_restores_persisted_creation_audit_when_submitted_values_are_forged`）。
   范围写不需要该还原：`IAuditedEntity : IHasConcurrencyStamp`，而 D7 范围写拒绝一切戳实体。
4. **缺失行异常类型差分**（保留）：EF 预读不存在抛 `InvalidOperationException`；PalORM 条件写
   0 行统一 `CrestConcurrencyException`（均拒绝，对外「不存在或不可见」；D3 语义）。
5. **D6 有意严于 EF**（保留，测试锁定）：宿主上下文按键写只作用共享行（`IS NULL` 租户谓词，
   非共享行 0 行拒绝）；单实体软删轮换并发戳（EF 不轮换）；范围软删不轮换（D7）。
6. **PalORM 源生成器实体形状约束**（P4 输入登记）：实体不允许无 setter 属性
   （PALORM015/045）；`IHasDomainEvents.DomainEvents` 这类显式接口实现必须标 `[NotMapped]`
   （映射枚举阶段跳过），否则实体被拒绝。
7. **范围删对 tenant/stamp 实体拒绝**与 EF parity 一致（`ThrowIfTenantBatchWrite` +
   `ThrowIfBatchDeleteHasNoPerRowStamp`，`EfCoreRepositoryBase.cs:214-227`）；正向范围软删
   探针使用无 tenant/stamp 的 `PalOrmProbeSoftNote`。
8. **翻译器有界子集**：仅比较/`&&`/`||`/`!`/null 检查/`list.Contains`/`string.Equals`/实例
   `Equals`；`StartsWith` 等任意方法调用确定性 NotSupported（D5 契约内，测试改用等值谓词）。
