# S1 附篇：租户数据库目标目录 / 租约 / 受验证连接 — 协议设计

日期：2026-12-01
父文档：`2026-12-01-tenant-database-target-platform-capability-design.md`（裁定一，已批准）
状态：S1 实现入口。S2（消费迁移）与 S4（授权目标路由）依赖本片端口。

---

## 1. 落点与依赖边界

平台协议核心落独立项目 `src/Persistence/CrestCreates.Data.TenantTarget/`，命名空间
`CrestCreates.Data.TenantTarget`，只消费关系原语（`DbConnection`/`DbTransaction`/连接串），
**不引用 EF Core 或任何 ORM provider 包**。这是原语边界裁定的编译期强制：原生门禁的编译图
不能拉入 EF Core 的反射/动态代码路径（IL2026/IL3050，migrations 不支持 NativeAOT）。
项目已在 CapabilityMap §3 登记准入。方言与目录实现由消费方供给，平台不内置方言。

- `CrestCreates.Data.EFCore` 单向引用本项目，提供两个薄转发适配器（JIT 覆盖，不进原生图）：
  - `EfCoreTenantMigrationTargetGuard : ITenantMigrationTargetGuard`：从 `DbContext` 提取
    连接串与 `DbConnection`，转发到平台 `TenantDatabaseTargetGuard` 的原语入口。
  - `TenantDatabaseConnectionInterceptor : DbConnectionInterceptor`：把 EF 的
    opening/opened 拦截事件转发到平台 `TenantDatabaseConnectionProtocol`。
- 现有 `ITenantMigrationTargetGuard` 端口形状不变（`EfCoreTenantSchemaMigrator` 与
  `HelpdeskTenantPermissionUpgrade` 经 `IEnumerable<ITenantMigrationTargetGuard>` 消费）；
  S2 把消费方注册从样例 guard 切到平台适配器。
- 依赖方向不变：Persistence 不引用 Runtime 具体实现；Runtime 不引用 ORM provider。

## 2. 契约

**原语边界（架构裁定）**：平台协议核心只消费关系原语（`DbConnection`/`DbTransaction`/连接串），
不触发 EF Core 内部服务。EF Core 本身无 NativeAOT 执行证据（既有原生 PG 门禁均为裸 Npgsql），
因此 `ITenantMigrationTargetGuard` 的 `DbContext` 入口仅做转发（JIT 覆盖），原生门禁直接消费
原语重载。目录适配器/方言由消费方供给，可用 EF 或裸 SQL 实现，平台不假设。

### 2.1 目标记录

```csharp
public sealed record TenantDatabaseTarget(
    Guid TenantId, string Name, string? ConnectionString, string? Key, bool IsActive);
```

与现行样例记录同形；S2 归档样例本地记录，消费方改用平台记录。

### 2.2 目录端口（唯一权威存储 + 唯一变更入口）

```csharp
public interface ITenantDatabaseTargetDirectory
{
    Task<TenantDatabaseTarget?> GetTargetAsync(Guid tenantId, CancellationToken ct = default);
    Task<TenantDatabaseTarget?> ReadAsync(DbConnection directoryConnection, Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(CancellationToken ct = default);
    Task<string> ReserveAsync(Guid tenantId, string connectionString, CancellationToken ct = default);
}
```

协议不变量（实现必须满足，S2 架构守卫断言）：

1. **`ReserveAsync` 是唯一变更入口。** 仓储改绑、激活预约、回填都经它；禁止旁路写
   shadow 键（现行 `HelpdeskTenantRepository.SetDatabaseTargetAsync` 直写是 P1 改绑越租约的根因）。
2. **同一把锁。** `ReserveAsync` 与迁移租约共享方言目录锁（PG：advisory xact lock）。
   改绑与迁移因此互斥；改绑在锁内合法（旧键非空且不同 ⇒ 更新预约），冲突他租户 ⇒ 拒绝。
3. **单连接读取。** `ReadAsync(directoryConnection, …)` 在调用方已持锁的目录连接上读取，
   guard 不再借第二条宿主连接（消除单槽池自阻塞）。`GetTargetAsync` 是独立只读入口
   （拦截器开连接前用），实现自管上下文，租户帧内须按宿主目标读（SuppressFlow + 独立 scope，
   消费方适配器职责）。
4. **停用不释放。** 预约是粘性事实：停用租户保留原目标键（现行语义），释放只写宿主目录、
   不触达租户库；S1 不提供隐式释放入口。
5. 目标键规范化唯一实现：结构键 `host|port|database|schema`（开前绑定用）与受管键
   `system_identity|database|schema`（权威预约用）都由方言端口产出，消费方不得再写第二套。

### 2.3 方言端口（消费方/provider 供给）

```csharp
public interface ITenantDatabaseDialect
{
    string CreateStructuralKey(string connectionString);
    string NormalizeSchema(string schema);
    Task<string> ResolveManagedTargetAsync(string connectionString, CancellationToken ct = default);
    Task AcquireDirectoryLockAsync(DbConnection directoryConnection, CancellationToken ct = default);
    Task<string> ReadSessionIdentityAsync(DbConnection connection, CancellationToken ct = default);
    string ReadSessionIdentity(DbConnection connection);
}
```

PG 映射（S2 由样例 `DatabaseTargetKey` + guard SQL 迁入消费方方言类）：
`CreateStructuralKey` = NpgsqlConnectionStringBuilder host|port|db|显式 schema；
`NormalizeSchema` = 引号保留大小写/去引号转义，否则小写（修复引号 schema 二次归一）；
`ResolveManagedTargetAsync` = maintenance 库 `pg_control_system().system_identifier`；
`AcquireDirectoryLockAsync` = `pg_advisory_xact_lock(hashtext(<目录锁名>))`；
`ReadSessionIdentity[Async]` = 真实会话 `system_identifier|current_database()|current_schema()`。
**会话 schema 取原值**：`current_schema()` 返回权威实际名（无引号），不得再做 NormalizeSchema
二次归一（否则引号混合大小写 schema 被二次折叠，预约匹配失败——审查 P2 缺陷的根因）；
归一只作用于 SearchPath 配置解析（引号保留、未引号折叠）。
其他 provider 未实现即「未验证」，不从 PG 推导。

### 2.4 目录连接工厂

```csharp
public interface ITenantDatabaseDirectoryContextFactory
{
    DbConnection CreateConnection();
}
```

消费方实现：宿主目标连接、独立 scope、`ExecutionContext.SuppressFlow()`（不继承调用方租户帧
与 UoW 连接）。平台 guard/拦截器不假设宿主 provider，也不触发 EF 服务。

## 3. 平台生命周期实现

### 3.1 `TenantDatabaseTargetGuard : ITenantMigrationTargetGuard`

构造依赖：目录端口 + 方言 + 连接工厂。`AcquireAsync` 协议（原语核心；`DbContext` 入口仅提取
连接串与连接后转发）：

1. `factory.CreateConnection()` 得目录连接并打开；**try 边界从取锁前开始**（修复现行 lock/transaction
   在 try 外、失败跳过清理）。
2. 目录连接上 `BeginTransactionAsync` → `dialect.AcquireDirectoryLockAsync`（同一连接）。
3. `directory.ReadAsync(同一连接, tenantId)` 读预约；缺预约/空键 ⇒ 拒绝。
4. 目标上下文连接串结构键 == 预约连接串结构键（`dialect.CreateStructuralKey`），否则拒绝。
5. 打开目标连接（仅当未开，记录所有权）→ `dialect.ReadSessionIdentityAsync` == 预约键，
   否则拒绝。
6. 成功返回租约（`IAsyncDisposable`）；**任何失败路径**：关闭本处打开的目标连接 →
   释放事务 → 释放目录连接 → 抛出。

租约释放顺序：事务（释放 advisory 锁）→ 目录连接 → 关闭自有目标连接。

### 3.2 `TenantDatabaseConnectionProtocol`（抽象基类，平台拥有生命周期）

构造依赖：目录端口 + 方言。消费方派生并实现唯一钩子：

```csharp
protected abstract bool TryResolveTenant(string connectionString, out Guid tenantId);
```

（宿主连接/宿主租户/空租户上下文的跳过判断归消费方——含 `SeedIdentity:TenantId` 名称例外。）

平台基类协议（同步/异步四路同构）：

- `OnOpening[Async]`：`TryResolveTenant` 命中 ⇒ `directory.GetTargetAsync` 读预约 ⇒
  平台 `ValidateReservation`（缺预约/缺连接/结构键不符/空键/**database+schema 结构绑定不符**
  一律开前拒绝）⇒ 预约键按连接实例存入 `ConditionalWeakTable`。
- `OnOpened[Async]`：取出并移除待验证键 ⇒ `dialect.ReadSessionIdentity[Async]`
  比对 ⇒ **任何失败（失配、查询异常、取消）先 `connection.Close()` 再抛出**。
  关闭使后续操作重新走 Opening/Opened，杜绝「校验失败但连接仍打开、后续查询跳过拦截器」
  的 P1 泄漏。`Close` 而非 `Dispose`：连接所有权归 EF/池，平台只使其失效。

### 3.3 键布局助手

`TenantDatabaseTargetKey.DatabaseSchemaOf(key)`：取键末两段（database|schema），
供开前结构绑定。键格式由方言保证，助手不做方言假设。

## 4. 测试与证据计划

### 4.1 JIT 协议套件（S1 出口，落 `tests/Persistence/CrestCreates.OrmProviders.Tests`）

用 EF Core Sqlite（真实 `DbConnection`/事务，无需 PG）+ 脚本化方言 + 内存目录适配器：

1. 租约与改绑互斥：脚本锁记录持有窗口，`ReserveAsync` 在锁持有期等待/串行。
2. **开后失配 ⇒ 连接被关闭**（同步与异步各一）：脚本方言返回错误会话身份，断言抛出后
   `connection.State == Closed`，再次打开重新触发校验。
3. 开后查询异常/取消 ⇒ 同样关闭（负控）。
4. guard 单目录连接：工厂计数 == 1；取锁失败 ⇒ 目录上下文已释放、目标连接未泄漏。
5. 开前结构绑定拒绝：改连接串未重新预约 ⇒ Opening 即拒，Opened 不执行。
6. 引号 schema：脚本方言 `NormalizeSchema` 保留大小写，结构键与受管键一致（修复二次归一）。
7. 停用不触达租户库：目录适配器停用路径零目标连接打开。

### 4.2 原生门禁（S1 出口，新增 AotFixture）

新增 `tests/Persistence/CrestCreates.Data.TenantTarget.AotHost` + `.AotFixture.Tests`（须 CapabilityMap
准入 + slnx 登记）：真实 Npgsql + 一次性隔离 PG16，原生 publish/link/run（linux-x64）覆盖
§4.1 的 2/4/5/6 真实会话版本 + 逐场景 sentinel + 独立负控（失配不关闭、旁路改绑、双连接借用
各一条。每条须输出对应控制标记并以 1 退出，且无任何成功场景 sentinel）。**本片 JIT 先行；原生 fixture 与准入随 S1 实现批次提交，
未跑前不得声明 NativeAOT-verified。**

### 4.3 S2 消费迁移（后续切片，本片不做）

Helpdesk `TenantDatabaseIsolationStore` → 目录适配器；`DatabaseTargetKey` → PG 方言类；
`TenantDatabaseReservationInterceptor` → 派生平台 `TenantDatabaseConnectionProtocol`；
`HelpdeskTenantMigrationTargetGuard` → 注册平台 `EfCoreTenantMigrationTargetGuard`；
`HelpdeskTenantRepository` 改绑改经 `ReserveAsync`。
样例本地实现归档 `99_RecycleBin/`；边界守卫禁止 active src/sample 再出现本地目标键/目录实现。

## 5. 非目标

- 跨库授权路由（S4）、上下文契约（S3）、播种 provenance（S5）、启动管线（S6）。
- `EfCoreTenantInitializationStore` 的 MySQL 引号越界是独立普通缺陷，随方言端口落地后
  以 provider 安全 SQL 修复，不在本片平台协议内。
- 不承诺跨宿主目录分布式协调；不替代共享库行级 TenantId 隔离。