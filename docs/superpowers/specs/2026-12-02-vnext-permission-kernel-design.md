# vNext 权限内核裁定 — 元数据分层、目录库授权、类型化准入帧与资源级授权

日期：2026-12-02
状态：裁定已获批准（用户 2026-12-02「授权，按 spec 流程写裁定文档」）；修订 2（同日）：框架未投产，允许破坏性变更，交付形态由 strangler 并行建造改为**原位直接重做**；修订 3（同日）：权限元数据全链核对后重写，把「权限目录单一真相」与「系统身份与播种契约」升为独立不变量；**修订 4（同日，资源级授权细化）**：确认现有 ACL 只是动作级 RBAC + 用户直授，新增不变量六（动作级/实例级/属性级三层授权模型）与 R1–R3 轨道；**修订 5（同日，内核完备性补强）**：并入可授予范围、非人类与系统主体、授权生命周期清理、ResourceId 规范化、授予时效、授权审计、声明侧目录闭合、存储故障 fail-closed 八项契约，`SubjectRef` 与批量决策定型。本文档是权限管理架构裁定与切片路线的唯一入口。
范围：权限管理内核（目录、定义、授予存储、评估、准入帧）+ 系统身份播种 + 资源级授权（R 轨道）+ 样例宿主迁移。全面去 ambient、AgentDraft 分类学、就绪模型、S1 失效契约不在本裁定（见 §9/§13）。

---

## 1. 现状核对：权限元数据的五层结构与授权维度（2026-12-02 全链核对）

| 层 | 载体 | 授权真相？ | 现有消费者 |
| --- | --- | --- | --- |
| 定义层 | `PermissionDefinition` + `IPermissionDefinitionProvider`（内存聚合） | 否 | **无**（`IPermissionDefinitionManager` 全仓无调用方） |
| 编译期描述符 | `[AppServiceHttpAction(Permissions=…)]` → `CapabilityDescriptor.Permissions` | 否（声明） | 能力管线准入 |
| 授权行（ACL） | `PermissionGrants` 表（宿主库 + 每租户库各一份） | **是** | Checker / Manager / Store / 管理面 HTTP |
| 目录镜像 | `Permissions` 表 + `EntityPermissionsManifest.json` + `PermissionSyncService` | 否 | **无样例接线**，评估不读 |
| 派生/证据 | 每请求现算的有效权限集；provenance `SettingValues` 行 | 派生 / 证据 | 评估 / 播种对账 |

核对发现（均为不变量级，逐点对应本裁定不变量）：

- **F1 授权行跨库分布**：Helpdesk 只有一个 `HelpdeskDbContext` 模型，连接按 `ICurrentTenant` 路由；`PermissionGrants` 表因此同时存在于宿主库和每个租户库。跨库撤权不可达、每库各自播种——正是裁定一拓扑债务（→ §3）。
- **F2 目录空转**：定义层无人消费，授予写入不校验权限名是否存在。任意字符串可入库且永不失败，拼写错误成为静默授权（→ §6）。
- **F3 镜像未接线**：`Permissions` 表、`PermissionSyncService`、`EntityPermissionsManifest.json` 均无调用方；一旦接线就是第二套目录真相（→ §6）。
- **F4 语义分叉**：评估侧权限名 `OrdinalIgnoreCase`，写入/撤销侧精确 trimmed；大小写变体可存成两行，一次撤销只删其一（→ §4）。
- **F5 系统身份旁路**：`PermissionChecker` 直接读 `is_super_admin` claim 放行；`TenantBootstrapper` 给**租户管理员**置 `IsSuperAdmin = true`，而范围校验对 super admin 放行 Global 授权——系统身份不是目录库身份事实，而是可随租户播种扩散的 claim（→ §5、§7）。
- **F6 播种薄弱**：平台/系统权限没有任何 grant 播种（宿主管理员靠旁路）；`TenantBootstrapOptions.BootstrapBasicPermissions` 声明但从未读取；默认 `BasicPermissions` 仍是旧命名（`Users.View` 等，与 `IdentityManagement.*` 不对齐）；门户授权被播进租户库（→ §7）。
- **F7 授权维度只有动作级**：`PermissionGrant` 只有 `(PermissionName, ProviderType, ProviderKey, Scope, TenantId)`——它能回答「主体能否执行某动作」（RBAC + 用户直授），不能回答「能对哪条记录执行」。没有资源实例、属性条件与显式拒绝维度；仓储的 TenantId 过滤是数据范围，不是授权（→ §8）。

结论与 2026-12-01/02 三轮复审相同：这是**不变量级债务**，站点修补不收敛。根因五个：授权数据分散在每个租户库；身份是无类型字符串；上下文是可选 ambient 状态；权限目录未成为契约；授权模型停在动作维度。系统身份未收进目录库（F5）是第五个根因的实证特例。

## 2. 裁定总则

- **换不变量，不是换代码量**：每个切片必须消灭一类问题（一个失败类从设计上不可能），不是修补一个站点。
- **原位直接重做、单轨**（修订 2）：框架未投产，端口签名直接重做为类型化键，旧内核直接替换并归档；**不建并行双轨、不写兼容 shim、不做数据迁移**。AGENTS 授权条文随实现落地同步改写。
- **元数据一层一责**：定义（可授予目录）≠ 授予（目录库行）≠ 派生（帧/缓存）≠ 证据（provenance）。禁止跨层复制真相：目录不存授予，缓存不存真相，provenance 不参与评估。
- **授权分层一责**（修订 4）：动作级（能力端点准入）≠ 实例级（资源 ACL）≠ 属性级（ABAC 策略）。禁止把实例条件塞进 action grant，也禁止把 action grant 当资源 ACL 使用。
- **不变量由架构测试强制，不靠纪律**：每条不变量落一条守卫，缺守卫的切片不得验收。
- **证据跟着契约走**：既有权限测试语料按端口契约迁移（行为断言保留），不以实现更换作废。

## 3. 不变量一：授权真相只在宿主目录库

- **授权真相**（用户、租户、角色、授予、授权 provenance、授权相关运行时 Setting、身份会话周边、资源 ACL 行）只存宿主目录库；租户库只放业务数据，schema 中不存在 `Users`/`Roles`/`UserRoles`/`PermissionGrants`/`ResourceAclEntries` 等身份授权表。
- 租户隔离由**目录库行级 TenantId 作用域 + 准入帧**保证，不依赖把授权数据搬进每个租户库。跨库授权写从此**不存在**（不是被路由，是被消灭）。
- 管理面跨租户操作 = 普通行级作用域操作；租户管理员管理本租户授权 = 目录库内 Tenant-scoped 准入（§5/§7）。
- **评估路径**：边界一次性解析 subject 的有效权限集（该租户 Tenant-scoped + Global，含 `cc:auth_provider` 过滤），进程缓存，**本地变更即失效**（§5）。
- **撤销语义**：单实例下一请求生效（既有回归保留）；跨实例撤销延迟为**声明边界**（读穿目录库 + 进程缓存），与现状语义一致，不做跨实例即时承诺。
- **角色授予键改用 RoleId**：角色名退为展示与检索入口（与 #131 TenantId 同款语义：名称可进解析入口，身份只以 Id 进入授权）。无生产数据，不需要历史角色名授予的迁移重写——播种/回归直接以 RoleId 记账。
- **授予写入校验**：权限名必须存在于权限目录（§6），主体必须存在于目录库且租户匹配，作用域/租户规则在写路径一次裁决；任何一项不满足即确定性拒绝，零副作用。
- **授予时效**：`PermissionGrant` 增加 nullable `ExpiresAt`（UTC）；帧解析按当前时间过滤，过期即不授予；进程缓存条目的有效期不得超过最近到期时间，撤销仍走本地失效。
- **授权实体生命周期**：用户/角色/租户删除必须经授权清理端口（`PurgeSubjectAsync` / `PurgeRoleAsync` / `PurgeTenantAsync`）删除对应 grant 与 ACL 行；软删除身份不得认证；无 FK 时以清理端口 + 集成回归保证不留悬空授权，同名重建不得继承旧授权。

## 4. 不变量二：身份与权限名全部类型化，比较语义唯一

- `TenantId`、`SubjectId`、`RoleId`、`ProviderRoleKey`（`{provider}:{role}` 结构键）、`PermissionName`、`ResourceTypeRef`、`ResourceId`（规范字符串，只能由资源类型 canonicalizer 产出）、`SubjectRef`（User / Role / ProviderRole 判别联合）为 readonly record struct：**构造即归一，比较语义由类型唯一决定**（struct 相等）。
- **单一大小写语义**：权限名、角色名、资源类型一律 **Ordinal**（trimmed 精确）；GUID 形身份折叠 lowercase "D"；`ProviderRoleKey` 在构造时 parse-or-reject。内核中禁止新出现 `OrdinalIgnoreCase` 的权限/角色/租户比较。
- 字符串只允许出现在两处：wire 解析入口（parse-or-reject）与已归一的持久化列（EF 值转换器）。**历史 GUID 拼写候选集（仓储层 D/N/B/P/X 匹配）整体删除**——类型化身份下不同拼写要么在解析入口被归一，要么被拒绝。
- 守卫：内核边界不得出现字符串身份参数（有限模式守卫，模式同 `TenantIdentityArchitectureTests`；不承诺通用数据流分析）；内核不得出现权限/角色比较的 `OrdinalIgnoreCase`。

## 5. 不变量三：准入在边界一次解析（ExecutionFrame）

- **单一准入中间件**产出不可变 `ExecutionFrame`：认证结果 + 租户解析（经目录；租户无关端点显式声明）+ 超级管理员事实（来自目录库身份记录，不读 ambient claim）+ 角色引用集（RoleId + 展示名）+ 有效权限集 + 能力准入契约（ContextRequirement/IdentityRequirement）。
- 下游（能力管线、handler、仓储过滤）只消费帧；`TenantBoundary`/`SkipTenantResolutionMetadata`/`ContextRequirementMiddleware` 的语义**折叠进帧解析**，决策层数从五收敛到一。
- `PermissionChecker` 只对帧做集合判断；**不再解析 claim、不再查库**。`is_super_admin` 作为**目录库身份事实**进入帧，任何租户播种路径不得产生超管。
- 帧同时是资源级决策（§8）的唯一主体来源：`ResourceAuthorizationRequest` 的主体/租户/角色集合全部取自帧，handler 不得自行拼装。
- ambient `ICurrentTenant` 保留为**重做期回填**（帧写入 ambient，供既有 DbContext/仓储在重做期间消费），其收敛进帧由后续去 ambient 裁定承接；这不是生产兼容层，是重做切片内部的过渡。
- 守卫：新增中间件不得独立做租户/权限/准入决策（决策点唯一性）。
- **故障语义**：准入帧解析与目录/ACL 读取在授权存储不可用时 **fail-closed**（拒绝或 503），不得降级为缓存放行或默认允许；就绪检查覆盖目录库授权存储。

## 6. 不变量四：权限目录单一真相

- **唯一可授予权限名集合 = 权限目录**：`IPermissionDefinitionManager` 扩展为冻结的 `PermissionCatalog`（启动时一次聚合，运行期只读），来源两条且仅两条：
  1. 显式 `IPermissionDefinitionProvider` 声明（平台模块现有 providers 保留）；
  2. Source Generator 为每个程序集生成的权限定义贡献（`*Permissions : IEntityPermissions` / CRUD 生成权限 → 生成 provider 或生成注册，显式激活，**无运行时扫描**）。
- 目录是契约不是真相：它只回答「这个名字是否存在、如何展示、归哪个组」，绝不参与授权判定。
- **授予写入 fail-closed**：`PermissionGrantManager` 在写路径校验 `PermissionName ∈ Catalog`，未知权限名确定性拒绝（`PERMISSION_NOT_DEFINED`），零副作用；管理面暴露只读目录列表（`PermissionManagement.Read`），供 UI 消费。
- **退役镜像**：`Permissions` 表、`Permission` 实体、`IPermissionRepository`、`PermissionSyncService`/HostedService/Options、`EntityPermissionsManifest.json` 构建目标整体退役并归档——它们无消费者，且接线即第二目录。
- **定义元数据收窄**：`PermissionDefinition` 只保留有消费者的字段（Name/DisplayName/Description/GroupName/Parent/AssignableScopes）；`Properties`、`IsEnabledByDefault` 等无消费者字段随之删除（破坏性变更已授权）。
- **可授予范围**：`AssignableScopes`（HostOnly / Tenant / Both）；授予写入按目标作用域校验，平台/系统权限默认 HostOnly，租户管理员不得在租户作用域授予；管理面目录列表暴露该元数据。
- **声明侧闭合**：启动时校验所有能力描述符/生成贡献声明的权限名 ∈ 目录，拼写错误启动失败而非静默拒绝；重复定义启动失败；名称语法为 `.` 分隔的 ASCII 标识符段（段 ≤64、总长 ≤256、Ordinal），**名称不可重命名**（改名 = 新权限 + 重授，不做别名）。
- 守卫：授予回归中「目录外权限名被拒绝」；目录聚合在启动期完成，运行期无写入。

## 7. 不变量五：系统身份与播种契约

- **超级管理员是目录库身份事实**：只有宿主引导创建的管理员可带 `IsSuperAdmin`；租户引导**永不**创建超管。`TenantBootstrapper` 重做：租户管理员 = 普通主体 + 显式目录校验过的默认角色授予；`BootstrapBasicPermissions` 死选项删除，默认授予集以目录为唯一来源。
- **系统/平台权限是定义，不是授予**：`TenantManagement.*`、`PermissionManagement.*`、`IdentityManagement.*` 等只作为目录定义存在；宿主超管凭身份事实放行，不产生 grant 行；非超管主体要获得平台权限必须显式授予（经目录校验）。
- **播种只写目录库，provenance 语义保留**：判定语义沿用 S5（provenance 记录存在 → 永不触碰；现存无记录 → 收养记 1；曾 provisioning 缺行 → 记 0 不恢复；零证据 → 新授予），但存储随内核迁入目录库；**每租户库授权播种/升级通道退役**（`HelpdeskTenantPermissionSeeder`、`HelpdeskTenantPermissionUpgrade`、门户租户库回填整体归档）。
- 宿主凭据 origin 记录（`CrestCreates.DataSeed.HostIdentity.PasswordOrigin|…`）语义不变。
- **系统执行主体**：后台作业/消息消费等非请求执行使用显式 `SystemSubject` 帧（service subject + 显式声明的权限集，禁止超管旁路），审计记录 actor=system 与作业/消费者标识；不得以「无上下文」隐式绕过或借用宿主管理员身份。
- **授权审计**：grant/revoke、ACL upsert/delete、角色-权限变更默认写入 Audit Logging；拒绝决策与超管旁路可配置审计；事件只携带 typed 身份与权限名，不含凭据。
- 样例切换：Helpdesk/ERP 的业务授权播种（`HelpdeskPermissionSeeder`、`ErpDataSeeder` 的 grant 部分）改写为目录库 provisioning，以 RoleId 记账并带 provenance；租户库不再有任何授权 schema。
- 守卫：active src/sample 不得再出现租户库授权存储/播种；租户创建回归断言「租户管理员无超管事实、只能到达本租户作用域」。

## 8. 不变量六：授权模型分层（动作级 / 实例级 / 属性级）

现状定位（F7）：现有 ACL 是**动作级 RBAC + 用户直授**——用户直授已是一等公民，但没有资源实例、属性条件与显式拒绝。它只能表达「能编辑工单」，不能表达「只能编辑自己的工单」。三层模型一次定型：

- **L1 动作级（准入，不变）**：能力端点声明的 `PermissionName` 由帧内有效权限集判定（Role/ProviderRole/User 授予，Global ∪ Tenant）；宿主超管作为目录库身份事实旁路并留痕。
- **L2 实例级（资源 ACL）**：Handler 在载入资源后调用唯一入口 `IResourceAuthorizationService.AuthorizeAsync(ResourceAuthorizationRequest)`；请求 = 帧主体 + 租户 + `PermissionName` + `ResourceRef(ResourceType, ResourceId)`。资源类型经 `ResourceAuthorizationDefinition` 显式注册并在启动时冻结，声明数据范围模式：
  - `Tenant`（默认）：动作权限覆盖本租户全部实例（保留现状语义，无需逐资源调用）；
  - `Owner`：`IResourceOwnerProvider` 给出的所有者 = 当前主体；
  - `Acl`：由 `ResourceAclEntry` 行判定；
  - `Policy`：必须由注册策略判定，缺失即拒绝（fail-closed）。
- **L3 属性级（ABAC）**：`IResourceAuthorizationPolicy` 按 `(ResourceType, PermissionName)` 显式注册、启动冻结、编译期贡献（**无运行时反射、无规则 DSL**）；接收强类型上下文（帧主体/租户/资源引用/资源快照），返回闭合决策码。评估顺序确定；策略异常/取消 → fail-closed `POLICY_ERROR`。

**决策优先级（Deny 优先、默认拒绝）**：

1. 宿主超管 → Allow（`SUPER_ADMIN_BYPASS`，留痕）；
2. 显式 User Deny ACL → Deny；
3. 任一策略 Deny（含 fail-closed）→ Deny；
4. User Allow ACL / 任一角色（含 ProviderRole）Allow ACL / 策略 Allow / `Tenant` 模式回退 → Allow；
5. 其余 → Deny（`Acl`/`Policy`/`Owner` 无匹配即默认拒绝）。

**资源 ACL 存储**（授权真相，目录库）：`ResourceAclEntry(Id, TenantId, ResourceType, ResourceId, PermissionName, SubjectKind=User|Role|ProviderRole, SubjectKey, Effect=Allow|Deny)`；`SubjectKey` 为 typed（`SubjectId` / `RoleId` / `ProviderRoleKey`）、唯一索引 `(TenantId, ResourceType, ResourceId, PermissionName, SubjectKind, SubjectKey)`、行级 Tenant 作用域。资源删除由应用经 `DeleteForResourceAsync` 清理；无跨库 FK，悬空行不影响决策正确性，但按管理面可见。最小 CRUD 管理面受 `PermissionManagement.Manage` + 租户作用域。

**ResourceId 规范化**：ACL 键只能由资源类型声明的 canonicalizer 从已载入实体产出，禁止取自请求参数原文；匹配为 Ordinal 精确匹配。`IResourceAuthorizationService` 同时提供 `AuthorizeManyAsync`（列表页一次查询批量决策），禁止 N+1。

**用户独立权限控制**：动作级 User 授予为一等公民（v1 无动作级 Deny，保持加性语义）；实例级 User ACL 支持 Allow/Deny，构成逐用户逐资源的完整控制；租户管理员只能管理本租户 ACL。ABAC 策略可按用户属性判定，与 ACL 组合生效。

守卫（两件新增）：资源级决策只能经 `IResourceAuthorizationService`（内核外不得出现 ACL 表直读评估）；资源类型与策略注册冻结、编译期闭合（运行期无注册、无反射）。

## 9. 与既有裁定的关系

- **修订** 2026-12-01 裁定二中「授权存储操作经裁定一的目录路由到目标库」：权限域不再路由——真相集中后跨库授权写不存在；S4 的权限部分由本裁定**取代**。S4 剩余范围（非授权数据的跨库路由）不在本裁定。
- **保留**：裁定一（目录/租约/受验证连接）不变——它管租户**业务库**路由；provenance reconciliation 契约（裁定三）语义保留，存储随内核迁往目录库；**每租户库授权播种/升级 provenance 退役**。
- D2（框架级幂等升级管线）：修订 2 后不再承载 hoist 数据迁移（已删除），保留为框架通用升级能力，与本裁定解耦独立推进；D4（S1 失效契约）、D5（AgentDraft 分类学）、D6（就绪模型）独立推进，不阻塞本裁定。

## 10. 直接替换与归档（修订 2/3：删除 hoist，退役镜像与死定义）

框架未投产，无生产数据保护义务：

- **每租户库身份/授权存储、播种、provenance 直接删除**（归档至 `99_RecycleBin/<issue-slug>/` 保留 README），不迁移其数据——租户库授权从设计上不再存在。
- **端口直接重做为类型化签名**；调用方（能力管线、AppService、宿主 Program、测试）同切片编译收口，不留旧签名兼容期。重签名清单（供回归改写定位）：
  - `IPermissionChecker`（帧消费，删除 claim 解析与 super-admin claim 判断）
  - `IPermissionGrantManager` / `IPermissionGrantStore` / `IPermissionGrantRepository`（`TenantId`/`SubjectId`/`RoleId`/`ProviderRoleKey`/`PermissionName` 类型化）
  - `PermissionGrant` 实体（`SubjectRef` 键 + nullable `ExpiresAt`；目录库 additive 列）
  - `PermissionGrantInfo` / `PermissionGrantDto` / `PermissionGrantChangeDto`（领域类型化；wire 仍在边界字符串化）
  - `PermissionGrantNormalizer`（归一职责移入类型构造；兼容候选集删除）
  - `PermissionDefinition`（字段收窄）、`IPermissionDefinitionManager` → `PermissionCatalog`
  - `TenantBootstrapOptions` / `TenantBootstrapper`（删除死选项与超管播种）
  - `IPermissionSyncService` 及实现、`IPermissionRepository` / `Permission` 实体、`EntityPermissionsManifest` 构建目标（整体退役）
  - 样例：`HelpdeskPermissionSeeder` / `HelpdeskTenantPermissionSeeder` / `HelpdeskTenantPermissionUpgrade` / `ErpDataSeeder` 授权部分（改写为目录库 provisioning 或退役）
- 资源级授权（§8）是**新增契约面**而非重签名：`IResourceAuthorizationService`（含 `AuthorizeManyAsync`）、`IResourceAuthorizationPolicy`、`IResourceOwnerProvider`、`IResourceAclStore`、`ResourceAuthorizationDefinition`、`ResourceAclEntry` 均为新类型，随 R1–R3 落地，无旧路径需要归档；`SubjectRef`/`ResourceId` 在 B1 一次定型。
- 架构守卫照旧禁止 active src/sample 再现租户库授权存储/播种；**公共契约破坏面不再需要迁移指引段落**，改为在切片说明中列出上述「重签名清单」。
- AGENTS「授权单一真相」条文随内核落地切片同步改写（条文与实现同批，不先行分叉）。

## 11. 测试与证据义务

- **语料重定位**：既有权限行为断言按新端口签名改写（撤权下一请求生效、super-admin、`cc:auth_provider` 过滤、provenance 撤销不恢复）；**历史 GUID 拼写兼容类用例退役**——类型化身份下「不同拼写」在解析入口即 parse-or-reject。
- **新增回归**：
  - 双租户真实 HTTP：租户管理员只管本租户（目录库行级作用域）、宿主管理员跨租户操作真实变更目录库行、跨租户撤销不存在假成功类；租户管理员**不是超管**且不能到达 Global 授权。
  - 权限目录：目录外权限名授予 → 确定性拒绝零副作用；目录列表端点返回定义分组；大小写变体权限名在解析入口被确定性区分（Ordinal）。
  - 准入帧：匿名/无权/跨租户/租户无关端点；超管事实来自目录库身份而非可伪造 claim。
  - 资源级授权（R 轨道）：`Tenant`/`Owner`/`Acl`/`Policy` 四种数据范围模式各自回归；User Allow/Deny、角色 Allow、**Deny 优先**、策略 fail-closed、跨租户资源引用拒绝、租户管理员不能管理他租户 ACL、资源删除清理端口、`AuthorizeManyAsync` 与逐条决策一致性、ResourceId canonicalizer 拒绝非规范键。
  - 完备性契约：`ExpiresAt` 到期即不授予且缓存不越期；`PurgeSubject/Role/Tenant` 后同名重建不继承旧授权；系统执行主体不用超管且审计可查；授权变更/拒绝/bypass 事件落 Audit Logging；声明侧闭合（未定义描述符权限名/重复定义启动失败）；授权存储不可用时 fail-closed（拒绝/503，不放行）。
- **架构守卫八件**：租户库无身份/授权存储/播种；内核边界无字符串身份；准入决策点唯一；内核无权限/角色 `OrdinalIgnoreCase` 比较；授予名必须存在于目录；资源级决策唯一入口；资源类型/策略注册冻结且编译期闭合；可授予范围与声明侧目录闭合（描述符/生成贡献/目录三方一致，重复即启动失败）。
- **原生证据**：内核进入能力端点评估链 → CapabilityEndpoint AotHost 复跑；资源级评估（R3）进入执行链后补原生覆盖或如实声明未验证；pinned-scope 阻断（任务 #55）约束下声明如实；JIT/原生组合逐项计账，不外推。
- **性能基线**：目录库评估 + 进程缓存随 B2 建立（单请求帧解析 + 撤销失效延迟）；资源级决策开销随 R2 建立；未达标不进对应 B4/R3 验收。

## 12. 切片路线与顺序

**内核轨道（B）**：

| 切片 | 内容 | 依赖 | 门禁 |
| --- | --- | --- | --- |
| B0 | 本裁定文档 + memory 同步（含修订 2/3/4） | — | 评审 |
| B1 | 类型化身份内核 + 端口重签名（`PermissionName`/`TenantId`/`SubjectId`/`RoleId`/`ProviderRoleKey`/`SubjectRef`/`ResourceTypeRef`/`ResourceId` 语义与单一大小写规则）+ 字符串身份/比较语义守卫 | B0 | 单元 + 架构守卫 |
| B2 | 目录库授权存储 + 目录（`PermissionCatalog` + 生成贡献 + 可授予范围 + 声明侧闭合）+ 管理面（含目录列表）+ 授予目录校验 + `ExpiresAt` + 授权清理端口 + 审计事件 + 评估缓存（撤销语义）+ 镜像/同步退役归档 + provisioning 迁入目录库 | B1 | 集成 + 撤销/缓存失效/到期/清理/目录拒绝/fail-closed 回归 + 性能基线 |
| B3 | 准入帧（单一中间件 + 能力管线消费 + 超管身份事实入帧 + ambient 重做期回填） | B1（可与 B2 并行） | 真实 HTTP 匿名/无权/跨租户/租户无关端点 + 租户管理员非超管回归 |
| B4 | 宿主切换 + 租户库身份/授权 schema 与播种删除 + 样例 provisioning 改写 + 旧内核归档 + 归档守卫 + AGENTS 条文改写 | B2、B3 | 双租户 HTTP + 门禁复跑 |
| B5 | 语料收尾 + 证据矩阵/memory 同步 + 全量串行回归 | B4 | 全量回归 |

**资源级授权轨道（R）**：

| 切片 | 内容 | 依赖 | 门禁 |
| --- | --- | --- | --- |
| R1 | 资源授权契约（`IResourceAuthorizationService`/`ResourceRef`/决策码/数据范围模式）+ 默认 RBAC 评估器 + 决策优先级 + 唯一入口守卫 | B1、B3 | 单元 + `Tenant`/`Owner` 模式回归 + 架构守卫 |
| R2 | 资源 ACL 存储（目录库）+ 管理面 + `DeleteForResourceAsync` 清理端口 + `Acl` 模式 | R1、B2 | 集成 + User/角色 Allow/Deny + Deny 优先 + 跨租户 ACL 回归 + 性能基线 |
| R3 | ABAC 策略贡献（`IResourceAuthorizationPolicy` 冻结注册）+ 资源属性端口 + `Policy` 模式 + fail-closed 决策码 + NativeAOT 覆盖声明 | R2 | 策略冻结/失败关闭回归 + 原生门禁复跑或「未验证」声明 |

顺序原则：B1 先行（类型是 B2/B3 的公共前置）；B2/B3 可并行；B4 一轮完成替换+归档，无兼容期。R1 在 B3 后启动（帧是主体唯一来源），可与 B4/B5 并行；R2 依赖 R1+B2；R3 依赖 R2。R 轨道不阻塞内核收口，但 `ResourceTypeRef`/`ResourceRef` 等类型在 B1 一次定型，避免二次破坏。

## 13. 边界与非目标

- 全面去 ambient（DbContext/仓储域）不在本裁定（后续独立裁定）。
- 跨实例撤销即时性不承诺；缓存语义以单实例回归计账。
- 权限目录不做运行时编辑（代码声明是唯一来源）；目录管理面仅提供只读列表。
- **ABAC 不提供运行时规则 DSL/规则编辑器/外部 PDP（如 OPA）集成**：策略为代码注册的强类型评估器，保持 AOT 与可审计；条件持久化、版本化与策略管理 UI 不在 v1。
- **动作级显式 Deny 不在 v1**：action grant 保持加性；显式拒绝只在实例级（ACL/策略）表达。数据范围过滤（仓储 TenantId）与资源级授权正交，互不替代。
- **列表/查询级数据范围过滤不在 v1**：L2 只做点决策，不解决 search 返回集；将来以独立 query scope 能力承接，不塞进 ACL。
- **准入级环境 ABAC 不在 v1**：时间/IP/设备/风险等环境条件暂不参与准入；决策契约保留扩展位。
- **角色继承/层级、委派/代授权/模拟登录（actor≠subject）、资源 ACL 分享委派、JIT 提权/审批流不在 v1**，各自单独立项。
- 资源 ACL 与业务资源的删除一致性由应用经端口负责（无跨库 FK）；组织继承、分组 ACL、跨租户共享资源不在 v1。
- 历史角色名作为授予键的兼容：目录解析入口保留名称检索（#131 同款），身份进帧/进授权只认 RoleId。
- 不新增 csproj：`PermissionName` 留 `Core.Abstractions.Identity`；`TenantId`/`SubjectId`/`RoleId`/`ProviderRoleKey`/`SubjectRef`/`ResourceTypeRef`/`ResourceId` 落 `Domain.Shared/Permissions`（Domain 仓储/实体契约必须直接消费，且 Domain 不能引用 `Authorization.Abstractions`）；端口落 `Authorization.Abstractions`，存储实现落 `Data.EFCore` 现有项目，帧与资源授权服务落 `CrestCreates.Web`/`Capability` 现有项目。实施细节见 §15。
- ORM 之外的 provider 支持沿用逐项「未验证」声明。
- 不重开 8a.v1、CRUD、事件、S1 协议等已闭合链路。

## 14. 风险

- **破坏面大但已授权**（端口签名类型化 + 授权表只在目录库 + 镜像/死定义退役）：重签名清单进切片说明；B4 一轮完成替换，无兼容期，风险集中在「编译断点多」而非「双轨漂移」。
- **评估走目录库的性能**：帧一次解析 + 进程缓存；性能基线随 B2 建立，未达标不进 B4；资源级决策性能随 R2 计账。
- **租户身份语义变更**：租户管理员从超管降为普通主体是行为级破坏，样例回归必须断言「只能到达本租户作用域」；这是有意收紧（F5）。
- **ABAC 策略质量**：策略是代码，跳过无匹配即拒绝与异常 fail-closed 缓解误放行；策略注册漂移由启动冻结与不变量守卫拦截。
- **ResourceId 稳定性**：资源 ACL 以规范字符串引用业务键，业务必须提供稳定键；键变更由应用负责迁移（无跨库 FK 的代价，已在 §13 声明）。
- **授予时效与缓存**：缓存有效期必须受最近到期时间约束，实现错误会延长过期授权；B2 回归必须覆盖「到期后缓存不越期」。
- **声明侧闭合的迁移成本**：既有样例权限名若不满足命名语法，需在 B2 一次改名并重授（无生产数据，可直接破坏）。
- 原生门禁受 pinned-scope（#55）约束：涉及宿主全链原生执行的声明如实记「未验证」。

## 15. B1 实施注记（2026-12-02，落位与已决边界）

- **类型落位**（§13「不新增 csproj」的实施细化）：`PermissionName` 留 `Core.Abstractions.Identity`；`TenantId`/`SubjectId`/`RoleId`/`ProviderRoleKey`/`SubjectRef`/`ResourceTypeRef`/`ResourceId` 落 `Domain.Shared/Permissions`。原因：`IPermissionGrantRepository`/`PermissionGrant` 等 Domain 契约必须直接消费身份类型，而 Domain 不能引用 `Authorization.Abstractions`。归一实现为 internal `IdentityCanonicalizer`（trim；GUID → lowercase `D`；其余保留 trimmed 拼写）；`RoleId` 构造拒绝空 Guid、`Parse` 拒绝非 Guid；`ProviderRoleKey` 构造即校验 `{provider}:{role}` 且 provider 不含 `:`。
- **端口重签名**：`IPermissionChecker` 只收 `PermissionName`；`IPermissionGrantManager` 以 `SubjectRef`/`SubjectId`/`RoleId`/`ProviderRoleKey`/`TenantId?` 重签，并拆为 RoleId 集合与 ProviderRoleKey 集合两个 `GetEffectivePermissionsAsync` 重载（认证提供方主体只读 provider 角色授予，身份授予不参与该路径）；`IPermissionGrantStore` 与 `IPermissionGrantRepository` 同批类型化。
- **角色名唯一入口**：`IPermissionRoleResolver.ResolveRoleIdAsync(string roleName)` 是名称侧唯一入口；实现要求 active 角色 + 当前租户目录，宿主上下文返回 null（名称型角色授予 fail-closed；宿主角色授予在执行帧，B3）。
- **单拼写读取**：EF 查询后以 Ordinal 复核（DB collation 可放宽匹配）；历史非规范 GUID 拼写（大小写与 N/B/P/X 变体）对授权不可见。回归以「规范化行 vs 历史拼写行」双向断言（`BusinessPermissionAcceptanceTests.Canonical_guid_grants_are_the_only_evaluated_spelling_and_revoke_removes_only_canonical_rows`）。
- **wire 仍字符串化**：DTO/管理面入参保持字符串（边界 parse-or-reject）；kernel 只收类型化。样例播种以 `SubjectRef.ForRole(new RoleId(role.Id))` 记账，provenance 名称经 `BuildGrantProvenanceName(SubjectRef, …)` 生成。
- **`ExpiresAt` 不在 B1**：实体 additive 列随 B2 目录库 schema 一次加入；B1 `PermissionGrant` 不含该列，帧解析与缓存有效期约束在 B2 实施。
- **写路径租户裁决不变**：`TenantPermissionScopeValidator` 仍要求 Tenant 作用域目标的 `TenantId` 非空（超管也不例外）且与当前绑定租户一致；跨租户目标在持久化前显式拒绝。
- **超管 claim 旁路仍在**：B1 只做签名与语义收口；`PermissionChecker` 删除 claim 解析与 `is_super_admin` 判断属 B3 准入帧，不在 B1 移除。
- **归档**：`PermissionGrantNormalizer`、`IPermissionStore`、`InMemoryPermissionStore`（零消费者、字符串键、`OrdinalIgnoreCase` 语义）移至 `99_RecycleBin/issue-20261202-vnext-permission-kernel-b1/`（含 README）。
- **守卫**：`PermissionIdentityArchitectureTests` 落地 §11 中 B1 可执行的两件——内核端口无字符串身份参数、内核源无权限/角色 `OrdinalIgnoreCase` 比较；两件均带灵敏度变异控制（字符串参数与 `OrdinalIgnoreCase` 临时注入时守卫必须失败）。`TI_C01g` 的 `<Compile Remove>` 活体夹具改指 `CrestCreates.Infrastructure` 的 `Logging/**`。
- **B1 回归暴露的夹具缺口（均已按 S3/S6 语义对齐修复，非内核缺陷）**：SaaSHelpdesk `AuthorizationStartupTests` 最小宿主补 `IRoleRepository` 叶子 mock；IntegrationTests 读者用户改用所属租户 GUID 建立请求上下文（空上下文租户绑定用户被 `TenantBoundaryMiddleware` 在权限检查前 403）；OpenIddict 会话夹具改 `Development` 环境并改走平台开关 `OpenIddict:EnableDevelopmentHttpTransport`（直接 `DisableTransportSecurityRequirement()` 会被 S6 最终值守卫拒绝），同时 `RemoveAll<IIdentitySecurityLogWriter>` 消除 Development `ValidateOnBuild` 下的重复注册；Asset 宿主 `AssetPermissionRoleResolver` 注册顺序移到 `AddCrestAuthorization()` 之前（TryAdd 默认实现先落入则 ValidateOnBuild 因缺 `IRoleRepository` 失败——宿主自定义实现必须靠先注册覆盖 TryAdd，不得依赖后注册）。
- **B1 审查修复（2026-12-02，本地完成，未提交）**：审查裁定 2×P1 + 5×P2 + 2×P3 全部修复。P1-1 评估/撤销不一致：新增 `PermissionGrantCanonicality.IsCanonical` 共享判定，EF 与样例内存仓储的评估、列举、撤销三条路径统一按「存储身份列可经规范解析器往返」可见，历史非规范拼写行对三者一致不可见。P1-2 租户失配可写入：`TenantPermissionScopeValidator` 收紧为「绑定租户决定一切 Tenant 作用域写入（超管亦然），宿主上下文保留跨租户/超管越权」，实体构造防火墙拒绝空 `TenantId` 的 Tenant 行。P2 大小写语义：claims/`role` 双源角色名去重、解析器复核、`PermissionGrantAppService` 先准入后解析角色（停用角色仍可管理、评估保持 active-only）；P2/P3 构造防火墙：`SubjectRef` 工厂空值即抛、`ProviderRoleKey.IsEmpty`、`PermissionGrant` 构造域校验、`ResourceId.FromCanonical` 唯一入口。P2 守卫盲区（#88 收口）：`TenantId.From(value)` 工厂参数槽与 `TenantId(value)` 构造槽注册为敏感端口，`TenantBoundaryMiddleware` 两侧 `TenantId.From(...)` 比较现被双槽观测（TI_C01s）；合成样例（TI_N12：工厂/构造/比较三路名字注入）与真实源码变异（TI_M11：中间件比较侧换名）双向证明判别力，干净对照不误报。P3：AGENTS「授权单一真相」条文改写到 B1 事实（`PermissionGrantNormalizer` 不再作为现行真相；memory.md 保留其 S3 历史记录）。回归（串行，SDK 10.0.114，隔离 PG16 `cc-s1-pg` + `cc-s1-rabbitmq`）：解决方案构建 0 错误；Boundary **306/306**、SaaSHelpdesk **328/328**、Application **321/321**、IntegrationTests **101/101**（含 ERP 夹具，排除 Health）、OrmProviders **411/411**、Capability **190/190**、Agent Memory.Tools E2E **1/1**、MCP E2E **28/28**、Asset E2E **148/148 + 2 跳过**、Ticket 原生门禁 **6/6**（真实 publish/link/run linux-x64，证据 JSON passed）、ErpManagement.Tests **10/10**。

## 16. B2 实施注记（2026-12-02，目录库授权存储 + 目录 + 性能基线）

- **落点（B2-1/2/3）**：`PermissionCatalog`（编译期目录真相）与 `PermissionAssignableScopes` 位于 `CrestCreates.Authorization`；`PermissionGrantManager.ValidateDefinition` 在授予写入前做目录/范围/到期校验（`NotDefined` / `ScopeNotAssignable` / `InvalidExpiry`；撤销故意跳过目录校验，保证定义下架后仍可清理）；`PermissionGrant.ExpiresAt` 落库，`PermissionGrantStore` 读侧 `IsActive` 过滤到期行（到期行不参与评估）；`PermissionGrantScopeMatcher` 保持 Global 匹配任意租户、Tenant 要求匹配 `TenantId`。新增端口：清理 `IPermissionGrantPurgeService`（`PermissionGrantPurgeService`）；审计 `IPermissionGrantAuditSink`（默认内部 `NullPermissionGrantAuditSink` 经 TryAddSingleton，Audit Logging 实体 sink 不在 B2 范围）。目录列表 HTTP 面：`PermissionCatalogAppService` + `PermissionCatalogHttpProjectionAnchor`（`CrestCreates.Web.PlatformManagement`，样例经 `AddCrestPlatformManagementHttp()` 装配）。
- **评估缓存（B2-3）**：`PermissionEvaluationCache` 为进程内 `ConcurrentDictionary`；写入带 epoch 防护（失效前并发在途结果不得在失效后复活）；`InvalidateAll` 整体失效，授予/撤销本地写入后立即调用，审计投递不阻断失效；条目寿命 = min(now + 30s, 最近贡献授予到期)，「到期后缓存不越期」由 `PermissionGrantManagerTests` 覆盖。键 = `tenant|subject|identity|sorted-roles`（provider 主体为 `|provider|sorted-keys`）；角色名解析在缓存外，不进入键。
- **B2-4 退役**：`Permissions` 镜像表模型（`Permission` / `IPermissionRepository` / `PermissionRepository` / DbSet 映射）、目录同步链（`PermissionSyncService` / `HostedService` / `Options` / `ServiceCollectionExtensions`、`IPermissionSyncService`、`EntityPermissionsManifest`）、`ScanEntityPermissions` BuildTask 与 props/targets 接线、对应测试，归档至 `99_RecycleBin/issue-vnext-permission-kernel-b2-mirror-retirement/`。无数据迁移：既有迁移历史不变，`Permissions` 表可残留为历史痕迹，任何代码路径不得再读写。
- **B2-5 provisioning 迁入目录库**：`HelpdeskTenantPermissionSeeder` / `HelpdeskTenantPermissionUpgrade`（每租户库授权播种/升级通道）归档至 `99_RecycleBin/issue-vnext-permission-kernel-b2-provisioning/`；替代为 `HelpdeskPermissionDirectory`（宿主目录上下文）、`HelpdeskPermissionSeeder` / `HelpdeskPermissionDefaults`（目录 provisioning，保留 S5 provenance 语义）、`HelpdeskTenantPortalGrantContributor`（租户创建写宿主目录）、`HelpdeskDirectoryPermissionBackfill`（启动回填，按租户隔离失败）。每租户库身份/授权 schema 删除与宿主切换按裁定归 B4；不迁移既有租户库授权行。
- **迁移基线修复（B2-5 回归暴露）**：SaaSHelpdesk 宿主 `ILegacyDatabaseMigrationBaseline` 原实现对 4 个迁移只盖 2 个戳，`HelpdeskDatabaseMigrationTests` 暴露 PostgreSQL 42701（`DatabaseTargetKey` 重复列）。修复为逐迁移盖戳（初始完整性只对 `InitialCreate` 校验，后加列迁移不参与），旧库 `Permissions` 表存在性决定 `RemoveLegacy` 是否盖戳。修复后 Runtime.Persistence.PostgreSql 499/499、SaaSHelpdesk 全绿。
- **性能基线（§11 行 157）**：kernel（JIT 宿主，内存仓储）——缓存命中 mean 9.8 µs/次（预算 250 µs；2000 次，断言目录零读）；冷评估 mean 21.5 µs/次（预算 2 ms；300 次，每次 `InvalidateAll`，断言目录读 = 2×迭代）；撤销后下一检查 mean 23.6 µs / p99 35.2 µs（预算 5 ms；200 次 授予→检查→撤销→再检查 循环，撤销后必须变 false）。真实 PostgreSQL 目录（长驻 PG16，经 `CREST_HELPDESK_TEST_PG_CONNECTION` 注入）——冷评估 mean 508.2 µs / p99 1075.0 µs（预算 20 ms；50 次）。门禁：`PermissionKernelPerformanceBaselineTests`（Category=Performance）+ `PermissionKernelDirectoryLatencyTests`（SaaSHelpdesk，需 `CREST_HELPDESK_TEST_PG_CONNECTION`）。边界：单实例语义（进程内缓存，跨实例失效延迟不在 B2 承诺）；角色名解析在缓存外；不构成 AOT 性能声明（两门禁均在 JIT 宿主运行）。
- **B2 回归（串行，SDK 10.0.114，隔离 PG16）**：全解决方案构建 0 错误；Application **348/348**（含新增 3 条性能事实）、SaaSHelpdesk **327/327**（含新增目录延迟事实）、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **307/307**、DynamicApi **179/179**、Capability **190/190**、TicketHttpProjection **7/7**、AssetManagement **29/29**、ErpManagement **10/10**。B2 gate 项覆盖映射：撤销 → `PermissionRevocationSymmetryTests` + 性能撤销事实；缓存失效 → `PermissionGrantManagerTests`；到期 → `PermissionGrantManagerTests`（含到期后缓存不越期）；清理 → `PermissionGrantPurgeServiceTests`；目录拒绝 → `PermissionCatalogTests` + `PermissionGrantManagerTests`；fail-closed → `PermissionGrantManagerTests`（目录故障传播）。

## 17. B3 实施注记（2026-12-02，准入帧 + 超管事实）

- **单一准入链**：`ExecutionFrameMiddleware`（`src/Platform/CrestCreates.Web/Authorization/`，经 `UseExecutionFrame` 注册在 `UseAuthentication` 之后、`UseAuthorization` 之前）是请求管线唯一准入点；它只调用 `IExecutionFrameResolver` 并经 `IExecutionFrameAccessor`（AsyncLocal，`Change()` 作用域）把结果帧发布给下游，自身不做租户/权限判断（ADM05）。解析器是唯一消费点（ADM03），帧只由该中间件发布（ADM04）；访问器 `TryAddSingleton` 注册，子 DI scope（如 requiresNew UoW）仍读同一帧。
- **拒绝语义**：`IdentityNotActive` → 401 `{Code:401,Message:"身份未激活或不存在",TraceId}`；`TenantBoundaryViolation` → 403 `{Code:403,Message:"当前用户无权访问该租户上下文",TraceId}`；响应体经 source-generated `ExecutionFrameRejectionJsonContext`（无反射序列化）。
- **解析语义**：匿名主体 → `CreateAnonymous(tenantId)`；非 provider 主体经 `IUserRepository.FindIdentityRecordAsync`（绕过租户过滤）取目录身份，缺失/停用即拒绝；超管只认 `identity.IsSuperAdmin`，`is_super_admin` claim 不参与；provider 主体（`cc:auth_provider` claim）不查身份记录、永不超管、仅按 provider role keys 读授予（身份授予不参与该路径）。角色名先按 `ClaimTypes.Role` ∪ `role` 去重，再由 `IPermissionRoleResolver` 解析为 RoleId。
- **租户边界**：租户上下文要求主体绑定非空且等于解析上下文；宿主上下文（无解析租户）允许无绑定主体，绑定主体仅在端点显式 tenant-agnostic 且 `AllowTenantPrincipalWithoutContext` 时放行；超管豁免边界，与退役 `TenantBoundaryMiddleware` 的 `currentUser.IsSuperAdmin` 直接放行语义一致（快照 `99_RecycleBin/issue-vnext-permission-kernel-b3-admission-frame/TenantBoundaryMiddleware.removed.cs.txt`）。
- **B3-5 回归暴露并修复的准入缺口（provider 主体绑定）**：B3-4 初版对 provider 主体取 `subjectTenantId = null`，API-key 主体因此可进入任意租户上下文（错误从准入 403 变为下游能力授权 403，`BusinessPermissionAcceptanceTests.Customer_api_key_uses_the_customer_role_and_cannot_cross_tenants` 暴露）。修复：provider 主体的绑定取认证处理器断言的 `tenantid` claim（与退役中间件比较的 `currentUser.TenantId` 同源），租户上下文要求非空匹配；Helpdesk `CustomerApiKeyAuthenticationHandler` 始终写入该 claim。新增 3 条解析器回归（claim 匹配准入 / 失配拒绝 / 无 claim 拒绝）。
- **PermissionChecker 帧化**：只对帧做集合判断，不解析 claim、不查库；无帧或匿名帧 fail-closed；超管旁路与拒绝经 `IPermissionDecisionAuditSink` 留痕（`SuperAdminBypass` / `Denied`，sink 故障只记日志、绝不翻转决策）。`CurrentUser.IsSuperAdmin` 读帧，claim 回退仅服务重做期无帧的非 HTTP 调用方。`SystemSubject` 帧与审计属后续切片，B3 未实现。
- **超管事实目录化**：`TenantBootstrapper` 创建的管理员为普通主体（不设 `IsSuperAdmin`）；`BootstrapBasicPermissionsAsync` 与 `TenantBootstrapOptions.BootstrapAdminRole` / `BootstrapBasicPermissions` / `BasicPermissions` 已删除；超管只经宿主 `HostIdentityDataSeeder`。
- **能力管线消费**：`ContextRequirementMiddleware` 帧优先——帧存在时是唯一事实源（`frame.TenantId` / `frame.IsAuthenticated`），ambient `ICurrentTenant` / `ICurrentUser` / `ITenantContext` 仅用于无帧的非 HTTP capability fixture（ADM06）。租户要求缺失 → `CAPABILITY_CONTEXT_REQUIRED`；认证要求未满足 → `UNAUTHORIZED`。
- **退役**：`TenantBoundaryMiddleware`、`UseTenantBoundary` 归档至 `99_RecycleBin/issue-vnext-permission-kernel-b3-admission-frame/`（README + 改动前源码与测试快照）。
- **守卫**：`AdmissionDecisionPointArchitectureTests` ADM01–ADM06；`TenantIdentityArchitectureTests` TI_C01s 继续由解析器内两个 `TenantId.From` 出口（目录绑定、解析上下文）满足，provider claim 出口为第三个出口（终端名 `Value`），双槽观测与 TI_M11 变异控制不回归。
- **真实 HTTP 证据（B3 gate）**：SaaSHelpdesk 双租户全量（长驻 PG16）覆盖匿名 401、无权 403、跨租户 403（帧拒绝消息）、租户无关端点（`/health` 无租户）放行、租户管理员非超管且不能到达 Global 授权（`Tenant_admin_cannot_reach_global_scope_grants`、Agent 创建复合权限用例）、宿主管理员跨租户操作目录库行。**诚实边界**：伪造 `is_super_admin` claim 的拒绝是单元级证据（`ExecutionFrameResolverTests`：claim=true + 目录=false 判非超管；claim=false + 目录=true 判超管），真实 OpenIddict 签发链不提供伪造 claim 入口，故无真实 HTTP 伪造证据；存储不可用 fail-closed 沿用既有内核语义，B3 未新增真实 HTTP 故障注入证据。
- **B3-5 回归暴露并修复的管理面/夹具缺口（非内核缺陷）**：(1) `PermissionGrantAppService.FindHostUserAsync` 的宿主上下文用户存在性校验从租户过滤的 `GetAsync` 改为 `FindIdentityRecordAsync`——生成的 User 租户过滤 `currentTenant.Id != null && ...` 在宿主上下文隐藏全部用户，`POST /api/permission-grants/user/{id}` 会把目录内真实用户误报 400「用户不存在」；`GrantToUserAsync_InHostContext_RejectsUnknownUserBeforeManager` 同步改用目录记录契约。(2) ERP 补 `DropPermissionsMirrorTable` 迁移：B2-4 归档镜像实体后 `ErpManagementDbContext` 快照漂移，`MigrateAsync` 触发 `PendingModelChangesWarning` 使 ERP 夹具启动失败。(3) 契约变更后的验收测试对齐：租户管理员 `IsSuperAdmin=false`、跨租户头改判 403、Setting/Feature 租户管理员经正式 HTTP 授权链（超管宿主上下文授予 Tenant scope）取得 `SettingManagement.Manage`/`FeatureManagement.Read`；`PermissionCacheConsistency` 的注入故障仓库改为宿主启动完成后再武装，避免启动播种（`ErpDataSeeder.ReconcileRoleGrantsAsync`）先命中注入读故障。
- **B3 回归（串行，SDK 10.0.114，长驻 PG16 + RabbitMQ）**：解决方案构建 0 错误；Application **367/367**、SaaSHelpdesk **328/328**、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **313/313**、DynamicApi **179/179**、Capability **189/189**、IntegrationTests **101/101**（ERP 夹具，`xUnit.MaxParallelThreads=1` 串行；排除 HealthConnectivity——本环境未提供其专属 PG/Redis 连接）、ErpManagement **10/10**、AssetManagement **29/29**、TicketHttpProjection **7/7**（含原生门禁真实 publish/link/run linux-x64，证据 JSON 于本次回归重写、负控非零退出且无 sentinel）。诚实边界：IntegrationTests 的并行类夹具曾造成大批瞬时失败（资源打满，非产品缺陷），本统计只在串行配置下有效；NativeAOT 声明仍只覆盖 Ticket 门禁实际执行的场景与 RID。

## 18. B4 实施注记（2026-12-03，宿主切换 + 租户库 schema 分离）

- **宿主目录绑定（B4-1/3）**：Helpdesk `HelpdeskHostDirectory`（原 `HelpdeskPermissionDirectory` 更名）与 ERP `ErpHostDirectory` 是宿主 `ConnectionStrings:Default` 构建的 scoped 目录上下文（`EfCoreDbContextAdapter` 适配为 `IDataBaseContext`，不经请求租户路由）；`services.Replace` 把 `IPermissionGrantRepository`/`IUserRepository`/`IRoleRepository`/`IUserRoleRepository`/`IRefreshTokenRepository`/`IIdentitySecurityLogRepository`/`ITenantRepository` 绑定到目录上下文，`IAuditLogRepository` 保持租户绑定（业务数据）。Helpdesk provisioning（`HelpdeskPermissionSeeder`/`HelpdeskTenantPortalGrantContributor`/`HelpdeskDirectoryPermissionBackfill`）与 ERP `ErpDataSeeder` 授权播种全部只读写宿主目录库。
- **租户库 schema 分离（B4-2/3）**：`HelpdeskDbContext`/`ErpManagementDbContext` 保留为宿主全模型（目录库迁移基线不变）；租户库 context 为业务-only——`HelpdeskBusinessDbContext`（抽象共享模型）+ `HelpdeskTenantDbContext`、`ErpBusinessModelConfiguration.Configure(ModelBuilder)` + `ErpTenantDbContext`，各带独立 `TenantSchema/Migrations`；ERP 共享目标规则：租户目标与宿主目标（Npgsql Host lowercase + Port + Database 全等）相同时返回宿主全上下文，否则业务-only 租户上下文。`TenantDbContextFactorySourceGenerator` 跳过抽象 DbContext 模型基类；生成器测试桩 `DbContextOptions<T> : DbContextOptions` 对齐真实 EF 层次（B4 回归暴露的桩不一致，非产品缺陷）。
- **Agent 创建改写（样例主链收口）**：`AgentAppService` 去 `[UnitOfWorkMo]` 与手搭工厂；身份行创建经 `UserAppService`（框架身份主链，逐写自动保存），`Users.Manage` 前置检查先于创建（拒绝零副作用），仓储注入改为宿主绑定接口。目录 UoW 草稿（`IDirectoryUnitOfWork`/`HelpdeskDirectoryUnitOfWork`）被内核逻辑资源守卫确定性拒绝——框架身份流内 `IFeatureChecker` 是租户绑定 FeatureValues 读取，与宿主连接窗口冲突属正确拒绝——归档至 `99_RecycleBin/issue-vnext-permission-kernel-b4-directory-uow/`（README 说明），不保留第二套事务路径。
- **模型守卫**：`TenantSchemaModelGuardTests`（SaaSHelpdesk.Tests / ErpManagement.Tests 各一）断言租户模型不含 `Users`/`Roles`/`UserRoles`/`PermissionGrants`/`RefreshTokens`/`IdentitySecurityLogs`/`Tenants`/`TenantConnectionStrings`/`TenantInitializationRecords`，且含业务表 + `SettingValues`/`FeatureValues`/`AuditLogs`。
- **归档结论**：每租户库身份/授权播种内核已于 B2-5 归档（`99_RecycleBin/issue-vnext-permission-kernel-b2-provisioning/`）；B4 无新增文件级归档（租户上下文为原位分离替换），仅归档目录 UoW 草稿；active src/sample 无归档类型引用；`ArchivedProjectRegressionArchitectureTests` 等在 Boundary 套件内通过。
- **双租户 HTTP 证据（B4 gate，SaaSHelpdesk 真实 HTTP，长驻 PG16）**：`DualTenantHttpAcceptanceTests` 8/8——H04 请求租户选择与读写隔离；Agent 创建落宿主目录且租户库无 `Users` 表（`TenantSchemaTableExistsAsync("Users")` 为 false）；权限回填 provisioning 不建租户 `PermissionGrants` 表；撤销后回填不复活；门户授予 provisioning 与租户管理员撤销均在宿主目录库；租户管理员不可达 Global scope。`BusinessPermissionAcceptanceTests` 复合权限（`Users.Manage` + `Agents.Create`）含无 manage 无权且零用户行。
- **B4 回归（串行，SDK 10.0.114，长驻 PG16 + RabbitMQ）**：解决方案构建 0 错误；Application **367/367**、SaaSHelpdesk **329/329**、Runtime.Persistence.PostgreSql **499/499**、OrmProviders **411/411**、DependencyBoundaries **313/313**、DynamicApi **179/179**、Capability **189/189**、IntegrationTests **101/101**（ERP 夹具，`xUnit.MaxParallelThreads=1` 串行；`CREST_ERP_TEST_PG_CONNECTION`/`CREST_ERP_TEST_AMQP_CONNECTION`/`CREST_ERP_TEST_RABBIT_CONTAINER` 注入；排除 HealthConnectivity——本环境未提供其专属 Redis）、ErpManagement **11/11**、AssetManagement **29/29**、CodeGenerator **440/440** + MSBuild 环 **48/48**、TicketHttpProjection **7/7**（1 JIT + 6 原生 publish/link/run linux-x64；证据 JSON 于本次回归重写：矩阵 gateExit 0 + 15 场景/总 sentinel，五负控 exit 1/1/1/134 非零无 sentinel）。
- **诚实边界**：pre-B4 租户库不做迁移（直接替换、无兼容期，重建租户库即得业务-only schema）；运行时 `HelpdeskDbContext`/`ErpManagementDbContext` 仍承载宿主全模型（目录库），身份仓储宿主绑定但上下文类型不变；身份写入为逐写自动保存、无目录事务（跨写原子性沿用身份主链既有语义）；Helpdesk/ERP 为 JIT 验证，B4 未新增原生门禁，NativeAOT 声明不因 B4 扩展；HealthConnectivity 排除仅为环境缺 Redis，非产品结论。

## 19. B5 实施注记（2026-12-03，语料收尾 + 证据同步 + 全量回归）

- **语料收尾扫描**：active `src/`/`samples/` 无归档权限类型引用（`PermissionSync*` 仅存于陈旧 `obj/` 生成产物，非源码）；`TenantBoundaryMiddleware` 仅作为 ADM01 守卫的反向断言出现；`is_super_admin` 仅存在于发证 claim（执行帧不参与决策）、`CurrentUser` 无帧回退（重做期非 HTTP 调用方）与 OpenIddict 授权流 claim 再签发（源自已认证主体，非决策点）；`TenantName` 仅用于展示/日志/DTO/邮件模板，身份键一律 `ICurrentTenant.Id`。
- **§11 架构守卫八件映射**：① 租户库无身份/授权存储/播种 → `TenantSchemaModelGuardTests`（Helpdesk/ERP，断言真实 EF 模型表集合）+ B2-5/B4 归档守卫；② 内核边界无字符串身份 → `PermissionIdentityArchitectureTests.Kernel_Ports_Take_Typed_Identities_Not_String_Parameters`；③ 准入决策点唯一 → `AdmissionDecisionPointArchitectureTests` ADM01–06；④ 内核无权限/角色 `OrdinalIgnoreCase` 比较 → `PermissionIdentityArchitectureTests.Kernel_Sources_Do_Not_Use_Case_Insensitive_Identity_Comparisons`；⑤ 授予名必须存在于目录 → `PermissionGrantManagerTests`（`NotDefined`/`ScopeNotAssignable`/`InvalidExpiry`）+ `PermissionCatalogTests`；⑥ 资源级决策唯一入口 → 归 R1；⑦ 资源类型/策略注册冻结且编译期闭合 → 归 R3；⑧ 可授予范围与声明侧目录闭合 → `EntityPermissionCatalogContributionTests` + `PermissionCatalogTests`（重复定义即启动失败）+ Ticket 元数据负控。① 是运行时模型守卫而非源码扫描：它断言实际 EF 模型（强于有限模式文本扫描），新增租户上下文须随附同型模型守卫；⑥⑦ 按 §12 属 R 轨道，不阻塞内核收口。
- **B5 回归暴露并修复的宿主/夹具缺口（非内核缺陷）**：(1) `ExecutionFrameMiddleware`/`UseExecutionFrame` 从 `src/Platform/CrestCreates.Web/Authorization/` 迁至 `src/Framework/Web/CrestCreates.AspNetCore/Authorization/`（namespace `CrestCreates.AspNetCore.Authorization`；AspNetCore csproj 增 `MultiTenancy.Abstract` 引用）——Asset AOT 宿主链不引入 Platform/OpenIddict；`UseCrestWeb`、ADM02/ADM03/ADM04 白名单与 `ExecutionFrameMiddlewareTests` 同步新路径。(2) Asset 非 HTTP 派发在 B3 帧化后无帧 dispatch 被 `AuthorizationMiddleware` fail-closed（outbox 消费者派发 `apply-maintenance` 返回 `UNAUTHORIZED`，表现为维护完成链 30s 轮询超时，`ASSET_MAINTENANCE_COMPLETION_TIMEOUT`）：Header 身份宿主补 host 解析器与定义目录（`AssetExecutionFrameResolver`、`AssetPermissionDefinitionProvider`），`AssetGoldenExecutionFrame` 改为**委托执行契约** `RunAsync(...)`——AsyncLocal 帧在辅助方法 `await` 之后的设置不会回流到调用方（最小 repro 已证），帧发布与实际动作必须同处一个向下传播的 scope；outbox 消费者经 DI runner `AssetExecutionFrameScope`（scoped）执行（规避 CCOCA004 的 IServiceProvider 构造禁令），并保持 `IExecutionFrameResolver`/`IExecutionFrameAccessor`/`.Change(` 只出现在 ADM03/ADM04 白名单文件；golden scenario 拆为 MCP/Agent 两个 scope（保留 exit code 13 的目录检查语义）。(3) Database.Migrations 冒烟夹具三处修复：玩具迁移程序集显式 `MigrationsAssembly`、忽略 `PendingModelChangesWarning`（共享模型演化非该冒烟测试对象）、`sqlite_master` 计数改 `SqlQueryRaw<int>` 可映射形态。
- **全量串行回归（B5 gate）**：全解决方案构建 0 错误（9 个既有 Boundary nullability 警告）；**91 套件全部 EXIT 0**（阶段 1–6 严格串行，SDK 10.0.114，长驻 PG16 `cc-s1-pg` + RabbitMQ `cc-s1-rabbitmq`）。阶段 1（15）：Core.Abstractions 40、Domain 12、Application **367**、Infrastructure 34、Localization 12、Logging 35（+2 skip）、VFS 100、Web 184、TestBase 6、Samples 37、FileManagement 33、Form 38、ModuleDiagnostics 49、Organization 223、Scheduling 46；阶段 2（11）：Metadata 482、ContextPack 66、Schema 52、Snapshot 27、DescriptorDraft 133、Agent.DraftContracts 36、DraftContractGenerator 15、BuildTasks 133、JsonContracts.BuildTasks 162、JsonContracts.Build.PackageTests 29、CodeGenerator **488**；阶段 3（5）：Database.Migrations 2、OrmProviders **411**、Runtime.Persistence 24、InMemory 24、Runtime.Persistence.PostgreSql **499**；阶段 4（32）：Capability **189**、Workflow 124、HumanTask 31、Accountability.Abstractions 13、Accountability 155、AuditLogging 58、Event 41、EventBus 42、Runtime.Delivery 11、Local 集成 121、RabbitMQ 58、RabbitMQ 集成 37、DistributedTransaction 41、Agent.Authoring 139、ControlPlane **636**、Agent.Memory 系 114/50/199/135/221/23、Orchestration 30、Prompting 21、Tools.Abstractions 16、LineageProbe 29、Tools **408**、Mcp 66/35/28、Memory.Tools.E2E 1、Tools.E2E 1、CompatibilityProjection 20；补充 DependencyBoundaries **313**（ADM/TI 守卫）、DynamicApi **179**；阶段 5（10）：SaaSHelpdesk **329**、ErpManagement 11、Asset 29 + MES 8 + MicrosoftAgent 39（+8 skip）+ **E2E 148（+2 opt-in skip）**、Procurement 29 + E2E 1、IntegrationTests 101（排除 HealthConnectivity——环境缺 Redis）、Scheduling 集成 39；阶段 6（16 原生 publish/link/run，linux-x64）：Core.AotHost 2、Data.Abstractions 1、TenantTarget 1、PostgreSql 1、GeneratedCrud 28、**CapabilityEndpoint 13**（§11 复跑要求）、TicketHttpProjection 7、Mcp 1、Mcp.Memory 1、ControlPlane.JsonContracts 11、Agent.Memory.Tools 1、Agent.Tools 1、Local.AotHost 1、RabbitMQ.AotHost 2、AssetManagement **3**、Procurement 9。诚实边界：仅 linux-x64；HealthConnectivity 排除为环境缺 Redis（非产品结论）；Asset E2E 两条 DeepSeek live 用例按 opt-in 保持跳过；NativeAOT 支持声明不因 B5 扩大（仅复跑既有 16 门禁）。

## 20. R1 实施注记（2026-12-03，资源授权契约 + 冻结注册表 + 默认评估器）

- **契约落位**：`ResourceRef(ResourceTypeRef Type, ResourceId Id)` 落 `CrestCreates.Domain.Shared.Permissions`（构造拒绝空类型/空 id，`ToString` 为 `type:id`；`ResourceTypeRef`/`ResourceId` 于 B1 已定型，`ResourceId.FromCanonical` 是唯一入口）。`ResourceDataScopeMode`（`Tenant`/`Owner`/`Acl`/`Policy` 四值一次定型）、`ResourceAuthorizationDecisionCode`（闭合表 `Allowed`/`SuperAdminBypass`/`DeniedNotAuthenticated`/`DeniedResourceTypeNotRegistered`/`DeniedTenantMismatch`/`DeniedPermission`/`DeniedOwnerMismatch`/`DeniedByAcl`/`DeniedByPolicy`/`PolicyError`，数值 0–9 由回归钉死）、`ResourceAuthorizationRequest`/`ResourceAuthorizationBatchRequest`、`ResourceAuthorizationResult`（`Allowed`/`SuperAdminBypass` 静态工厂；`Deny(code)` 拒绝非拒绝码）、`IResourceAuthorizationService`（`AuthorizeAsync` + `AuthorizeManyAsync`，结果按索引对齐且与逐条决策一致）、`IResourceOwnerProvider`（`FindOwnerAsync`，null 即拒绝、异常绝不转 allow）、`ResourceAuthorizationDefinition` + `IResourceAuthorizationDefinitionProvider`/`IResourceAuthorizationDefinitionContext.AddResource`/`ResourceAuthorizationDefinitionBuilder.WithOwnerProvider<TProvider>()` 均落 `CrestCreates.Authorization.Abstractions`。定义校验：`Owner` 必须提供 `IResourceOwnerProvider` 可赋值 Type，非 `Owner` 禁止 provider，`Enum.IsDefined` 拒绝未知模式。
- **冻结注册**：`ResourceAuthorizationRegistry`（singleton）在组合期调用全部 providers 一次，以 `StringComparer.Ordinal` 建索引，重复资源类型抛「registered more than once」，`Definitions` Ordinal 排序，只读 `Find`——无运行时注册面、无反射定义构建（RES04 反射守卫钉死公共非特殊方法仅 `Find`）。DI：`AddCrestAuthorization()` 内 `TryAddSingleton<ResourceAuthorizationRegistry>` + `TryAddScoped<IResourceAuthorizationService, ResourceAuthorizationService>`；宿主经 `AddResourceAuthorizationDefinitionProvider<TProvider>()`（`PublicConstructors` 注解，AOT 友好）声明。
- **评估顺序（实际实现）**：帧缺失/匿名 → `DeniedNotAuthenticated`；超管 → `SuperAdminBypass`（留痕）；未注册资源类型 → `DeniedResourceTypeNotRegistered`；请求资源租户 ≠ 帧租户（双方 null 的宿主上下文放行）→ `DeniedTenantMismatch`；帧无动作权限（`frame.IsGranted`；L1 前置的防御纵深，任何非超管模式不可绕过）→ `DeniedPermission`。随后按模式：`Tenant` → `Allowed`；`Owner` → owner provider 与帧 `SubjectId` 比对（帧无 SubjectId / owner null / 不匹配 → `DeniedOwnerMismatch`）；`Acl`/`Policy` → R1 阶段固定 fail-closed 拒绝（`DeniedByAcl`/`DeniedByPolicy`），R2/R3 落地前不存在放行路径。owner provider 以具体 Type 存于定义，评估时经 `IServiceProvider.GetRequiredService(Type)` 解析（注册端 `PublicConstructors` 注解闭合），provider 异常传播、绝不转 allow；动作权限不过时不调用 provider（回归断言 Calls==0）。
- **决策审计**：复用 `IPermissionDecisionAuditSink`；`PermissionDecisionAuditEvent` additive 追加 `ResourceType`/`ResourceId`/`ResourceDecisionCode` 三个可空字段。允许路径不记录；单条拒绝与超管旁路各记一条（含资源字段与决策码）；批量调用聚合为一条事件——任一 bypass → `SuperAdminBypass`，否则任一拒绝 → `Denied`（资源字段 null），结果仍逐条按索引对齐。sink 故障只记日志、绝不翻转决策（与 B3 `PermissionChecker` 同语义）。
- **单元回归（R1-4，27/27）**：registry 8 条（重复类型、Owner 无 provider、非 Owner 带 provider、非 provider 类型、Find Ordinal 大小写区分、Definitions 排序、决策码闭表 + 数值 0–9、`Deny` 拒绝非拒绝码）；service 19 条（Tenant allow 无审计、拒绝 + 审计含资源/码、帧缺失/匿名、超管旁路未注册类型 + 审计、未注册类型、租户失配、宿主双 null、Owner 匹配/不匹配/null、无动作权限不调用 provider、Acl/Policy fail-closed、批量对齐 + 单审计、批量超管全 bypass 单审计、批量空、sink 故障不翻转、provider 异常传播）。
- **架构守卫（RES01–RES04，`ResourceAuthorizationArchitectureTests`）**：RES01 `IResourceOwnerProvider` 仅 3 个白名单文件（端口定义、定义校验、内核评估）；RES02 `IResourceAuthorizationService` 仅内核实现声明；RES03 `ResourceAuthorizationRegistry` 仅 3 个消费文件、`new ResourceAuthorizationDefinition(` 仅 Abstractions 定义文件；RES04 反射断言 registry 无运行时变更面。
- **R1 串行回归（SDK 10.0.114，长驻 PG16 `cc-s1-pg` + RabbitMQ `cc-s1-rabbitmq`，一次一个套件）**：全解决方案构建 0 错误；Application **394/394**（367 + 27 新增）、DependencyBoundaries **317/317**（313 + 4 新增）、Capability **189/189**、DynamicApi **179/179**、SaaSHelpdesk **329/329**、IntegrationTests **101/101**（`CREST_ERP_TEST_PG_CONNECTION`/`CREST_ERP_TEST_AMQP_CONNECTION`/`CREST_ERP_TEST_RABBIT_CONTAINER` 注入；排除 HealthConnectivity——环境缺 Redis）、Asset E2E **148 + 2 opt-in skip**（`ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING` 注入）、AssetManagement **29/29**、ErpManagement **11/11**。
- **诚实边界**：R1 未进入任何原生执行链——**不新增 NativeAOT 覆盖**；`ResourceAuthorizationService`/registry 的 AOT 兼容性只有设计约束（类型化、无反射定义构建、`PublicConstructors` 注解），未经验证。`Acl`/`Policy` 模式只有契约与固定拒绝：R2（`ResourceAclEntry` 存储 + `DeleteForResourceAsync` + 最小管理面 + Deny 优先的 ACL 判定）与 R3（`IResourceAuthorizationPolicy` + `PolicyError` + 策略注册冻结守卫 + 原生覆盖声明）未开始；`AuthorizeManyAsync` 现为逐条评估聚合（审计聚合、结果对齐），R2/R3 的批量存储查询（禁 N+1）未实现。业务 Handler 接入（如「只能编辑自己的工单」样例）不在 R1 范围；§11 守卫⑥（资源级决策唯一入口）由 RES01–04 覆盖，⑦（策略注册冻结）仍归 R3。

## 21. R2 实施注记（2026-12-03，ACL 存储 + 管理面 + Acl 模式评估）

- **契约与存储落位**：`ResourceAclEffect`（`Allow=1`/`Deny=2`，0 故意未定义——未设置列永不读成允许）落 `CrestCreates.Domain.Shared.Permissions`；`ResourceAclRecord`（readonly record struct，构造期强制资源/权限/主体非空、效果已定义、**Deny 仅 User**）与 `ResourceAclValidationException`（闭合码 `ACL_PERMISSION_NOT_DEFINED`/`ACL_TENANT_CONTEXT_REQUIRED`，派生 `InvalidOperationException` → 线上 `Crest.Operation.Invalid` 400）落 `CrestCreates.Authorization.Abstractions`。`ResourceAclEntry : Entity<Guid>`（列 `TenantId`/`ResourceType`/`ResourceId`/`PermissionName`/`SubjectKind`/`SubjectKey`/`Effect`）落 `CrestCreates.Domain/Permission`，领域仓储端口 `IResourceAclRepository` 与 EF 实现 `ResourceAclRepository` 落各自层。EF 映射在 `CrestCreatesDbContext`（`ResourceAclEntries` 表，六列唯一索引，枚举 int 转换），即宿主目录库上下文；样例 Helpdesk/ERP 宿主 `DbContext` 各自包含该 `DbSet` 并新增 `AddResourceAclEntries` 迁移（Helpdesk `20261203041102`、ERP `20261203041157`；Helpdesk 迁移历史断言 4→5）。租户库模型守卫把 `ResourceAclEntries` 归入宿主表清单——租户 schema 不持有 ACL。
- **规范化可见性（`ResourceAclCanonicality`）**：ACL 行只有在全部身份列已是规范拼写时才对评估、列举与撤销可见——tenant scope/tenant、资源 type/id（trim 非空、Ordinal）、权限名、subject provider key、以及效果（非 User 的 Deny 行不可见）。仓储在 DB 候选查询之后逐行做 Ordinal 复核 + canonical 过滤（数据库 collation 可多匹配，身份由 Ordinal 判定）；这类绕过类型构造器写入的行保持不可见，而不是被静默归一成无法撤销的目标。`DeleteForResourceAsync` 按 tenant/resource 身份列清理，subject 列非规范的行也会被删除（清理语义不依赖 subject）。
- **管理端口（唯一写路径）**：`IResourceAclManager`（`UpsertAsync`/`RemoveAsync`/`GetForResourceAsync`/`DeleteForResourceAsync`）由 `ResourceAclManager` 实现，边界规则全部在内核：绑定租户 = 目标租户（宿主上下文拒绝、超管不例外）、权限名必须存在于冻结 `IPermissionDefinitionManager` 目录、写入只经类型化身份列。幂等 upsert（同效果 no-op）；`ResourceAclAuditEvent`（`Upserted`/`Removed`/`Cleared` + `ActorSubjectId`）经 `IResourceAclAuditSink` 记录（默认 `NullResourceAclAuditSink`），持久化到 Audit Logging 属宿主 sink 职责。评估读端口为 `IResourceAclStore.GetEntriesAsync(tenant, resourceType, resourceIds, permission)`。
- **Acl 模式评估（`ResourceAuthorizationService`）**：前置顺序不变（帧门 → 超管旁路 → 注册类型 → 租户绑定 → 动作权限），进入 Acl 分支后：帧无租户 → `DeniedByAcl`；store 查询匹配行（单条一次；批量 `AuthorizeManyAsync` 按 resourceType 分组、每类型一次查询预取、键为完整 `ResourceRef`，无 N+1）；主体匹配 = User 与帧 `SubjectId` 比对、Role 在帧 `RoleIds` 中、AuthenticationProviderRole 在帧 `ProviderRoleKeys` 中；**匹配的 User Deny 立即拒绝（与行序无关），任一匹配 Allow → `Allowed`，否则 `DeniedByAcl`**；store 异常传播（fail-closed）。`Policy` 模式仍固定 `DeniedByPolicy`（R3 落地前无放行路径）。
- **管理 HTTP 面**：`IResourceAclAppService`（`[CrestService]` + `ResourceAclAppService`，路由前缀 `api/resource-acls`，`Context=Tenant`）：`POST entries`（upsert）/`DELETE entries`（单行移除）/`GET entries?resourceType&resourceId`（列举，Ordinal 排序）/`DELETE by-resource?resourceType&resourceId`（批量清理并返回 `deletedCount`）。读/写分别要求 `PermissionManagement.Read`/`Manage`（`PlatformHttpPermissions.ResourceAcls` 与 Application 层 `PermissionManagementPermissions` 字节一致）；AppService 显式 `CheckAsync` + 租户上下文守卫（超管豁免主体-租户绑定校验，但无绑定租户仍拒绝执行）。投影锚点 `ResourceAclHttpProjectionAnchor`（ExplicitHost）落 `src/Platform/CrestCreates.Web/PlatformManagement/`；`AddPermissionManagement` TryAddScoped AppService。
- **DI 接线**：`AddCrestAuthorization()` 增 `TryAddSingleton<IResourceAclAuditSink, NullResourceAclAuditSink>`、`TryAddScoped<IResourceAclStore, ResourceAclStore>`、`TryAddScoped<IResourceAclManager, ResourceAclManager>`；`IResourceAclRepository` 由 ORM/宿主装配提供（`EfCoreOrmModule`、`CrestCreatesWebApplicationExtensions` 平台预设、Helpdesk/ERP `EntityFrameworkCoreModule`）——与 `IPermissionGrantRepository` 同模式，最小授权宿主须自带叶子端口（`AuthorizationStartupTests` 补 `Mock.Of<IResourceAclRepository>()`）。
- **单元回归（R2-7）**：`ResourceAclManagerTests` 13 条（绑定租户/宿主拒绝/超管不例外、未定义权限拒绝且零写入、幂等 upsert、Remove 缺失 no-op、审计事件、canonical 过滤、批量清理计数等）+ `ResourceAuthorizationServiceTests` 新增 11 条（Acl allow/deny 优先级、帧无租户、批量预取分组、store 异常传播、Policy 仍拒绝）。架构守卫 RES05（`IResourceAclStore` 消费点白名单：端口定义/实现/DI/评估器）、RES06（`IResourceAclRepository` 消费点白名单：端口/Store/Manager/EF 实现/ORM 模块/平台预设/两个样例模块）。
- **真实 HTTP 验收（R2-8，`DualTenantHttpAcceptanceTests` 12/12）**：新增 4 条走真实 Program 管线（认证 → 租户解析 → 能力上下文门 → 授权 → AppService → 宿主目录库）：① 管理往返（upsert Allow → `ResourceAclEntries` 单行断言含 `TenantId`=租户 GUID "D"；GET 返回字符串枚举；同三元组 upsert Deny 幂等更新单行；DELETE entries 单行移除；再 seed 两行 → DELETE by-resource `deletedCount=2` 且行清空）；② 跨租户隔离（动态 provisioning 第三租户 tenant-c：C 读空、C 只写自己的行、B/C 各见 1 行、宿主表 `TenantId` 集合 = {B, C}）；③ 拒绝语义（Deny+Role → 400 `Crest.Request.InvalidArgument`（类型化记录守卫）；未定义权限 → 400 `Crest.Operation.Invalid`；主机表零行——拒绝写入无副作用）；④ 上下文/权限门（宿主管理员去掉租户头 → 403 `Crest.Auth.Forbidden`（`CAPABILITY_CONTEXT_REQUIRED` 线上码）；无授予普通租户用户 GET/POST → 403；零行）。夹具重构为参数化 `ProvisionTenantAsync` + `_extraSchemas` 清理。**宿主上下文模型澄清**：宿主种子创建名为 "host" 的真实租户行，`X-Tenant-Id: host` 解析为宿主租户绑定上下文（超管旁路生效，ACL 合法落在宿主租户行）；被拒绝的是**未绑定**宿主上下文。
- **R2-9 串行回归**（`~/.dotnet` SDK 10.0.114，`cc-s1-pg` + `cc-s1-rabbitmq`，linux-x64，一次一个套件）：构建 0 错误；SaaSHelpdesk **333/333**、Application **418/418**（R1 394 + ACL 新增 24）、DependencyBoundaries **319/319**（R1 317 + RES05/RES06）、OrmProviders **411/411**、Runtime.Persistence.PostgreSql **499/499**（14m40s）、Capability **189/189**、DynamicApi **179/179**、IntegrationTests **101/101**（排除环境缺 Redis 的 HealthConnectivity）、Asset E2E **148 + 2 opt-in skip**、AssetManagement **29/29**、ErpManagement **11/11**；因 AssetHostModule 改动复跑既存 Asset 原生门禁（AotFixture 真实 publish/link/run）**3/3** 通过（4m23s），不扩大任何 NativeAOT 声明。回归中修复三处宿主/测试侧缺口（非内核缺陷）：① `ExternalTestServices.RequiredConnectionString` 的池调参（idle 10s/prune 2s）只应用于可解析的 Npgsql 连接串，AMQP URL/Redis 端点原样透传（否则 `ErpManagementWebApplicationFactory` 在构造期把 AMQP URI 当连接串解析即抛 Format 错误）；② 最小授权宿主 `AuthorizationStartupTests` 补 `Mock.Of<IResourceAclRepository>()` 叶子；③ Asset 宿主补 `AssetResourceAclRepository`（内存 ACL 仓储，Ordinal 身份、canonical 可见性与 `DeleteForResourceAsync` 清理语义与 EF 实现一致）并在 `AssetHostModule` 注册，与既有 `IPermissionGrantRepository` 同模式。
- **诚实边界**：R2 未新增原生执行链——**不新增 NativeAOT 覆盖**（AssetHostModule 改动仅按既存 AotFixture 门禁复验 3/3，linux-x64，不构成新覆盖）；ACL 存储只在 EF Core + PostgreSQL 固定库验证（Helpdesk/ERP 宿主目录库；`ResourceAclRepository` 的 canonical 复核在内存中完成）；Asset 宿主的 ACL 仓储是样例内存实现（非 EF），仅服务其 golden/E2E/原生 fixture 的授权装配；HTTP 验收在 JIT 宿主内跑。ACL 判定仅按 `(tenant, resource, permission, subject)`，无继承、条件或动作级 Deny；批量预取只对 `Acl` 模式资源按类型分组（每类型一查），非 ACL 资源零查询。Deny 仅 User；Role/ProviderRole 只有 Allow 行。`ResourceAclEntry` 的唯一索引不含 Effect（同三元组单行、效果可变）。R3（`IResourceAuthorizationPolicy` + `PolicyError` + 策略注册冻结守卫 + 原生覆盖声明）未开始；业务 Handler 接入（如「只能编辑自己的工单」）不在 R2。测试基础设施顺带修复：长驻 PG 的 `max_connections` 容量竞态——套件按测试方法级重建 schema 工厂，Npgsql 默认 300s 空闲寿命使连接累计触及上限（首跑 208 失败、重跑 24 失败，全部为夹具初始化拒连）；`ExternalTestServices.RequiredConnectionString` 统一把池参数收紧为 `ConnectionIdleLifetime=10`/`ConnectionPruningInterval=2`（纯测试环境调参，不改产品语义）。

## 22. R3 实施注记（2026-12-03，ABAC 策略贡献 + 资源属性端口 + Policy 模式 + 原生覆盖）

- **契约落位（`Authorization.Abstractions`）**：`IResourceAuthorizationPolicy`（`EvaluateAsync(ResourcePolicyContext, CancellationToken)`）、闭合判决表 `ResourcePolicyVerdict`（`Deny=0`/`Allow=1`，数值稳定，新增判决属契约变更、须同批评估器覆盖）、`ResourcePolicyContext`（帧主体 `SubjectId?`、解析租户 `TenantId?`、权限名、`ResourceRef`、帧 `RoleIds`/`ProviderRoleKeys`、资源快照 `object?`；权限/资源为空即构造拒绝）与 `IResourceAttributeProvider`（`FindSnapshotAsync(ResourceRef, CancellationToken)`，每资源类型声明一次、DI 解析，`null` 快照交策略自行裁量）。策略是代码——无规则 DSL、无外部 PDP、无运行时注册；异常与取消一律 fail-closed（`PolicyError`），绝不转 allow。
- **冻结注册（组合期、编译期闭合）**：`ResourceAuthorizationDefinition` 新增 `AttributeProviderType`/`Policies`（`ResourcePolicyRegistration`：权限名 + 策略类型，构造期强制实现 `IResourceAuthorizationPolicy`、权限非空）。`WithAttributeProvider<TProvider>()`/`WithPolicy<TPolicy>(permission)` 只在 `Policy` 模式合法（非 Policy 声明即定义构造失败）；同一 `(权限, 策略类型)` 重复注册在 `Build()` 即抛、同权限多策略按声明序评估。策略/端口类型仅经 `AddResourceAuthorizationPolicy<T>()`/`AddResourceAttributeProvider<T>()`（scoped，`PublicConstructors` 注解）进 DI；定义本身仍由 `IResourceAuthorizationDefinitionProvider` 在组合期一次性冻结进 `ResourceAuthorizationRegistry`，无运行时注册面。
- **Policy 评估语义（`ResourceAuthorizationService.EvaluatePolicyAsync`）**：前置阶梯不变（帧门 → 超管旁路 → 注册类型 → 租户绑定 → 动作权限），进入 Policy 分支后：该 `(资源类型, 权限)` 无注册策略 → `DeniedByPolicy`（无放行路径）；属性端口按定义类型经 `IServiceProvider.GetRequiredService(Type)` 解析、每次评估取一次快照（无批量预取）；任一策略 `Deny` 立即拒绝（Deny 优先于任意数量 Allow）、任一 `Allow` 且无 Deny → `Allowed`、全 `Deny` → `DeniedByPolicy`；属性端口或策略抛异常、返回未定义判决（`default` 分支）→ `PolicyError`；`OperationCanceledException` 仅在调用方未请求取消时才降级为 `PolicyError`，调用方取消始终传播。失败留痕经 `_logger.LogError`，决策审计语义不变（拒绝记一条、允许不记）。
- **架构守卫（RES07，`ResourceAuthorizationArchitectureTests`）**：`IResourceAuthorizationPolicy`/`IResourceAttributeProvider` 的消费点白名单钉死为四个文件（契约、定义、内核评估、DI 扩展）；`new ResourcePolicyRegistration(` 仅允许出现在定义文件；`CrestCreates.Authorization` 源码禁止 `Activator.CreateInstance`/`Assembly.GetTypes`/`Assembly.Load`/`Type.GetType(`——注册冻结、无运行时扫描/反射激活。§11 守卫⑦（资源类型/策略注册冻结且编译期闭合）自此由 RES07 + registry 重复注册失败回归覆盖（B5 注记中「⑦ 归 R3」到此闭环）。RES05/RES06 白名单顺带补入 Asset 内存 ACL 仓储两文件（R2 回归遗留的守卫缺口修复，非产品变更）。
- **单元回归**：`ResourcePolicyEvaluationTests`（场景覆盖：Policy 无注册拒绝、Allow、Deny 优先、多策略次序、属性端口快照传递、端口异常 `PolicyError`、策略异常 `PolicyError`、未定义判决 `PolicyError`、调用方取消传播、定义构建拒绝非 Policy 携带策略/端口、重复 `(权限, 策略)` 拒绝等）+ `ResourceAuthorizationRegistryTests` 扩充（+8）。Application 套件由 R2 的 418 增至 **443/443**。
- **原生门禁（R3-4，linux-x64）**：新增 `tests/Framework/Infrastructure/CrestCreates.Authorization.AotHost`（`PublishAot=true`，真实 `ResourceAuthorizationRegistry` + `ResourceAuthorizationService`，仅替换帧访问器/决策 sink/服务提供者/ACL 内存 store/owner/属性端口/策略叶子）与 `CrestCreates.Authorization.AotFixture.Tests` 门禁（JIT 1 条，linux-x64 skip 守卫下真实 publish/link/run）。原生跑 **11 场景、12 sentinel**：`TENANT`/`OWNER`/`ACL`/`POLICY_ALLOW`/`POLICY_DENY`/`POLICY_MISSING`/`POLICY_ERROR`/`DENY_PRIORITY`/`BATCH`/`SUPERADMIN_BYPASS`/`BASELINE_FAIL_CLOSED` + 总 `CRESTCREATES_AUTHORIZATION_NATIVE_OK`；三条组合冻结负控（重复策略、非 Policy 携带策略、非 Policy 携带属性端口）各自 exit 1 + `NEGATIVE_CONTROL_CAUGHT <name>` 且无任何成功 sentinel；未知控制名 exit 2 且在任何 sentinel 之前退出。门禁测试的 IL 警告断言只针对 **fixture 自身源码路径**（`IsFixtureSourcedIlWarning`），不按 csproj tag 过滤——tag 路径包含 fixture 目录名、会把依赖告警误判为 fixture 告警；`WarningsAsErrors` 只含 `SYSLIB1034`（Ticket 先例：`CrestCreates.Caching/RedisCrestCache.cs` 的既有 IL2026/IL3050 属闭包债务，不升级为错误，fixture 运行不触达 Redis）。
- **R3-5 串行回归**（`~/.dotnet` SDK 10.0.114，linux-x64，一次一个套件）：根解决方案（`CrestCreates.slnx`，含两个新登记项目）构建 0 错误；Application **443/443**；DependencyBoundaries **320/320**（注 `CREST_RUNTIME_PG_CONNECTION` 指向长驻 `cc-s1-pg` 5497，否则 3 个 ControlPlane 用例按环境缺参失败）；Authorization 原生门禁 **1/1（35s，真实 publish/link/run）**。R3 内核变更为纯 additive（新契约 + Policy 分支替换固定拒绝 + DI 新方法），R2-9 已覆盖的宿主/样例矩阵不因 R3 重跑。
- **诚实边界**：NativeAOT 声明只覆盖该 fixture 实际执行的 11 场景与 12 sentinel（linux-x64，SDK 10.0.114 + 隐式 ILCompiler 10.0.14），且仅限 fixture 自身源码无 IL 警告；不推导 EF/PG ACL 存储、管理 HTTP 面、真实认证/租户链、其他 RID。Policy 模式无批量属性预取（`AuthorizeManyAsync` 对 Policy 资源逐条评估）；策略/端口作用域是 scoped DI，调用方须自行保证不跨请求复用。业务 Handler 接入（如「只能编辑自己的工单」样例）仍不在 R 轨道范围；R3 未提供策略的可观测性输出（除拒绝审计与错误日志）之外的治理面。R 轨道（R1–R3）至此全部落地；后续如启用 `Policy` 资源类型，须同时提供策略单元覆盖与（若进入原生主链）门禁场景扩展。


## 23. PR #200 审查修复（2026-12-03）

- 每次请求从宿主目录读取该用户的活跃角色成员关系，按解析租户精确匹配。令牌角色名只用于由认证处理器建立的外部 provider 主体。当前用户和本人有效权限查询消费同一准入帧。准入帧持有只读快照，请求作用域结束时同步清除已捕获执行上下文中的帧。
- 权限缓存键使用各身份分量的长度编码区分角色集合；缓存至多 4096 个条目，局部撤销和写入仍按 epoch 失效。授权评估在目录读取结束后重新判断授予到期。
- 资源 ACL 的用户行只匹配目录用户。外部主体使用 provider-role 行，即使主体 ID 恰好相同。EF ACL 按 Ordinal 复核租户键。资源定义与策略列表只读，宿主启动时校验所声明策略与属性、Owner 端口已注册。Authorization NativeAOT 门禁与 Helpdesk 双租户真实 HTTP 验收加入 CI 与 Full Validation。
- 本轮检查仍确认 §7、§11 的系统执行主体、默认持久化授权审计、目录不可用时的 503/readiness 分类尚无端到端交付证据。目录读取失败会阻止准入，审计端口由宿主接线。
- §8 的组合优先级与 R2/R3 的互斥模式记载存在差异。当前实现按声明模式选择单一评估器，Policy 模式不读取 ACL。管理面目前仅做通用 ResourceId 解析，尚无资源类型 canonicalizer 或资源存在性校验。
