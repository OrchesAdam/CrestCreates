# EnterpriseManagement P0 决策记录

- 日期：2026-12-11
- 状态：P0 完成；P1 完成（P1.1 组织管理面、P1.2 双租户与权限矩阵、P1.3 数据范围示例侧过滤、P1.4 资源 ACL/ABAC、P1.5 权限管理 UI 升级、P1.6 PalORM 新模块脚手架）；P2 完成（P2.1 MES 生产执行闭环、P2.2 CRM 闭环、P2.3 OA 审批闭环、P2.4 模块事件收口）
- 前置分析：`samples/EnterpriseManagement` 现状盘点 + 框架权限/Agent 能力调研（会话内结论）
- 本文件是后续切片的唯一决策入口；与历史设计 `docs/superpowers/specs/2026-11-18-erp-sample-system-design.md`（旧名 ErpManagement）不冲突，后者保留为历史记录。

## 1. 决策（维护者拍板 2026-12-11）

| # | 决策项 | 结论 |
|---|---|---|
| D1 | 命名 | 一次性重命名 `ErpManagement → EnterpriseManagement`（项目/命名空间/程序集/目录/部署/测试全量；业务模块名 ERP 与其权限名保持不变） |
| D2 | 数据范围执行 | **示例侧强制过滤**：业务查询服务调用 `IDataPermissionRuntime`，框架 `DefaultDataFilterContext` 的空实现不改；框架缺口记录在案，后续按需升级 |
| D3 | Agent Runtime | **框架最小实现**（`CrestCreates.Platform.Agent` 从占位变为实现）：会话/运行/审批 REST + SSE；UI 与业务工具目录留在示例 |
| D4 | 业务深度 | 维持当前深度口径：每域一条闭环 + 代表性高级特性，不做全量商业 ERP |
| D5 | ORM | 除非模块强依赖 EF，否则默认切 PalORM；分类见 §3 |
| D6 | 多租户演示 | 种子增加第二个租户，用于隔离演示与跨租户拒绝验收 |

## 2. 重命名执行（D1）

- 范围：`samples/ErpManagement → samples/EnterpriseManagement`；7 个后端项目 + 测试项目 + 前端目录 `erp-web → em-web`；三个解决方案文件；`README.md`、`.dockerignore`、`infra/README.md`、`CapabilityMap.md`、CI 注释；受影响框架测试（IntegrationTests / DependencyBoundaries）的类型与项目引用；数据库名/日志文件名 `erpmanagement → enterprisemanagement`。
- 保留：`Erp` 业务标识（权限组/权限名、`ErpPermissions` 等类名、`crest_erp_runtime` schema、`Erp:Runtime:*` 配置键、RabbitMQ vhost/用户 `erp`、`erp-low-stock-scan` 作业名、采购/销售经理角色名）。
- 历史文档不改写：`docs/review/**`、`docs/superpowers/specs/**` 保留旧名作为历史证据。
- 生成物：重命名后清理示例与受影响测试项目的 `obj/bin`，由生成器重新产出（含 `GeneratedAppServiceHttpActivation_EnterpriseManagement_002EApplication`）。

## 3. ORM 归类（D5）

### 3.1 EF 保留（框架绑定）

- 宿主目录与身份链：`EnterpriseManagementDbContext`（全模型）/`EnterpriseManagementTenantDbContext`（业务-only 租户 schema）、用户/角色/授权/租户/Setting/Feature/OpenIddict、EF 迁移。
- 理由：框架身份与权限内核当前以 EF 宿主目录为正式路径；替换属框架级改造，不在本轨道。

### 3.2 PalORM 默认（新业务模块）

- 适用：OA、CRM、MES 新增业务实体与服务；优先 Generated CRUD（`GeneratedCrud.PalOrmFixture` 形状）与有界仓储（`PalOrmRepository`）。
- 约束（已核实）：
  - `GetQueryable`/`GetQueryableUnfiltered` 确定性 `NotSupportedException`；查询走有界 typed query / queryable builder。
  - PalORM 适配层不含迁移/DDL；业务 DDL 用**显式版本化 SQL 脚本**（对应 #197 P5 I08），示例侧提供脚本应用与校验。
  - 仓储必须运行在 `PalOrmUnitOfWork<PostgreSqlProvider>` 活动事务内；Outbox 原子组合经 lease + `IPalOrmTransactionBorrower`（P5 D5）。
  - 单一 Provider per UoW scope：跨模块写入走 Capability/事件边界，不做 EF×PalORM 共享事务。
- 证据：`PalOrmRepository` 有界契约；`PalOrmUnitOfWorkServiceCollectionExtensions` 事务借用注释；本地 PalORM 契约测试 76/76（PG16 `cc-197-pg`）。

### 3.3 ERP 现有模块（强 EF 依赖，暂不切换）

- 证据：8 个聚合仓储使用 `Include`；4 处应用服务使用 `GetQueryable`（Dashboard、LowStockQuery、PurchaseRequisition、StorageLocation）；租户 schema 依赖 EF 迁移；Outbox 追加绑定 EF `DbContext` 事务；宿主目录同库全模型。
- 处理：本阶段保留 EF；在 P2 之后设独立切片评估 ERP→PalORM（聚合查询重写、业务 DDL 脚本化、PalORM Outbox 借用、迁移切换），不急在本阶段引入双迁移体系。
- 目标态：业务模块统一 PalORM；EF 仅保留框架宿主目录与身份链。

### 3.4 运行时持久化

- HumanTask/Workflow/Agent 执行/Outbox 投递：既有 PostgreSQL 直连实现，不涉及 EF 或 PalORM，保持现状。

## 4. 基线验证

| 检查 | 命令/环境 | 结果 |
|---|---|---|
| 重命名前构建 | `dotnet build samples/ErpManagement/tests/ErpManagement.Tests` | exit 0 |
| 重命名前单测 | `dotnet test ...ErpManagement.Tests` | 11/11 |
| 重命名后构建 | `dotnet build samples/EnterpriseManagement/tests/EnterpriseManagement.Tests` | 0 警告 0 错误 |
| 重命名后单测 | `dotnet test ...EnterpriseManagement.Tests` | 11/11 |
| 集成测试（非 PalORM） | `CrestCreates.IntegrationTests`，排除 HealthConnectivity，`xUnit.MaxParallelThreads=1` | 101/101 |
| 集成测试（PalORM） | 追加 `CREST_PALORM_TEST_PG_CONNECTION`（cc-197-pg:38645） | 76/76 |
| 边界守卫（全量） | `CrestCreates.DependencyBoundaries.Tests`（`CREST_RUNTIME_PG_CONNECTION`） | 329/333；4 条失败均为 Control Plane evidence-ledger 门禁（需先运行 DescriptorDraft/Organization/PostgreSql/AotFixture 证据套件），测试源码不含示例引用，与重命名无关 |
| 边界守卫（重命名影响类） | Accountability / OpenIddictSeedClosure / ResourceAuthorization | 38/38 |
| 全量解决方案 | `dotnet build CrestCreates.slnx` | 0 错误，27 条既有警告，exit=0 |

重命名规模：216 个文件内容对称替换（1476 insertions / 1476 deletions）+ 目录/项目文件移动；重复执行 `git grep -i erpmanagement` 在活动文件为零命中。

环境：SDK 11.0.100；长驻 `crest-test-pg16` + `crest-test-rabbitmq`；PalORM 套件使用 `cc-197-pg`。

## 5. MVP 范围（D4）

| 模块 | 闭环 | 备注 |
|---|---|---|
| 平台中心 | 租户/用户/角色/权限目录/授予/ACL/组织/数据范围/参数/功能/审计/任务 | 组织与数据范围为本轮新增接线 |
| OA | 公告、请假、报销、通用审批、待办中心 | 审批走 HumanTask |
| CRM | 线索→商机→报价→合同→销售订单；客户 360；负责人 | 客户/合同作为 ACL/ABAC 演示资源 |
| ERP | 现有主链（采购/库存/销售/生产/财务） | 暂保留 EF（§3.3） |
| MES | 生产订单、工单、工序报工、质检、领料、设备 | 新模块 PalORM 默认 |
| 集成 | MES/CRM API Key、RabbitMQ Outbox、Agent 工具、MCP 投影 | MCP 传输托管为后续可选项 |

非目标：总账/税务、HR 全模块、PLM、深度 WMS、BI 引擎、移动端、多语言。

## 6. 演示矩阵（P1/P3 验收口径）

### 6.1 权限精细化

1. 双租户隔离 + 宿主/租户管理员边界 + 跨租户拒绝；
2. 角色矩阵（10+ 角色）、用户直授、`ExpiresAt` 临时授权、撤销即时生效、effective 解释；
3. 组织树/岗位/成员 + 数据范围（Self/本组织/及下级/All/None），列人与详情一致；
4. 资源 ACL（客户/合同）：User Allow / User Deny 优先，ACL 管理 UI；
5. ABAC：折扣阈值/信用等级策略 + HumanTask 审批链；
6. Agent 工具权限：用户身份代理、角色白名单、预算、跨租户拒绝；
7. 审计：授予/撤销/拒绝/超管旁路/Agent 调用留痕。

### 6.2 Agent 协同

1. 模块 Copilot（CRM/ERP/MES/OA 侧栏对话，工具调用带记录引用）；
2. 高风险写工具→HumanTask→挂起→批准后恢复，Agent 禁止自批；
3. 主动协同（低库存扫描→起草请购→人审→提交）；
4. 跨模块任务（订单交付风险：CRM+ERP+MES 查询→OA 草稿）；
5. 记忆与审计（Agent.Memory + Accountability）；
6. 脚本化模型执行器保证 e2e 确定性；实时模型 opt-in。

## 7. 风险

- PalORM 生产资质（#197 P6）仍在推进；新模块会暴露边界缺口，按"框架缺口优先修复并有测试"处理。
- Agent Runtime 的挂起/恢复/幂等/预算属新增边界，需守卫测试与失败语义。
- 数据范围采用示例侧强制过滤，若后续框架级过滤立项，需迁移示例查询。
- ERP→PalORM 的独立切片会触及迁移/Outbox/聚合查询，需单独设计评审。

## 8. 下一步（P1）

1. 平台中心：组织内核接线（PG store + HTTP + UI + 种子）、数据范围示例侧过滤、ACL/ABAC 业务资源声明、权限管理 UI 升级；
2. 双租户种子与权限验收矩阵（匿名/拒绝/允许/撤销/跨租户/过期）；
3. 新模块脚手架：PalORM 实体映射、版本化 SQL、UoW 注册、模块种子；
4. Agent Runtime 框架切片设计（D3）与工具目录草案。

## 9. P1 进展

### P1.1 组织管理面（2026-12-12 完成）

- 框架：`IOrganizationAppService` + `OrganizationAppService`（部门/岗位/成员/用户组织上下文）、权限 `OrganizationManagement.Read/Manage`、HTTP 投影 `api/organization`；`AddCrestWeb` 注册组织内核与管理面；PG 参考数据存储经 `AddCrestCreatesPostgreSqlControlPlaneAndReferenceDataPersistence()` 接入宿主运行时 schema。
- 示例：组织种子（9 部门 / 10 岗位 / 采购与销售经理成员关系）、`WebModule` 先应用运行时迁移再执行 EF 迁移与种子、`em-web` 组织架构页（树 + 岗位 + 成员）。
- 证据：Application 449/449、Web 184/184、DependencyBoundary 43/43、IntegrationTests 102/102（含新增 `OrganizationManagementHttpTests`：匿名拒绝、权限拒绝、CRUD、循环拒绝、主归属切换、移除）、前端 `npm run build` 通过、全量解决方案构建 0 错误（exit=0）。

### P1.2 双租户种子与权限验收矩阵（2026-12-12 完成）

- 种子（D6）：第二租户 `tenant-b`（示例租户 B）带独立组织树（`b-dept-hq/sales/service`、3 岗位）、`tenant-admin` 角色与非超管用户 `tenant-b-admin`；角色授权走与主租户相同的 provenance 对账（运营撤销在重启后保持），覆盖平台管理读/写与 ERP 只读。共享库形态下直接落库并标记 `Initialized`；官方租户创建/引导管线由 HTTP 验收覆盖。
- 配置键：`SeedIdentity:SecondaryTenantName` / `SecondaryTenantAdminUserName` / `SecondaryTenantAdminEmail`（appsettings）；密码键 `SecondaryTenantAdminPassword`（仅示例缺省值 `TenantBAdmin#2026`）。
- 验收矩阵（`PermissionAcceptanceHttpTests`，走真实路由/租户解析/认证/能力投影）：
  - 匿名拒绝；无授权用户 403；
  - 用户直授 → 立即允许（`/me` 同步可见）；撤销 → 立即 403（评估缓存失效）；
  - 过期：创建即过期被 400 fail-closed 拒绝；2 秒短时授权在用期间允许、到期后即时 403，且 `/me` 与授权列表均不再返回；
  - 双租户：官方创建管线 + bootstrap 非超管 admin 初始零权限；A 租户看不到 B 的组织数据；超管旁路可跨租户检视；B 令牌进入 A 上下文 403；跨租户授权目标双向拒绝（B 管理员改 A 用户、A 管理员写 B 范围）均 400。
- 证据：IntegrationTests 非 PalORM 104/104（新增 2）、PalORM 76/76、示例单测 11/11、全量解决方案构建 0 错误（exit=0）。

### P1.3 数据范围示例侧强制过滤（2026-12-12 完成）

- 锚点：`Customer` 增加 `OwnerUserId`（目录用户 GUID 文本）与 `OrganizationUnitId`；宿主与租户 schema 各生成一条 EF 迁移（`20261212100353` / `20261212100900`，仅两列）；P0 重命名遗留的 `ErpManagementDbContextModelSnapshot.cs` 为重复类，已移入 `99_RecycleBin/`，保留 EF 新生成的 `EnterpriseManagementDbContextModelSnapshot.cs`。
- 示例侧执行（D2）：`CustomerAppService.ApplyDataPermissionFilterAsync` 调用 `IDataPermissionRuntime.ResolveScopeAsync(Resource=Customer, Action=Read)`，经 `BuildFilter` 将 owner/org/tenant 规则翻译为 EF 谓词，列表与详情共用同一过滤；`IsDenied` 直接 403；`All` 仅保留租户规则；超管按身份事实旁路；认证提供方主体（CRM API Key）保持集成行为；创建时自动写入 owner 与主组织。
- 种子与规则：租户级规则 `Customer.Read → OwnOrganizationAndDescendants`（PG 规则存储）；`sales-rep` 角色（Customer.Get/Search）与 `erp-sales-east` / `erp-sales-south` 演示用户分别绑定华东/华南大区；`CUS-001` / `CUS-002` 落 owner 与组织。
- 验收（`CustomerDataScopeHttpTests`）：华东代表仅见 CUS-001；华南仅见 CUS-002；销售部（及下级）双见；无主组织用户 403（None fail-closed）；详情与列表一致（跨范围 404）；超管双见。
- 框架缺口记录：框架 `DefaultDataFilterContext` 空实现不改，未做框架级全局过滤；后续如需统一过滤按立项处理（D2）。
- 证据：IntegrationTests 非 PalORM 105/105（新增 1）、PalORM 76/76、示例单测 11/11、全量解决方案构建 0 错误（exit=0）。

### P1.4 资源 ACL 与 ABAC（2026-12-12 完成）

- 资源声明（示例首个 `IResourceAuthorizationDefinitionProvider`）：`Customer` → `Acl` 模式；`SalesOrder` → `Policy` 模式，为 `SalesOrder.Submit` 绑定 `SalesOrderCreditPolicy` 与 `SalesOrderCreditAttributeProvider`。
- ACL 强制（L2）：`CustomerAppService.Update/Delete` 调用 `IResourceAuthorizationService`；无 ACL 行拒绝，角色 Allow 放行，匹配的用户 Deny 覆盖角色 Allow；移除行即时生效；超管按身份事实旁路。管理面复用既有 `api/resource-acls/entries`（User/Role、Allow/Deny、按资源清理）。
- ABAC 强制（L3）：`SalesOrder.Submit` 调用内核；属性快照 = 订单总额 + 客户信用额度；超额 Deny、快照缺失 fail-closed；信用内订单继续走既有金额阈值 HumanTask 审批链（示例口径仅比较信用额度，未计未结应收）。
- 验收（`ResourceAclAbacHttpTests`）：ACL 全链路（无行 403 → 角色 Allow 200 → 用户 Deny 403 → 移除 Deny 恢复 → 移除 Allow 403）；ABAC（超额提交 403 且订单保持 Draft；信用内提交 200 自动批准）。
- ACL 管理 UI 归入 P1.5（权限管理 UI 升级），后端管理面已可用。
- 架构守卫：RES07 策略/属性提供者消费白名单纳入示例声明文件（组合期实现；内核禁止运行时注册与程序集扫描的断言不变）。
- 证据：IntegrationTests 非 PalORM 107/107（新增 2）、PalORM 76/76、示例单测 11/11、资源授权架构守卫 7/7、全量解决方案构建 0 错误（exit=0）。

### P1.5 权限管理 UI 升级（2026-12-12 完成）

- 权限授予页重写（`em-web/src/pages/system/PermissionsPage.tsx`）：用户/角色切换（角色按名称选择）；授权列表（权限/范围/到期/撤销）；授予弹窗按权限目录分组选择、Global/Tenant 范围、可选到期时间（转 UTC ISO）；"有效权限解释"卡片按目录分组树展示，并附来源表（直接授予 / 各角色来源 / 结合全局与提供方的剩余项），来源经 `/api/users/{id}/roles` 与 `/api/permission-grants/role/{name}` 逐角色展开。
- 资源 ACL 管理面板（`em-web/src/components/CustomerAclPanel.tsx`）：客户列表行操作"访问控制"打开弹窗，列出 `Customer` 资源的 ACL 行（权限/主体解析名称/效果），支持新增（User/Role、Allow/Deny、`Customer.Update|Delete`）、单行移除与按资源清空；入口受 `PermissionManagement.Read`、写操作受 `PermissionManagement.Manage` 控制。接入 `CustomerList` 的 `rowActions`。
- 浏览器实测（Playwright + 真实宿主 `em_p15_ui`，Chromium headless，https 自签证书忽略校验）：admin 登录 → 权限授予页选择 `erp-sales-east`，有效权限解释显示 `Customer.Get`/`Customer.Search`，来源表显示角色 `sales-rep`；客户页对 `CUS-001` 新增 `Customer.Update / 用户 / erp-sales-east / Allow` 行并即时回显，移除后回到空态；全程无页面异常，截图核对渲染。前端 `tsc -b && vite build` 通过。
- 清理与回归：停宿主、删除 `em_p15_ui`；IntegrationTests 非 PalORM 107/107、PalORM 76/76、示例单测 11/11、全量解决方案构建 0 错误（10 条既有 NU1608 警告，来自 Roslyn Workspaces 版本约束，与本次改动无关）、`git diff --check` 通过。

### P1.6 PalORM 新模块脚手架（2026-12-12 完成）

- 模块落点：MES 首个聚合 `MesProductionOrder`（`EnterpriseManagement.Domain/Mes/`，命名空间归 `Domain.Entities` 以复用 DTO 生成约定），Domain 保持 ORM-free；枚举 `MesProductionOrderStatus` 带 `JsonStringEnumConverter`。
- 实体映射：新增 `EnterpriseManagement.Persistence.PalORM` 项目，以 `CrestPalOrmMapping` 外部映射声明（crest.4）绑定 `mes_production_orders`；PalORM 源生成器在该程序集产出映射物化；有界仓储 `MesProductionOrderStore` 直映泛型 `PalOrmRepository<MesProductionOrder, Guid, PostgreSqlProvider>`，不暴露 IQueryable、无自治会话回退（PORM-I02）。
- 版本化 SQL：`samples/EnterpriseManagement/scripts/sql/mes_production_orders_v1.sql`（幂等建表 + 租户内单号唯一/计划开始索引）；随宿主产物分发（`scripts/sql/`）；`Mes:ApplySchema=true` 时示例宿主代为应用（含建 schema），缺省关闭（PORM-I08：生产 DDL 不随启动）；启动期经 `DataSession.ValidateSchemaAsync<MesProductionOrder>` 校验映射与实表逐列一致，缺表即 fail-fast。
- UoW 注册与事务边界：`MesPalOrmModule`（`[CrestModule(typeof(WebModule), Order = 10)]`）注册 `AddPalOrmUnitOfWork<PostgreSqlProvider>`（EF 仍是宿主显式默认 Provider）；应用服务每个操作显式开启 `UnitOfWorkOptions { Provider = OrmProvider.PalORM }` 帧；EF 与 PalORM 不共享事务（跨模块写后续走 Capability/事件边界）。连接：`Mes:ConnectionString`（缺省 `ConnectionStrings:Default`）+ `Mes:Schema`（缺省 `crest_mes_business`），`SearchPath` 定位业务 schema。
- 模块种子：宿主主租户（`SeedIdentity:TenantId`）幂等写入 `MES-PO-0001` / `MES-PO-0002`；租户身份经 EF 宿主目录解析后 `ICurrentTenant.SetTenantId` 进入 PalORM 帧。
- 权限与 HTTP：新权限组 `MesProduction`（`MesProductionOrder.Create/Get/Search/Update/Delete`），`MesPermissionDefinitionProvider` 注册；`IMesProductionOrderAppService` 显式投影 `api/mes-production-orders`（POST 创建、GET all、GET {id}、PUT {id}、DELETE {id} 带 If-Match）；应用服务内双重权限校验、缺失资源 404、并发戳由仓储条件写轮换。
- 验收（`MesProductionOrdersHttpTests`）：种子行可见；无授权用户 403 → 授予后 CRUD 全链路（创建/详情/更新换戳/If-Match 删除/删除后 404，审计盖戳与 CreatorId 断言）；租户隔离双向（tenant-b 管理员只见自身行，宿主种子行不跨租户，宿主视图不含 tenant-b 行）。
- 运行配置：`appsettings.json` 显式 `Mes.Enabled=false`（缺省关闭）；`appsettings.Development.json` 开启 `Enabled/ApplySchema` 供本地演示；集成夹具为每个隔离库追加 `_mes` schema 并以 `Mes:ApplySchema=true` 走宿主自应用路径。
- 已知边界（记录在案）：PalORM 业务库当前单连接（行级租户过滤），租户隔离库未路由到 PalORM；Outbox 原子组合（lease + `IPalOrmTransactionBorrower`）已在 P2.4 接入（MES/CRM 集成事件）；本切片不含 MES 前端页面（P2）。
- 证据：IntegrationTests 非 PalORM 109/109（新增 2）、PalORM 76/76、示例单测 11/11、DependencyBoundaries 331/333（2 条失败为既有 Control Plane 证据台账门禁，需先运行证据套件；无新增违例）、全量解决方案构建 0 错误（10 条既有 NU1608 警告）、`git diff --check` 通过；运行冒烟（`em_p16_smoke` 临时宿主）验证列表/创建/更新/删除与建表列集合。

## 10. P2 规划与进展

P2 承接 §5 MVP 口径（每域一条闭环 + 代表性高级特性），按模块切片推进：

| 切片 | 范围 | 状态 |
|---|---|---|
| P2.1 | MES 生产执行闭环：生产订单→工单→报工→完工（PalORM）+ MES 前端页 | 完成（2026-12-12） |
| P2.2 | CRM 闭环：线索→商机→报价→合同 + 客户 360 + 负责人（PalORM） | 完成（2026-12-14） |
| P2.3 | OA 闭环：公告/请假/报销/通用审批 + 待办中心（HumanTask 承载） | 完成（2026-12-14） |
| P2.4 | 模块事件收口：MES/CRM 集成事件经 Outbox 组合（lease + borrower） | 完成（2026-12-14） |

### P2.1 MES 生产执行闭环（2026-12-12 完成）

- 领域：新增 `MesWorkOrder`（工单：工序编码/名称、计划/已报/合格数量、Planned→InProgress→Completed）与 `MesOperationReport`（报工流水，插入型事实）；`MesProductionOrder` 状态机（Draft→Released→InProduction→Completed）在应用服务层闭环；工单完工要求累计报工 ≥ 计划，生产订单完工要求存在工单且全部完工（fail-closed 400）。
- 持久化：三张 PalORM 表的外部映射（`mes_work_orders` / `mes_operation_reports` 版本化脚本 v1，无跨表 FK，完整性由应用层承载）；多个脚本按文件名排序幂等应用（`Mes:SchemaScriptsDirectory` / `Mes:SchemaScriptPath` 可覆盖）；启动期对三个聚合逐一 `ValidateSchemaAsync`。
- HTTP：`api/mes-production-orders/{id}/release|start|complete`；新增 `api/mes-work-orders`（创建、列表按 `productionOrderId`、详情、`{id}/start`、`{id}/reports` 报工与记录查询、`{id}/complete`）；权限目录新增 `MesProductionOrder.Release/Start/Complete` 与 `MesWorkOrder.Create/Get/Search/Start/Report/Complete`。
- 前端：`em-web` 新增 `mes/production-orders` 页（订单状态与下达/开工/完工、工单抽屉含新建/开工/报工/完工、报工记录展开）与「MES 制造执行」菜单。
- 验收（`MesProductionExecutionHttpTests`）：完整闭环（创建→下达→建工单（重复工序 400）→开工→两次报工累计/合格数→未达量完工 400→完工工单后拒绝再报工→存在未完工工单时订单完工 400→完工订单）；报工记录数量/合格数/报工人断言；不存在工单 404。
- 浏览器实测（Playwright + 真实宿主 `em_p21_ui`）：admin 登录 → MES 页对 `MES-PO-0001` 下达 → 抽屉建工单 `OP-10/下料/100` → 订单开工 → 工单开工 → 报工 100/98 → 工单完工 → 订单完工，全程无页面异常，截图核对列表/抽屉/报工弹窗渲染；前端 `tsc -b && vite build` 通过。
- 证据：IntegrationTests 非 PalORM 110/110（新增 1）、PalORM 76/76、示例单测 11/11、DependencyBoundaries 331/333（2 条失败为既有 Control Plane 证据台账门禁，无新增违例）、全量解决方案构建 0 错误（10 条既有 NU1608 警告）、`git diff --check` 通过；临时宿主与 `em_p21_ui` 已清理。

### P2.2 CRM 闭环（2026-12-14 完成）

- 领域：新增 `CrmLead`（New→Qualified→Converted / Disqualified；转化要求 Qualified 并记录 OpportunityId）、`CrmOpportunity`（Open→Won/Lost）、`CrmQuote`（Draft→Submitted→Accepted/Rejected）、`CrmContract`（Draft→Active 记 SignedAt→Terminated）；非法迁移在领域层 fail-closed（异常→HTTP 400）。
- 持久化：四张 PalORM 表外部映射（`crm_leads`/`crm_opportunities`/`crm_quotes`/`crm_contracts`，`crm_v1.sql` 版本化脚本；NUMERIC(18,2)、租户+编号唯一索引、无跨表 FK，引用完整性由应用层承载）；P2.1 的 MES 专属脚手架泛化为业务级（`MesPalOrmModule`→`PalOrmBusinessModule`、`Mes:Schema*`→`Business:Schema*`，单 `crest_business` schema 承载多模块，测试工厂相应迁移）；启动期校验七个聚合（MES 3 + CRM 4）。
- HTTP：`api/crm-pipeline/leads`（+`{id}/qualify|disqualify|convert`）、`api/crm-pipeline/opportunities`（+`{id}/lose`）、`api/crm-sales/quotes`（+`{id}/submit|accept|reject`）、`api/crm-sales/contracts`（+`{id}/activate|terminate`）、`api/crm-customer360/{customerId}`；合同创建要求报价已接受且金额继承报价（fail-closed 400），合同生效同帧将商机置 Won；权限目录新增 Crm 组（Leads/Opportunities/Quotes/Contracts 动作）与 `CrmCustomer360.Get`。
- 客户 360：EF 客户主数据与 PalORM 帧顺序读取（无跨 ORM 共享事务），报价/合同经客户名下商机 id 过滤聚合。
- 种子：`CrmDemoDataSeeder`（主租户幂等：CRM-LD-0001 New、CRM-LD-0002 Qualified、CRM-OPP-0001 挂 CUS-001、CRM-QT-0001 Draft 120000）；负责人取配置管理员账号。
- 前端：`em-web` 新增 `crm/pipeline` 页（线索/商机/报价/合同四 Tab，新建与全部状态迁移动作）与「CRM 客户关系」菜单；客户列表行新增「CRM 360」抽屉（商机/报价/合同三表，按 `CrmCustomer360.Get` 显隐）。
- 验收（`CrmPipelineHttpTests`）：线索→合格→转化（重复转化 400）→报价创建/提交/接受→合同创建（未接受报价 400）/生效→商机 Won；客户 360 聚合断言；非法迁移 fail-closed；租户隔离。
- 缺陷与修复：集成测试经 `WithWebHostBuilder` 二次启动宿主时，种子按 UserName 单条件查询在跨租户重名（host 与 tenant-a 各有一个 admin）下抛 `Sequence contains more than one element`；查询改为显式按当前租户过滤（与 `HostIdentityDataSeeder` 约定一致），失败类复测 7/7、全套复跑 111/111。
- 浏览器实测（Playwright + 真实宿主 `em_p22_ui`）：admin 登录 → CRM 页合格 `CRM-LD-0001` → 转化（CUS-001/50000）→ 商机 `OPP-CRM-LD-0001` → 新建报价 `QT-UI-1` 提交/接受 → 新建合同 `CT-UI-1` 生效 → 商机已赢单；客户页「CRM 360」抽屉显示 `OPP-CRM-LD-0001`/`QT-UI-1`/`CT-UI-1`；全程无页面异常，截图核对；前端 `tsc -b && vite build` 通过。
- 证据：IntegrationTests 非 PalORM 111/111（新增 1）、PalORM 76/76、示例单测 11/11、DependencyBoundaries 331/333（2 条失败为既有 Control Plane 证据台账门禁，无新增违例）、全量解决方案构建 0 错误（10 条既有 NU1608 警告）、`git diff --check` 通过；临时宿主与 `em_p22_ui` 已清理。

### P2.3 OA 审批闭环（2026-12-14 完成）

- 领域：新增 `OaAnnouncement`（Draft→Published→Withdrawn；仅草稿可编辑、发布中不可删除、撤回后不可重发）、`OaLeaveRequest` 与 `OaExpenseClaim`（Draft→PendingApproval→Approved|Rejected，审批人/意见/决策时间回写）；非法迁移 fail-closed（400）。
- 持久化：三张 PalORM 表外部映射（`oa_announcements`/`oa_leave_requests`/`oa_expense_claims`，`oa_v1.sql` 版本化脚本；NUMERIC(18,2)、租户+状态索引、无跨表 FK）；启动期校验十个聚合（MES 3 + CRM 4 + OA 3）。
- 通用审批：新增单条 HumanTask/工作流/表单/模式描述符（`ht_oa_approval`/`wf_oa_approval`/`form_oa_approval`/`schema_oa_approval`）承载请假与报销，工作流输入袋携带 `{oaDocumentType, oaDocumentId}`；候选角色 `oa-approver` 由示例侧解析器投影；完成义务绑定 `OaApprovalDecisionConsumer`（Outbox 必达消费者），按单据类型在 PalORM 帧内幂等回写（同事实 Duplicate / 异事实 Conflict）。
- HTTP：`api/oa-announcements`（增删改查 + publish/withdraw）、`api/oa-leave-requests`（创建/查询/`{id}/submit`）、`api/oa-expenses`（同构）；审批中心 `api/approval-center/tasks` 扩展为通用待办（新增 `taskType`/`documentTitle`），决策按任务输入袋分派请购/OA 两类校验与事实；权限目录新增 OA 组（公告 7 项、请假与报销各 4 项），审批复用 HumanTask.*；种子新增 `oa-approver` 角色与用户（HumanTask 读/批授权）。
- 种子：`OaDemoDataSeeder` 幂等写入一条已发布公告与一条草稿公告。
- 前端：新增 `oa/announcements`（列表/新建/编辑/发布/撤回/删除 + 详情弹窗）、`oa/leave`（类型/期间/天数/事由 + 提交审批）、`oa/expenses`（事由/金额/备注 + 提交审批）与「OA 办公」菜单；审批中心新增「OA 审批」Tab（类型徽标、数量或金额列、批准/驳回）。
- 验收（`OaApprovalHttpTests`）：公告生命周期 + 越权 403 + 发布态编辑/删除 400 + 撤回后重发 400；请假提交 →（重复提交 400）→ oa-approver 待办 → 批准 → Outbox 回写 Approved（审批人与意见）；报销提交 → 驳回回写 Rejected；自批 403；无审批角色审批 403；已决策任务再批 400。
- 浏览器实测（Playwright + 真实宿主 `em_p23_ui`）：admin 建公告并发布 → 建请假并提交 → 切换 oa-approver 在审批中心「OA 审批」批准 → admin 请假页轮询显示已批准（审批人+意见）→ admin 建报销并提交 → oa-approver 驳回 → admin 报销页显示已驳回；无页面异常，截图核对；前端 `tsc -b && vite build` 通过。
- 证据：IntegrationTests 非 PalORM 114/114（新增 3）、PalORM 76/76、示例单测 11/11、DependencyBoundaries 331/333（2 条失败为既有 Control Plane 证据台账门禁，无新增违例）、全量解决方案构建 0 错误（10 条既有 NU1608 警告）、`git diff --check` 通过；临时宿主与 `em_p23_ui` 已清理。

### P2.4 模块事件收口（2026-12-14 完成）

- 组合：新增 `ErpFrameAwareOutboxAppender`（Web 侧，`Program` 在 `RegisterModules` 之后以 `ConfigureServices` 替换 `IErpOutboxAppender`）——活动 PalORM 帧内用 `PalOrmUnitOfWork.TryAcquireCurrentLease` 取得受限 lease，再经 `IPalOrmTransactionBorrower.TryBorrow` 借用原生 NpgsqlTransaction，由 `IPostgreSqlOutboxAppender` 在**同一原生事务**内追加 `runtime_outbox_messages`（业务写入与事件追加同提交）；EF 帧保留原 borrower 路径（两帧不并存）。
- 事件：MES 工单完工原子追加 `MesWorkOrderCompleted`（累计完工数/完工时间）；CRM 合同生效原子追加新增 wire v1 事件 `CrmContractActivated`（`crest.erp.crm.contract-activated/v1`：合同/商机/金额）；两者均受既有特性开关 `Erp.MesIntegration` / `Erp.CrmIntegration`（默认关闭）控制，关闭时不追加。
- 投递：运输层为 `CrmContractActivated` 注册 publishable、`[RabbitMqSubscribe]` 入站绑定（队列 `erp.integration.inbox.v1`）与 Outbox 交付处理器；顺带确认并记录存储读回语义——writer 不持久化 `payload_type_id`，claim 时以 `event_name` 重建，`ErpIntegrationOutboxHandler` 的校验口径按读回值（eventName）保持（此前特性默认关闭未暴露该字段语义差异）。
- 验收（`ModuleEventOutboxHttpTests`）：开启特性后 MES 工单完工与 CRM 合同生效各产生运行时 schema outbox 行（contract/event/payload 断言，消息 id 为 `{event}:{aggregateId:D}` 确定性键），并在 60s 内到达 status=2（claim → RabbitMQ 发布 → ack 全链）。
- 证据：IntegrationTests 非 PalORM 116/116（新增 2）、PalORM 76/76、示例单测 11/11、DependencyBoundaries 331/333（2 条失败为既有 Control Plane 证据台账门禁，无新增违例）、全量解决方案构建 0 错误（10 条既有 NU1608 警告）、`git diff --check` 通过。

## 11. P3 规划与进展（Agent 协同）

P3 按 D3 切分：框架最小运行时（`CrestCreates.Platform.Agent` 从占位到实现）先行，示例侧 Copilot、工具目录与协同场景随后；§6.2 六项验收口径分配到切片。

| 切片 | 范围 | 状态 |
|---|---|---|
| P3.1 | 框架运行时：会话/消息/运行/审批 REST（生成式 HTTP 投影）+ SSE + 可恢复回合驱动（挂起/恢复/拒绝/预算/幂等守卫） | 完成（11 条运行时守卫测试，含决策重试收敛） |
| P3.2 | 示例 Copilot：侧栏对话 + 脚本化模型执行器 + 业务工具目录（示例执行器直接调用应用服务/仓储，工具记录由会话 tool 消息承载）+ 会话/工具记录 UI | 完成（HTTP 契约 4 用例 + UI 冒烟） |
| P3.3 | 高风险写入审批链：写工具→HumanTask（审批中心）→运行挂起→批准恢复/拒绝回填；主动协同（低库存扫描→请购草稿）与跨模块交付风险任务 | 完成（审批链 HTTP 4 用例：批准/驳回/跨模块交付风险/主动扫描去重；UI 冒烟） |
| P3.4 | 记忆与审计收口：会话记忆（Agent.Memory 最小接入）+ Accountability 证据 + 文档与回归收口 | 完成（框架守卫 3 条 + 记忆召回/审计留痕 HTTP 用例；全量回归 201/201；边界守卫 331/333，2 条为既有 Control Plane 证据台账门禁） |

P3.1 设计要点（新增边界，§7 风险项落地）：

- 运行循环不复用 `AgentReActRunner`（其循环内不可挂起）；框架新增 `AgentChatTurnRunner`，沿用同一确定性操作 ID 方案（runId+epoch+round+action），模型/工具步骤前先读回执（崩溃重放安全），工具审批在“模型回执已结算、工具预算未占用”间隙经 `AgentRunCoordinator.WaitForEventAsync` 挂起，决策后经 `ResumeAsync` 恢复。
- 身份与权限：会话按租户+所有者隔离；审批按租户共享（审批人需 `AgentChat.Approvals.Decide`）；决策人 == 会话发起人直接 403（Agent 禁止自批的框架守卫）；跨租户会话/审批查询一律拒绝。
- 持久化边界：会话/消息/审批为框架进程内存储（`IAgentChatStore` 可替换）；运行状态走宿主 `IAgentExecutionStore`（样例已由 `AddCrestCreatesPostgreSqlRuntimePersistence` 提供 PG 持久化）；重启后会话内存态丢失、运行态可查但审批挂起需重新发起——记录为最小实现已知边界。
- 回合执行在发起请求内同步推进（脚本化模型/工具为毫秒级）；实时模型 opt-in 时受请求超时约束，记录为边界而不是后台任务（后台任务会丢失 HttpContext 身份与租户帧）。

P3.2/P3.3 设计要点：

- 工具目录留在示例侧（D3）：`ErpCopilotTools` 只向框架登记工具名，示例执行器直接调用 ERP 应用服务/仓储。未复用 `IAgentToolInvoker` 治理管线——兼容能力投影的 Input/OutputSchema 为 null，启动快照校验会拒绝非空输出；记录为既有投影能力边界（业务能力声明 schema 后可切换，工具记录已由会话 tool 消息承载）。
- 高风险策略：`ErpCopilotApprovalPolicy` 按目录 `RequiresApproval` 返回审批请求；框架 `AgentChatTurnRunner` 在模型回执结算后挂起；示例 `ErpAgentApprovalObserver` 在审批创建时启动 `wf_erp_agent_approval`（输入袋仅 `agentApprovalId`），候选角色 oa-approver。
- 决策唯一回写路径：审批中心完成 HumanTask → 事务性 Outbox（`crest.erp.agent-decision/v1`）→ `ErpAgentApprovalDecisionConsumer` 在租户帧内经 `IAgentApprovalGateway` 调用框架 `IAgentChatApprovalService.DecideAsync`；框架侧对“决策已落库、恢复投递/后续驱动未完成”的崩溃窗口做幂等重试收敛（重放同一恢复投递后继续回合并以操作回执重放已结算步骤）。
- 身份：恢复运行的工具执行身份取运行上下文（ActorId=会话所有者），写工具显式以该身份落单据创建人；审批中心与框架 REST 均保留“发起人≠决策人”守卫，Agent 不能自批。
- 主动协同：`LowStockScanJob` 逐租户扫描低库存物料，按备注标记去重生成补货请购草稿，请购人取租户管理员（配置 `SeedIdentity:AdminUserName`）；草稿仍由人工在请购页审核提交，Agent 不签业务单据。
- 已知边界：审批中心决策在 Outbox 消费者内同步推进恢复回合（与 P3.1 同步执行边界一致）；会话/审批内存态重启丢失的边界不变。

P3.4 设计要点（记忆与审计收口）：

- 框架新增两个宿主端口（`IAgentChatMemory`、`IAgentChatAccountability`，默认空实现）：记忆召回在每回合启动前执行一次并把结果记录为系统消息（带 run 归属）；运行结束回调一次记忆持久化；工具执行（含审批驳回的合成观察）经问责端口上报，端口异常与审计失败均不阻断回合（警告日志），保证证据是旁路而不是门禁。
- 记忆（Agent.Memory 最小接入）：示例 `ErpCopilotMemory` 基于框架 Agent.Memory 只读运行时（`AddAgentMemoryReadRuntime`，进程内 `InMemoryAgentMemoryStore` + `IAgentMemoryRetriever`）。每次运行完成按 runId 派生确定性 MemoryId 写一条会话记忆（工具代码/单据号/计数 + 运行结果），源引用取运行身份；下一回合按会话标签召回最近 3 条（1200 字符预算）。重启丢失属进程内存储边界（与 P3.1 一致）。
- 审计（Accountability 证据）：示例 `ErpCopilotAccountability` 与 `ErpAgentApprovalObserver` 把工具执行、审批请求/决策写入标准 `AuditEnvelope`（actor=运行主体/决策人，action=`ErpContractIds.AgentToolAuditAction`/`AgentApprovalAuditAction`，evidence=session/run/approval，correlation=runId，causation=approvalId），经 `IAuditRecorder` 走既有准备/哈希管线；ERP 审计投影把 `agent.tool`/`agent.approval` 落 `AuditLog`（HttpMethod=AGENT），审计页可直接检索 Agent 调用留痕。动作名以 `ErpContractIds` 常量承载（语义字符串守卫禁止测试/源码内联）。
- 验收证据：框架守卫测试覆盖“完成即记忆一次、工具证据携带审批身份、驳回证据记录被跳过的工具”；HTTP 用例覆盖“同一会话第二回合召回首回合记忆”与“Agent 工具/审批留痕可在审计日志查询”。

P3 验收对照（§6.2 六项）：

| 验收项 | 落点 | 证据 |
|---|---|---|
| 1 模块 Copilot（工具带记录引用） | `ErpCopilotModel`/`ErpCopilotToolExecutor` + `CopilotDrawer` | AgentCopilot HTTP 5 用例（含 SSE）+ UI 冒烟 |
| 2 高风险写→HumanTask→挂起→批准恢复/拒绝，禁止自批 | policy + `ErpAgentApprovalObserver` + 审批中心 + Outbox 消费者 | AgentApproval HTTP 4 用例（批准/驳回/自批 403/跨租户拒绝在框架守卫） |
| 3 主动协同（低库存→草稿→人审→提交） | `LowStockScanJob`（标记去重，人工提交走既有链） | 主动扫描去重用例 |
| 4 跨模块交付风险→OA 草稿 | 脚本化计划（CRM+MES+库存查询→公告草稿，经审批） | 跨模块交付风险用例 |
| 5 记忆与审计 | `ErpCopilotMemory`（Agent.Memory 只读运行时）+ `ErpCopilotAccountability`/审批观察者（AuditEnvelope→AuditLog） | 框架守卫 3 条 + 记忆召回用例 + 审计留痕断言 |
| 6 脚本化模型确定性 + 实时模型 opt-in | `IAgentChatModel` 可替换注册（示例为脚本化实现） | 全部 HTTP 用例可重复执行 |
