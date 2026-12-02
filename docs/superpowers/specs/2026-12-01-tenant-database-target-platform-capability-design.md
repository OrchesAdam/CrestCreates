# 租户数据库目标平台能力与宿主主链收口 — 架构裁定草案

日期：2026-12-01
状态：方向已获批准（用户 2026-12-01「认可，按你的做」），实现按切片推进；本文件是裁定与切片路线的唯一草案入口。
范围：框架主链（多租户、权限、EF、启动）+ SaaSHelpdesk 消费迁移。#195 Aspire AppHost / 双宿主运维接线不在本裁定内。

---

## 1. 问题陈述

SaaSHelpdesk 独立宿主多轮审查（2026-12-01 复审）发现的 P1/P2 不是独立缺陷，而是五个框架级缺口的症状：

1. **「每租户一库」不是平台能力。** 框架只暴露 `ITenantMigrationTargetGuard`
   （`src/Persistence/CrestCreates.Data.EFCore/MultiTenancy/ITenantMigrationTargetGuard.cs`），
   AGENTS 现行裁定把预约规则留给消费方。于是预约目录（`ITenantDatabaseStore`）、目标键
   （`DatabaseTargetKey`）、连接拦截器、回填、租户仓储覆写全部样例本地
   （`samples/SaaSHelpdesk/SaaSHelpdesk.EntityFrameworkCore/TenantDatabaseIsolationStore.cs`）。
   同一份预约状态有两条写路径（仓储 `UpdateAsync` 改绑 vs 迁移租约），不共享锁协议；
   连接校验是事件钩子而非生命周期所有权；权限撤权没有目标库路由。
   对应发现：连接校验失败后连接仍可用（P1）、改绑越过迁移租约（P1）、跨库撤权假成功（P1）、
   SearchPath 升级阻断、引号 schema 二次归一、停用触达不可达库、guard 双连接自阻塞（P2）。
2. **租户上下文无单一权威绑定，各层各自 fail-open。** 中间件放行空上下文、
   `PermissionChecker` 回退 token claim、DbContext 默认宿主库。能力描述符只有 `Permissions`
   （`src/Runtime/Capability/CrestCreates.Capability/CapabilityPipeline.cs:86`），没有上下文要求。
   对应发现：授权与数据访问租户分叉（P1）、GUID 大小写撤权空操作（P2）。
3. **播种/升级没有 reconciliation 契约。** insert-if-missing / 无条件 ensure 不记录操作者意图。
   对应发现：旧种子口令哈希存活（P1）、Portal V2 恢复已撤授权（P2）。
4. **启动校验没有统一管线。** 各组件在自己的构造时机校验：日志 sink 构造期建表、
   OpenIddict transport 到 `Run()` 才验、预检读 `builder.Configuration` 而 DI 读另一份、
   `PostConfigure` 可绕过校验。对应启动类 P2 全部。
5. **测试组合与正式链分叉。** Ticket fixture 手注册服务，新增构造依赖即静默击穿覆盖
   （2026-12-01 门禁 3/6）。对应 P1 Ticket 门禁回归。

结构性原因：Helpdesk 是第一个真实消费「每租户独立数据库 + 独立宿主」的样例，而主链按
「共享库 + TenantId 列过滤」假设建造。缺口没有平台归属，样例自建影子基础设施；
前几轮修复在给影子基础设施打补丁，每补一层多一条新接缝。

## 2. 裁定总则

- 把不变量收进平台，停止增长样例本地影子基础设施。
- 平台拥有协议与生命周期；provider/消费方只供方言与声明。
- 每条新执行主链同步维护 NativeAOT publish/link/run 门禁（linux-x64）或显式「未验证」声明；
  支持声明只从实际执行证据计账。
- 过渡必须明确、可删除；归档落 `99_RecycleBin/<issue-slug>/`，架构测试禁止回流。
- 不为测试方便新增生产主链不会使用的公开扩展点。

## 3. 裁定一：租户数据库目标升格为平台能力（工作流 1）

### 3.1 修订现行裁定

AGENTS 现行条文「provider 专属的预约规则……留在消费方持久化模块，端口本身不包含方言逻辑」
**被本裁定修订**：端口从「仅迁移 guard」升级为「目录 + 租约 + 受验证连接」完整协议。
修订理由：Helpdesk/ERP 已是真实消费者；消费方实现的碎片化（两条写路径、钩子式校验、
无目标路由）已证明样例吸收不了这个复杂性。方言逻辑仍不进端口。

### 3.2 目标架构

平台拥有（落点优先扩展 `CrestCreates.Data.EFCore`，新增 csproj 须过 CapabilityMap 准入）：

- **目标目录契约**：租户 → 预约目标（键 = 服务器身份|数据库|schema）的唯一权威存储端口，
  唯一变更入口。仓储改绑、迁移预约、停用释放都经同一入口，不再允许旁路写。
- **租约协议**：目录变更与迁移执行共享同一把锁（advisory lock 语义由方言端口提供）。
  租约获取/释放是平台生命周期对象，失败路径（取锁前异常、双连接借用）由平台负责，
  不交给消费方 try/catch 拼装。
- **受验证连接生命周期**：连接打开前绑定预约、打开后校验会话身份；**校验失败即废弃连接**
  （关闭/标记不可用），不允许「校验抛异常但连接仍打开」的状态存在。
  拦截器只是该生命周期的装配点，不是所有权边界。
- **目标键规范化**：唯一规范化实现（含引号 schema、SearchPath 显式化），
  消费方不得再写第二套 `DatabaseTargetKey`。

provider/消费方供给（方言端口）：

- 会话身份探针（PG：`pg_control_system().system_identifier` + `current_database()` +
  `current_schema()`；其他 provider 各自声明，未实现即「未验证」）。
- 锁函数、标识符引用规则、连接串解析。
- 宿主目录连接供给（平台不假设宿主库 provider）。

### 3.3 消费迁移与退出

- Helpdesk 的 `ITenantDatabaseStore`/`DatabaseTargetKey`/拦截器/回填/guard 改为平台目录的
  适配器或声明；样例本地实现归档至 `99_RecycleBin/`，README 记录退出路径。
- 架构测试（`tests/Boundary/CrestCreates.DependencyBoundaries.Tests`）新增守卫：
  active src/sample 不得再出现样例本地目标键/预约目录实现。
- 旧库升级：隐式 SearchPath 的既有连接提供一次性显式化升级入口（经平台目录变更入口），
  不再阻断整个宿主启动。
- 停用租户：状态迁移与目标可达性解耦——目录释放只写宿主目录，不触达租户库。

### 3.4 证据义务

- 平台目录/租约/受验证连接属新执行主链：独立 AotHost fixture 原生 publish/link/run
  （linux-x64），场景至少覆盖：改绑与迁移互斥、校验失败连接废弃、跨库目标路由、
  停用不触达租户库、引号 schema 规范化。负控独立执行且非零。
- 未跑过的 provider/RID 逐项写「未验证」，不从 PG fixture 推导。

## 4. 裁定二：能力上下文契约（工作流 2）

- 能力描述符增加上下文要求：`Host` / `Tenant` / `Anonymous` + 必需身份种类。
  生成管线在授权之前 fail-closed 绑定租户上下文与数据库目标；缺上下文即确定性拒绝，
  不再「中间件放行 + 权限层兜底 + 数据层默认宿主」三层各自 fallback。
- `PermissionChecker` 删除 token `tenantid` claim 回退；`ICurrentTenant` 是唯一真相。
  令牌 claim 只作为解析入口的输入，经既有 resolver 校验后写入上下文。
- 授权存储操作（授予/撤销/查询）经裁定一的目录路由到目标库；
  「范围校验允许跨租户」必须蕴含「存储操作能到达该租户库」，否则确定性拒绝而非凡成功。
- 授权身份规范化收口：grant 的 tenant/provider 键在写入与查询两侧使用同一规范化形式
  （GUID 大小写、空白），比较语义集中在值对象，不散落 OrdinalIgnoreCase/Ordinal 混用。
- 门户 API Key 认证选择由端点上下文契约驱动（声明式），不再靠宿主路径前缀硬编码；
  `/api/permission-grants/me` 等 provider 主体入口据此可达。

切片边界：描述符契约 + 生成管线 + PermissionChecker 回退删除为一片；
授权目标路由依赖裁定一目录，单独一片；认证选择声明化单独一片。

## 5. 裁定三：播种 provenance 与 reconciliation（工作流 3）

- 播种契约区分 **provision**（首次）与 **upgrade**（对账）。行携带来源标记
  （seeder 身份 + 版本）与「操作者已修改」事实；升级只 reconcile seeder 来源且未被
  操作者修改的行。撤权、改密是操作者意图，升级不得覆盖。
- Portal 默认授权升级（V2 类）改为：仅补齐「seeder 产生且从未被撤销」的缺行；
  已撤授权不恢复。
- bootstrap 口令：一次性强制轮换，或显式对账策略（配置哈希与存量哈希不一致时
  按策略失效旧凭据），不允许「配置换了、旧哈希继续有效」。
- 客户资格等业务不变量下沉 domain/application 共享执行核心，门户与后台入口共用，
  不在入口各写一份（此项是普通缺陷修复，不新增平台能力）。

## 6. 裁定四：宿主启动管线（工作流 4）

统一阶段契约（平台拥有，样例只声明必需配置）：

1. **绑定最终 options**（含 `PostConfigure` 之后）→ 2. **全量校验**（此阶段禁止任何
I/O 副作用：不建表、不连 broker、不迁移）→ 3. **迁移/播种** → 4. **Run**。

- 日志 sink 的 DDL（如 `AutoCreateSqlTable`）移到校验通过之后；构造期只允许纯配置绑定。
- OpenIddict 最终 transport/issuer/期限校验在阶段 2 完成，不留到 `Run()`。
- 预检与迁移/播种读同一份 DI `IConfiguration`，消除 `builder.Configuration` 分叉。
- Identity/日志 options 恢复配置重载通知与命名 options 语义（手写绑定不得丢失
  framework 绑定语义）；诊断指出配置键，不泄露凭据。
- 公共契约变更（`JwtOptions` 归档、OpenIddict/seeder 构造函数替换）在切片说明中
  显式列出破坏面与迁移指引，不静默 breaking。

## 7. 工作流 5：fixture 回归正式链（本轮已执行）

- `TicketFixtureComposition` 改为消费正式 `AddSettingManagement()` +
  `AddSettingDefinitionProvider<HelpdeskSettingDefinitionProvider>()`，仅替换持久化叶子
  （`MemorySettingRepository`、`FixtureUserRepository`）与宿主上下文/值保护 seam；
  正式注册保持完整，JIT `ValidateOnBuild` 与原生门禁同链验证。
- 证据声明绑定门禁重跑：`memory.md` 的覆盖声明随门禁结果更新，不以记忆计账。
- 后续原则：fixture 一律消费正式生成注册/模块链，只替换持久化叶子与显式 seam；
  手注册业务服务视为回归。

## 8. 切片路线与顺序

| 切片 | 内容 | 依赖 | 门禁 |
| --- | --- | --- | --- |
| S0 | fixture 回归正式链 + 门禁重跑 + 证据修正 | 无 | Ticket 6 项（含原生 publish/link/run） |
| S1 | 裁定一：目录/租约/受验证连接端口与平台实现 + 方言端口 | 本裁定批准 | 新 AotHost 原生门禁 + 边界守卫 |
| S2 | Helpdesk/ERP 消费迁移到平台目录，样例本地实现归档 | S1 | Helpdesk 集成 + 原生门禁复跑 + 归档回归测试 |
| S3 | 裁定二：描述符上下文契约 + 管线 fail-closed + 删 token 回退 | 无（可与 S1 并行） | 真实 HTTP 匿名/无权/有权/撤权/跨租户 + 原生门禁 |
| S4 | 授权目标路由 + 身份规范化收口 + 认证选择声明化 | S1、S3 | 跨库撤权真实 HTTP + 原生门禁 |
| S5 | 裁定三：播种 provenance + bootstrap 凭据策略 + 客户不变量下沉 | 无（可并行） | 升级/撤权/换密回归 |
| S6 | 裁定四：启动管线 + options 语义恢复 | 无（可并行） | 缺失/非法/有效配置启动测试 + sink DDL 时序负控 |

顺序原则：S0 最先（验证前提）；S1 需架构裁定落地后启动，是 S2/S4 的前置；
S3/S5/S6 可并行。每片独立可验收，过渡双轨必须标明退出路径。

## 9. 边界与非目标

- 不新增 ORM 支持声明；PG 之外的 provider 方言未实现即「未验证」。
- #195 Aspire AppHost、资源映射、双宿主验收、运维接线不在本裁定。
- 原生链 pinned-scope 依赖（`UsePinnedScopeServiceProvider`，NativeAOT `Build()` exit 134）
  独立跟进（任务 #55），不在本裁定切片内，但 S1/S3 的原生门禁受其约束，声明须如实。
- 通用 EF 组件的 provider 方言越界（`EfCoreTenantInitializationStore` 固定双引号）
  随 S1 方言端口一并收口，不单独开第二套「迁移前检查」。
- 客户资格校验、分类 ancestry 等领域不变量属普通缺陷修复，随 S5 下沉，不新增平台能力。

## 10. 风险

- S1/S3/S4 动正式主链（多租户、权限、生成管线），每片必须同步维护既有 AOT 门禁，
  不得以「trimming-friendly」替代原生执行证据。
- 目录协议升级期间 Helpdesk 存在短期双轨（样例适配器 → 平台目录），
  适配器必须可删除，S2 验收即删除。
- 公共契约破坏面（options 绑定、构造函数、归档类型）须在切片说明显式列出。