# AGENTS.md

## 项目定位

CrestCreates 是一个类 ABP Framework 的 .NET 10 企业级应用开发框架，基于 DDD、模块化、编译期代码生成和 NativeAOT-first 运行时。

当前阶段的核心目标不是继续堆模块名，而是把框架主链做扎实：

- 优先使用编译期代码生成，减少运行时反射、扫描和动态 fallback。
- 优先保证正式主链具备可执行的 NativeAOT 验证，而不只停留在 trimming-friendly 声明。
- 优先收口唯一主链，避免双轨实现长期并存。
- 优先做可复用的平台能力，而不是业务级补丁。
- 让框架内核承载复杂性，让普通业务开发保持短路径。

一句话原则：

> 框架内核允许复杂，业务 Feature 必须简单；Control Plane 允许严肃，Runtime Handler 必须朴素；治理链路允许多层，普通开发体验必须短路径。

复杂不是问题，复杂性无归属才是问题。复杂性应被 CodeGenerator、BuildTasks、Control Plane、Registry、Contributor、Pipeline、强类型契约和诊断系统吸收，不能泄漏到普通业务 Handler、AppService 或 Sample 特例里。

---

## 最重要的工程原则

### 1. 第一性原理

从原始目标出发，不要直接沿用已有实现习惯。

如果目标是减少反射、提升 AoT 兼容性、统一框架主链，就不能继续把运行时扫描、反射调用、兼容性 fallback 当作正常主路径。

### 2. 唯一主链

同一能力一旦确定主实现，不要继续维护第二套“也能跑”的实现。尤其适用于：

- Dynamic API
- 模块构建 / 初始化
- 认证授权
- 租户创建 / 初始化
- Setting / Feature / Permission / Audit 等平台能力

允许短期过渡，但过渡必须明确、可删除、不能变成正式主链。

### 3. 最短正确路径

普通开发者的默认体验应该是：

1. 声明 Attribute / DTO / Entity / Service / Handler。
2. 编译期生成必要胶水代码。
3. 运行时只消费强类型 Registry / Pipeline / Context。

不要让普通业务代码理解模块扫描、Endpoint 注册、权限清单、租户初始化、审计落库、OpenAPI 聚合等内部流程。

### 4. 平台吸收复杂性

框架内部可以复杂，但必须有清晰边界：

- Source Generator 负责声明转代码。
- BuildTasks 负责跨项目聚合。
- Runtime Registry 负责只读发现和执行所需索引。
- Control Plane 负责治理、诊断、审查、预览和交接。
- Runtime Handler 只负责业务动作。

Handler 不应承担治理判断，不应拼字符串协议，不应使用 service locator，不应通过反射发现能力，不应复制认证、权限、租户、审计逻辑。

### 5. 变更前自检

每次改动前先问：

1. 这是在强化唯一主链，还是在保留双轨？
2. 这是在减少反射、提升 AoT，还是继续依赖 runtime 技术路径？
3. 这是平台能力，还是业务补丁？
4. 这套测试验证的是正式主链，还是过期链路？
5. 这次修改会不会误导后续维护者继续维护 legacy path？

如果第 1、2、4、5 条答案不理想，先调整设计。

### 6. AOT 能力分层

框架不再使用一个模糊的“AoT 友好”标签覆盖所有项目。能力声明必须匹配实际发布证据：

```text
CrestCreates Core:
    NativeAOT-first；专属 tests/Core/CrestCreates.Core.AotHost 原生 publish/link/run（linux-x64，
    语义身份类型/严重度排序/诊断码 JSON 往返与拒绝/取消快照合并与 Attach 六场景 + 总 sentinel +
    缺参负控，reflection-free）。只覆盖这些 Core 契约，不推导 Framework/Runtime/其他 RID

第一方 Runtime（逐项声明，不整体背书）:
    Workflow / HumanTask / Outbox / Memory / AgentTool:
        经 PG AotHost、主 Agent.Tools fixture 与 Golden App fixture 原生 publish/link/run 覆盖
    HTTP (CapabilityEndpoint):
        CI 与 Full Validation 接入原生门禁，覆盖证据按实际完成的执行计账，
        原生 publish/link/run，含 loopback 请求断言（成功/负例/进程回收），
        仅 linux-x64；认证/权限/租户/bootstrap 全链不在该 fixture 覆盖内
    MCP:
        主 MCP fixture 与 Mcp.Memory fixture 均有原生 run 门禁（linux-x64）
    LocalEvent typed dispatch / dead-letter replay:
        独立 AotHost fixture 原生 publish/link/run（11 场景 + sentinel，linux-x64；
        仅内存 DLQ store、单进程 hosted）；不推导 EF DLQ / Mediator / RabbitMQ 状态
    RabbitMQ 静态订阅与 canonical 事件契约 (publisher/consumer/retry/DLQ):
        独立 AotHost fixture（trim 与 NativeAOT 双门）publish/link/run（六场景 + sentinel，
        linux-x64；broker 由 harness 预置 vhost）；不推导 EF DLQ / Outbox / Kafka / CAP /
        认证权限租户链路
    Audit retention V1 (PostgreSQL fixed database):
        PG AotHost publish/link/run（linux-x64）：过期/边界/跨租户/hold/批次预算/purge 后
        sink 去重/receipt 导出幂等/receipt 恢复/缺能力九场景 + 总 sentinel，三类 fixture-only
        负控非零且无总 sentinel；真实身份/权限/Setting/generated HTTP 由 JIT P08 覆盖，不推导
        原生认证/Settings/Quartz，也不推导其他 ORM Provider/RID
    Agent Authoring 显式终态契约 8a.v1（#159，PR #160 已合并于 master `1bf4a7e7`）:
        ControlPlane JsonContracts AotFixture 原生 publish/link/run（linux-x64）：两个显式终态结构化往返
        （含读回 Status）、presence 七形态、两张闭码表、Stage A 词表与「重复 + 单一错 hash」优先级、
        四条披露示例逐条过正式 parser、必需 JSON 根可解析 + 反射兜底关闭；逐场景 sentinel 点名，
        9 条负控各自独立执行且非零无 sentinel，未知控制名在任何场景前退出
        验收入口 = 用户目录官方 SDK 10.0.114 + 隐式 ILCompiler 10.0.14；声明只覆盖实际跑过的样本，
        不外推 §10.1 全 23 行矩阵、其他 RID 或认证/审批/activation 链；GeneratedCrud/CapabilityEndpoint/
        Ticket/PostgreSql/RabbitMQ 五门禁已在 10.0.114 复验（2026-11-20 收敛，见 #123 矩阵），
        TenantTarget/GeneratedCrud/CapabilityEndpoint/Ticket/PostgreSql 另于 2026-12-01 在 S1+S3+S5+S6 集成树复验；
        AssetManagement/Procurement 仍按升级前工具链列账、未在 10.0.114 复验；默认 /usr/bin/dotnet 仍为 10.0.113 并命中
        error NU1903（GHSA-p3jp-9v83-76w9，修复版 10.0.14），复用该门禁的任务/CI 必须显式选 10.0.114

第一方授权内核（Framework/Infrastructure，逐项声明）:
    资源授权内核 (ResourceAuthorizationService + 冻结注册表 + Tenant/Owner/Acl/Policy 四模式评估):
        独立 AotHost fixture 原生 publish/link/run（linux-x64）：11 场景 + 总 sentinel
        （四模式允许/拒绝、Policy 无注册与 PolicyError、Deny 优先、批量、超管旁路、基线
        fail-closed 阶梯），三条组合冻结负控非零且无成功 sentinel，未知控制名退出 2；
        仅替换帧访问器/审计 sink/服务提供者/ACL store/owner/属性端口/策略叶子；不推导
        EF/PG ACL 存储、管理 HTTP、真实认证/租户链或其他 RID

EF Core persistence（EF-backed full hosts）:
    JIT-only（正式声明，#198）：运行时模型构建、迁移与开放泛型仓储需要动态代码；AOT 组合期由
    AddCrestEfCoreRepositories 确定性 fail-fast（NotSupportedException，消息点名 JIT-only/NativeAOT），
    不落入 DI 异常墙。EF 宿主按 JIT/trim 发布；SaaSHelpdesk.Web 原生 publish 成功但运行按设计拒绝。
    NativeAOT 业务持久化路径归 #197（PalORM）；未经原生 publish/link/run 前不得标 NativeAOT-verified

部分 Integrations:
    AOT capability separately declared

Legacy compatibility:
    may remain trimming/JIT-only
```

规则：

- `NativeAOT-verified` 必须有真实 `PublishAot` fixture，完成 native link 并执行原生产物；仅通过 trim analyzer、`PublishTrimmed` 或 source-generated JSON 测试不够。
- 支持声明逐项匹配真实证据：无原生执行门禁的入口不得标 `NativeAOT-verified`；尚未验证的写“未验证/待确认”，不得直接写成 trimming-verified（除非有对应 trim 证据）。
- 第一方 Runtime 新增或修改执行主链时，应同步维护其 NativeAOT publish-and-run 门禁。
- EF Core、ORM Provider、Plugin、消息中间件和外部 SDK 集成必须分别声明支持级别，不能从 Core 或上层 Host 的验证结果推导。
- Legacy compatibility 可以保留 reflection、trimming/JIT-only 路径，但必须隔离、明确标注且不得成为正式主链 fallback。
- 文档使用 `NativeAOT-verified`、`trimming-verified`、`JIT-only` 等可验证术语，禁止把“无明显反射”直接写成“NativeAOT-safe”。

---

## 构建与命令

```bash
# 解决方案是 .slnx 格式，根目录可直接运行
dotnet build
dotnet test

# 构建 / 测试单个项目
dotnet build src/Framework/Ddd/CrestCreates.Domain
dotnet test tests/Framework/Ddd/CrestCreates.Domain.Tests

# 运行单个测试
dotnet test --filter "FullyQualifiedName~CrestCreates.Application.Tests.Tenants.TenantAppServiceTests"
dotnet test --filter "FullyQualifiedName~SomeTestClass.SomeTestMethod"

# CodeGenerator 快速内循环：排除真实 MSBuild 消费方构建；完整验收仍运行不带过滤的套件
dotnet test tests/Tooling/CrestCreates.CodeGenerator.Tests --no-build --filter "Category!=MSBuild"
dotnet test tests/Tooling/CrestCreates.CodeGenerator.Tests --no-build --filter "Category=MSBuild"

# 运行示例应用
dotnet run --project samples/LibraryManagement/LibraryManagement.Web
dotnet run --project samples/SaaSHelpdesk/SaaSHelpdesk.Web

# 发布：默认 Trim；NativeAOT-verified 主链和 fixture 必须显式指定 CrestCreatesPublishMode=aot
dotnet publish samples/LibraryManagement/LibraryManagement.Web -c Release -r win-x64 --self-contained true
dotnet publish samples/LibraryManagement/LibraryManagement.Web -c Release -r win-x64 --self-contained true -p:CrestCreatesPublishMode=aot
```

构建关键点：

- SDK: .NET 11.0.100，`rollForward: latestMinor`，见 `global.json`（net11 升级，见 `memory.md` 2026-12-03 条目）。
- 主解决方案: `CrestCreates.slnx`，是 XML `.slnx`，不是 `.sln`。
- 分层解决方案在 `solutions/`，`solutions/CrestCreates.All.slnx` 是规范全量方案。
- 中央包管理: `Directory.Packages.props`。
- AoT / Trim 配置: `Directory.Build.Aot.props`，默认 `trim` 只代表默认发布模式；正式主链的 `NativeAOT-verified` 状态必须来自 `-p:CrestCreatesPublishMode=aot` 的 publish-and-run fixture。
- 测试项目在 `Directory.Build.targets` 中关闭 Trim / AoT，因为 Moq / DynamicProxy 不兼容。
- Source Generator 可通过 `-p:CrestCreatesCodeGeneration=false` 全局禁用。
- Source Generator 输出到 `obj/{config}/{tfm}/source-generators/`。

Tooling 关键点：

- CodeGenerator: `src/Tooling/CrestCreates.CodeGenerator/`，target `netstandard2.0`。
- BuildTasks: `src/Tooling/CrestCreates.BuildTasks/`，target `net11.0`。
- BuildTasks 使用者需 import `src/Tooling/CrestCreates.BuildTasks/CrestCreates.Modules.props`。
- CodeGenerator 测试中的 Attribute namespace 必须与生成器期望完全匹配。例：CanonicalHash 属性在 `CrestCreates.Metadata.Abstractions.CanonicalHashing`，不是 `CrestCreates.Metadata.Abstractions`。
- 生成器测试里的属性声明不要使用 `required`，否则 C# 编译器 CS9035 会先于生成器诊断触发。

---

## 项目结构

```text
CrestCreates/
├── src/
│   ├── Core/                    # Core.Abstractions + Core
│   ├── Framework/
│   │   ├── Modularity/          # 模块系统
│   │   ├── Ddd/                 # Domain.Shared, Domain, Application.Contracts, Application
│   │   ├── Infrastructure/      # Aop, Caching, Configuration, Security, Localization 等
│   │   ├── Api/                 # DynamicApi, OpenApi
│   │   ├── Web/                 # AspNetCore, HealthCheck, Authentication
│   │   ├── Modules/             # 平台/业务模块
│   │   └── Testing/             # 测试基础设施
│   ├── Metadata/                # Metadata.Abstractions, Metadata, ContextPack, Schema, Snapshot
│   ├── Metadata/Draft/          # DescriptorDraft（通用 Draft 已随 #131 归档）
│   ├── Runtime/                 # Capability, Workflow, HumanTask, Agent, Eventing, Audit 等
│   ├── Persistence/             # Data.EFCore, Data.FreeSql, Data.SqlSugar, MongoDB, Runtime.Persistence.PostgreSql 等
│   ├── Platform/                # Web, Platform, Platform.AspNetCore, Platform.All
│   ├── Tooling/                 # CodeGenerator, Metadata.Analyzers, BuildTasks, JsonContracts
│   └── Integrations/            # PluginSystem（实验）、MCP、CAP；ExternalApi/LegacyDatabase 已随 #131 归档
├── tests/                       # 按 src 分层镜像组织
├── samples/                     # LibraryManagement, SaaSHelpdesk
├── docs/
│   ├── design/
│   ├── Feature/                 # 含 CapabilityMap.md：项目定位、消费者、边界、证据与处理结论的唯一导航入口（#131）
│   ├── review/
│   └── superpowers/             # specs/ 和 plans/
├── solutions/                   # 分层 .slnx
├── 99_RecycleBin/               # 软删除回收站
├── memory.md                    # 平台闭环状态记录
├── AGENTS.md                    # 本文件，唯一指令入口
└── CLAUDE.md                    # 仅指向 AGENTS.md
```

注意：

- `.github/copilot-instructions.md` 中部分内容已过时，不要作为架构事实来源。
- 重大改动前查 `memory.md` 和 `docs/superpowers/specs/`。
- 新增模块、主链状态变化或重大架构决策后，应更新 `memory.md`。
- 永远不要直接删除文件或文件夹。移动到 `./99_RecycleBin/`，由人工确认删除。

---

## 依赖方向

```text
Core ← Core.Abstractions
  ↑
Framework/Ddd: Domain.Shared ← Domain ← Application.Contracts ← Application
Framework/Infrastructure: Aop, Caching, Security, Localization, MultiTenancy, Authorization...
Framework/Api: DynamicApi, OpenApi
Framework/Web: AspNetCore, HealthCheck
  ↑
Metadata: Metadata.Abstractions ← Metadata, ContextPack, Schema, Snapshot
Metadata/Draft: DescriptorDraft, Draft
  ↑
Runtime: Capability, Workflow, HumanTask, Agent, Eventing, Audit, DistributedTransaction
  ↑
Persistence: Data.EFCore, Data.FreeSql, Data.SqlSugar, MongoDB
  ↑
Platform: Web, Platform.AspNetCore, Platform.All
Tooling: CodeGenerator, BuildTasks
Integrations: PluginSystem（实验）, MCP, CAP（ExternalApi/LegacyDatabase 已随 #131 归档）
```

依赖边界由 `tests/Boundary/CrestCreates.DependencyBoundaries.Tests` 强制：

- Core 不引用上层 Framework / Metadata / Runtime / Persistence / Platform。
- Metadata.Abstractions 不引用 Framework / Runtime / Persistence / Platform。
- Runtime 不引用 Framework/Api、Framework/Web、Platform。
- Runtime 不引用具体 ORM Provider，如 FreeSql、SqlSugar。
- Persistence 不引用 Runtime 具体实现，如 Workflow、Agent、HumanTask。
- Tooling 不引用 Runtime 具体实现。

不要把领域抽象塞进 Web 层，不要把应用编排逻辑塞进仓储，不要把平台能力做成 sample 特例。

---

## 当前主链共识

### Dynamic API

主链必须是 Compile-time Generated。默认不能依赖 runtime reflection scanner / executor。

- 优先改 SourceGenerator、Generated Runtime、Generated Registry。
- 不要继续给 runtime scanner / executor 加新能力。
- 新测试优先验证 generated path。
- `DynamicApiScanner`、`DynamicApiEndpointExecutor`、runtime reflection fallback 不应再被当作一等公民长期维护。

Controller 生成器 `ControllerSourceGenerator`、`CrudControllerSourceGenerator`、旧 `[CrestService]` Minimal API 生成器与静态 compatibility 生成器均已归档（#129 S4）。正式链是 CapabilityEndpoint ExplicitHost/AppService HTTP 投影；正式 CRUD（`[GenerateCrudService(typeof(TEntity))]`）走 ExplicitHost 贡献（`AddGeneratedCrud` + Map 期汇总 + 每动作 typed binding/invoker/result mapper）。

### 旧链退出（#129 S4，随 PR #152 合并）

- `CrestCreates.DynamicApi.Legacy`、`CrestCreates.CodeGenerator.Legacy`、`CrestCreates.Web.Legacy` 已整体归档到 `99_RecycleBin/issue-129-controller-exit/`，不再属于解决方案、项目引用、analyzer/package 分发或 AOT/Trim 配置。
- SaaSHelpdesk 七个 AppService 与 LibraryManagement 的 Book/Category/Loan/Member 全部由正式 ExplicitHost 投影发布；样例 Host 不再调用旧 Add/Map。
- 正式路由冲突预检保留在 `MapCrestCapabilityEndpoints` 的批量预检中；旧 allowlist/route guard 随 Legacy 包归档。
- Ticket 与正式 fixture 不依赖 legacy 包；旧链不再参与构建和运行，旧输出形状专用测试已归档，业务/错误/权限/UoW/原生断言迁移到正式链。

### 模块系统

模块初始化主链依赖：

1. `CrestCreates.CodeGenerator`
2. `CrestCreates.BuildTasks`
3. 编译期生成的模块聚合初始化代码

不要把运行时扫描模块当作真实主链来设计。

### 代码生成双管线

| 管线 | 技术 | 作用域 | 输出 |
| --- | --- | --- | --- |
| Source Generator | Roslyn Analyzer | 逐项目编译期 | DynamicApi 端点、DTO、Repository、ORM Mapping、ObjectMapping、Permissions、Validator、CRUD Service、Module、Service 注册、BackgroundJobs、EnumDisplay、HealthCheck、Kafka、RabbitMQ、SchemaCapability、TenantDbContextFactory、TenantFilter、CompensationExecutor 等 |
| BuildTasks | MSBuild Task | 跨项目构建期 | ModuleManifest.json、ModuleAutoInitializer.g.cs、EntityPermissionsManifest.json |

BuildTasks 编译前链：

1. `ScanModulesFromSource`
2. `CollectModuleManifests`
3. `GenerateAggregatedModuleCode`

编译后任务：

- `ScanEntityPermissions`，`AfterTargets="Build"`。

### 平台能力

- Setting Management 已是正式平台能力。运行时可管理配置优先接 Setting Management，不要新造 ad-hoc 配置表。
- Feature Management 已是正式平台能力。关键决策：`Identity.SelfRegistration` 已替换为 `Identity.UserCreationEnabled`。
- 多租户统一使用 `TenantId` 作为上下文主键，不要混用 `TenantName`。
- 认证授权不要引入新的真相来源，不要复制 token / claims / permission 逻辑，优先复用现有身份、权限、租户上下文主链。
- 能力上下文契约（S3，2026-12-01）：`CapabilityContextRequirement`（Host/Tenant/Anonymous）与 `CapabilityIdentityRequirement`（None/Authenticated）是能力描述符的准入契约字段，落 `Metadata.Abstractions.DescriptorCapability`；`AppServiceHttpActionAttribute.Context` 经 HttpProjectionGeneration 编译期投影（Unspecified→Host；Tenant 同时派生 Authenticated；Anonymous+权限在生成期拒绝）。`ContextRequirementMiddleware` 位于授权之前 fail-closed（Tenant 空上下文 `CAPABILITY_CONTEXT_REQUIRED`、Authenticated 匿名 `UNAUTHORIZED`），进入正式 `AddCapabilityPipeline`。canonical hash profile 为 `capability-contract-hash-v2` / `capability-definition-hash-v3`（两字段 Order 40/41，Contract 覆盖）；`CapabilityContractSpec` 中两字段为 `AgentDraftUnsupported`（准入契约由源声明+生成器投影，不可草稿编辑）。授权单一真相（B1 类型化身份内核，2026-12-02）：身份规范化活在类型里——`TenantId`/`SubjectId` 构造期 trim、GUID 形折叠 lowercase "D"，`PermissionName` trim，`RoleId` 仅接受非空 GUID，`ProviderRoleKey` 为 `provider:role` 且保留角色名 trimmed 拼写；比较一律对规范拼写 Ordinal，大小写变体是不同身份。角色身份只取目录事实：准入按目录用户 Id 读取活跃成员关系并精确匹配解析租户，令牌角色名不参与身份主体准入（`IPermissionRoleResolver` 仅保留为名称→Id 解析端口）；管理面经仓储解析角色主体（允许停用角色，Ordinal + 租户复核）。授予行可见性由 `PermissionGrantCanonicality` 统一收口：存储身份列必须能经各自规范解析器往返，评估、列举与撤销共用同一可见性规则（历史非规范拼写对授权不可见、不可撤销）。provider key 按类型归一化——仅 User 授予把 GUID 折叠为身份（认证 provider 主体只经 provider role key 评估，Role 与认证 provider role 的名称保留 trimmed 拼写，两个拼写为同一 GUID 的不同角色名不得共享授权）；租户作用域授权写操作要求目标租户非空且等于当前绑定租户（超管也不例外），宿主上下文保留超管越权；PermissionChecker 租户只取 `ICurrentTenant.Id`（无 token claim 回退），`cc:auth_provider` claim 存在时过滤 User provider 授予；准入由 `ExecutionFrameMiddleware`/`UseExecutionFrame` 在授权前一次解析（B3）：帧携带目录身份事实、解析租户与主体租户绑定，租户上下文只接纳绑定匹配的主体（超管豁免），仅 `SkipTenantResolutionMetadata(allowTenantPrincipalWithoutContext: true)` 的端点（如 `/health`）在宿主上下文放行无绑定主体；`TenantBoundaryMiddleware` 已归档，不得回流。草稿快照与 PostgreSQL 治理存储保留两项准入契约及其 canonical hash。上下文契约只约束能力管线入口，不替代共享库行级隔离；不要在 Handler 内重复租户/身份判断。目录与授权存储（B2，2026-12-02）：唯一授权真相 = 宿主目录库 `PermissionGrants` 表；编译期 `PermissionCatalog` 是定义目录真相，`PermissionGrantManager.ValidateDefinition` 在写入前拒绝未定义（`NotDefined`）/不可授予范围（`ScopeNotAssignable`）/非法到期（`InvalidExpiry`），撤销故意跳过目录校验。`ExpiresAt` 由 `PermissionGrantStore` 读侧过滤；`IPermissionGrantPurgeService` 是清理端口；`IPermissionGrantAuditSink` 是审计端口（默认内部 Null 实现，Audit Logging 实体 sink 未实现）。`PermissionEvaluationCache` 进程内、epoch 防复活、寿命 = min(now+30s, 最近贡献授予到期) 且授予/撤销本地写后立即整体失效；单实例语义，跨实例失效延迟不在 B2 承诺，角色名解析在缓存外。`Permissions` 镜像表与 `PermissionSync*` 同步链已归档（B2-4），不得回流；Helpdesk provisioning 只在宿主目录库进行（B2-5），租户库不再持有授权行。宿主切换与租户库 schema 分离（B4，2026-12-02）：Helpdesk/ERP 的用户、角色、授予、刷新令牌、安全日志、租户目录仓储全部宿主绑定（`HelpdeskHostDirectory`/`ErpHostDirectory`，`services.Replace` 到宿主 `ConnectionStrings:Default` 上下文，不经请求租户路由）；租户库 context 只承载业务数据 + `SettingValues`/`FeatureValues`/`AuditLogs`（`HelpdeskTenantDbContext`/`ErpTenantDbContext`，各带独立 `TenantSchema/Migrations`，模型守卫禁止身份/授权/租户目录表）；身份写入沿用身份主链逐写自动保存语义（不包目录事务；目录 UoW 会与框架身份流内的租户绑定 Feature 读取冲突，被内核逻辑资源守卫正确拒绝）；既有 pre-B4 租户库不做迁移（无兼容期），重建租户库即得业务-only schema。
- 播种 provenance 与凭据策略（S5，2026-12-01）：默认权限播种必须有 reconciliation 契约——每授予一条 SettingValue provenance（`Helpdesk.PermissionDefaults.Grant|{providerType}|{providerKey}|{scope}|{tenantId}|{permission}`，`1`=已签发/`0`=运维撤销，Global scope 行、无 schema 迁移）；有记录→永不触碰、现存无记录→收养并记 `1`、遗留 Global 门户行→迁移 Tenant scope（reconciliation 删除该 provider 的全部遗留 Global 行，即使其租户替换或 provenance 已存在）、曾 provisioning 但缺行→记 `0` 不恢复、零证据→新授予。宿主种子口令 origin 记录（`CrestCreates.DataSeed.HostIdentity.PasswordOrigin|{tenantId}|{userName}`）：轮换仅当 stored==origin 且配置口令不同；无 origin 旧库只在 `VerifyPassword` 证明匹配时收养；首次创建宿主管理员时必须显式配置 `SeedIdentity:Password` 并通过正式身份口令策略，诊断只报告配置键。旧库无 origin 且哈希可由历史公共 bootstrap 口令证明的，由 Host 侧升级 seeder 轮换到配置口令；无法证明的运维口令保持不动。客户存在/活跃/租户匹配不变量统一在 `CustomerEligibilityChecker`（Domain/Services），staff 与门户入口共用。provenance 是播种契约，不是授权评估真相。
- 宿主启动管线与 options 语义（S6，2026-12-01）：宿主启动校验消费 `IOptionsMonitor<T>.CurrentValue`（与迁移/seeder 同一 DI IConfiguration，经全部 PostConfigure 与最终校验），不读裸 IConfiguration 快照；Program 以 `Configure<IConfiguration>` 绑定最终配置；Helpdesk 预检要求生效选项与执行侧读取的 `ConnectionStrings:Default`/`SeedIdentity:*` 逐项一致，PostConfigure 造成的分叉 fail-closed。Serilog 读取最终的 `CrestLoggingOptions`；启用的 SQL sink 连接串在 logger 构造前按格式校验，文件限额始终绑定、只按最终启用标志校验。SQL Server 日志 sink 延迟激活，logger 构造期只挂 `DeferredSqlServerSink`（≤10000 缓冲，丢弃计入 `crestcreates.logging.sqlserver.startup.dropped`），真实 sink 与 AutoCreateSqlTable DDL 在 `IHostedLifecycleService.StartedAsync`（全部 StartAsync/ValidateOnStart 之后）构建，异常传播 fail-closed；激活完成前 `UseCrestLoggingReadiness` 对非 `/health` 请求返回 503。OpenIddict 最终值守卫防 PostConfigure 绕过（issuer 绝对 HTTPS 无 query/fragment；lifetime 正值且 expiry 可表示为 DateTimeOffset，不用 int 尺度上限）。全部启动错误点名配置键且不泄露凭据。
- Agent Control Plane 是治理面，不是运行时执行面。它可以审查、预览、提交激活请求，但不能绕过授权、批准自身变更、直接执行 runtime handler 或突变 runtime registry。Activation 契约独立归 `CrestCreates.Agent.ControlPlane.Activation.Abstractions`，单向引用根 `ControlPlane.Abstractions`；根项目只保留 read/draft/review/package-preview 契约，完整工具门面与激活 JSON context 归激活项目，禁止类型转发或兼容双轨。
- Agent 治理面主链是 Authoring → deterministic review → Control Plane：authoring 只产出候选草稿；正式契约在 `src/Runtime/Agent/CrestCreates.Agent.Authoring*`、`CrestCreates.Agent.ControlPlane*` 与 `Metadata/Draft/CrestCreates.DescriptorDraft*`。review artifact 与 package/evidence artifact 持久化只提供完整性与证据绑定，不构成批准；activation request/gate 当前为内存实现，不等于 durable activation。
- Authoring 线契约是 `8a.v1`（#159）：`outcome` 是必需判别式，`drafts` / `unsupported` / `needsClarification` 三终态互斥，禁用成员按**是否出现**判定（`null`/`{}`/`[]`/有内容同等被拒），两张码表封闭且 Ordinal 比较。`outcome` 与 `Status` 不一一对应：只有成功态（`Succeeded`/`SucceededWithDiagnostics`）绑定 `DraftSetId = Plan.PlanId` 且草稿 ≥1；`Blocked`（hash 不匹配或任一 item 原子校验失败）零草稿、`PlanId`/`DraftSetId` 为空串，两个显式终态才是固定占位身份。解析固定为两阶段：Stage A 读原始信封事实（解码失败、逐层重复、未知/别名成员、presence、Kind），Stage B 用严格 source-generated DTO 投影值——顺序决定归因，不得调换。新增终态必须是「词表 + 码表 + JSON 根闭包 + 原生场景」同批变更，不允许只加状态名。**`Blocked` + intent-level 诊断码是历史归因，永远不计为 `8a.v1` 覆盖**；覆盖只接受显式终态 + 合法码 + 非空条目 + 零草稿/零评审通过/零保存/零 gate 调用，且「不支持意图得到 drafts」仍是拒绝。
- 能力地图与长尾裁定（#131）：`docs/Feature/CapabilityMap.md` 是「项目存在」与「能力交付」的唯一导航面。每条记录四维分开写：定位 / 功能状态 / 执行证据 / 处理结论。新增生产 csproj 必须同时在地图项目索引登记并附准入理由（为什么既有项目不能承载、层次与依赖边界、消费者或静态聚合目的、唯一装配入口、验证方式、支持级别、责任、未交付时的退出条件），由 `CapabilityMapCoverageArchitectureTests` 强制；缺记录即门禁失败。归档项落 `99_RecycleBin/<issue-slug>/` 并保留原相对路径与 README，由 `ArchivedProjectRegressionArchitectureTests` 禁止回流。实验能力（FileManagement 本地/内存元数据、PluginSystem 动态 DLL 装载）不得被宣传为已交付平台能力；PluginSystem 动态装载执行面属 JIT-only，功能执行未验证。地图不复制 ORM 支持表，ORM 组合证据唯一来源仍是 `docs/Feature/OrmProviderSupportMatrix.md`。
- TenantId 是租户上下文唯一主键（#131）：`ICurrentTenant.Id` 为权威；`ITenantInfo.Name` / `Tenant.Name` / `TenantName` 只能用于展示、日志、DTO 与名称检索。名称可以进入解析入口，但必须经既有 tenant repository/provider 查询得到实体、保留入口既有 active/lifecycle 校验，再以实体 Id 进入上下文、claim、授权/隔离与缓存/连接分区；禁止 `TenantId = tenant.Name`、`ChangeAsync(name)`、名称写入 `tenantid`/`tenant_id` claim、名称进入过滤表达式或缓存前缀；查不到 Id 时不得退回名称或 host。守卫位于 `tests/Boundary/CrestCreates.DependencyBoundaries.Tests/TenantIdentityArchitectureTests`：按项目真实引用闭包分析、名称源按成员身份绑定、身份出口由端口表加参数名网覆盖、有限值流加同项目与第一方跨项目 helper 内联、权威来源结构断言锁定主链；敏感节点绑定失败出 TI900，不静默跳过。它是仓库级有限模式守卫，不是通用安全数据流分析器；生成器模板字符串不算已绑定符号，实际生成端点仍由各自 fixture 断言。Resolver 接受 `X-Tenant-Id: <名称>` 是合法兼容入口，不视为违规，也不得为它新增第二套身份真相来源。
- JsonContracts 工具链（`src/Tooling/CrestCreates.JsonContracts.BuildTasks`、`.BuildTasks.Core`、`.Tool`）：构建期生成确定性 JSON contract roots，由官方 STJ Source Generator 消费；禁止 runtime reflection / scanner fallback。属构建期 Tooling，不是运行时组件。
- 正式 CRUD JSON 编译契约（#128，PR #150 已合并）：`[GenerateCrudService(typeof(Entity))]` 声明 → CRUD precompile（普通 Compile 输入）→ JsonContracts root 闭合 → 官方 STJ，同一 CoreCompile；`AddGeneratedCrud()` ExplicitHost 激活（每程序集贡献 + handler module + per-Host JSON configurator），`MapCrestCapabilityEndpoints` 在端点注册前做一次能力注册表权威汇总，必需 identities/JSON root 缺失即 fail-closed（反射 resolver 不作数）；typed query adapter 静态执行（按原生探针矩阵，decimal 过滤为 operator-free 形态）、typed 无 fallback 结果契约、失败路径错误 DTO（ProblemDetails）在闭包内。支持声明：**正式 CRUD + JSON 主链 NativeAOT-verified（linux-x64）**——fixture publish/link/run 15 场景 + 表达式树构造探针 + 两变异反例 + 分场景/总 sentinel；EF/其他 ORM 的查询翻译与 UoW 组合、Windows/macOS 等其他 RID **未验证**（逐项声明，不整体背书）。
- Ticket 正式 AppService HTTP 投影（#129 S5，PR #152 已合并，merge commit `2f4c5402`）：`tests/Framework/Api/CrestCreates.TicketHttpProjection.AotFixture` 使用真实 `TicketAppService`/DTO/validator 与正式生成 bundle，仅替换内存 Ticket/SLA/Setting/User 持久化叶子与 fixture identity/permission/failure presenter，Setting Management 消费正式装配链（`AddSettingManagement` + Helpdesk 定义 provider，2026-12-01 复验 6/6）；支持声明 **Ticket 正式 HTTP 主链 NativeAOT-verified（linux-x64）**——publish/link/run，15 场景（create/get/all/by-customer/update stamp/assign+active SLA/resolve/close/delete If-Match/unknown 404/invalid body zero-business/permission 403/business failure/metadata rejection）+ 总 sentinel；五个原生控制（绿色 + wrong-expectation + wrong-validation-status + late-validation + decoy-metadata），失败控制 exit 1 无 sentinel；零业务由业务入口/UoW/仓储写计数器独立断言，metadata 负例锁定 Ticket owner/11 identities/目标 root。不推导 EF/PostgreSQL、真实认证/租户、整个 SaaSHelpdesk 或 Library HTTP；Library 完整 HTTP 仍未验证，其他 RID 未验证。
- 租户数据库目标与执行令牌端口：目标目录/租约/受验证连接生命周期已升格平台能力（S1，2026-12-01 落地）。协议核心在 `src/Persistence/CrestCreates.Data.TenantTarget`（EF-free，只消费 `DbConnection`/`DbTransaction`/连接串；目录端口 `ITenantDatabaseTargetDirectory` 以 `ReserveAsync` 为唯一变更入口、方言端口 `ITenantDatabaseDialect` 供共享目录锁与会话身份读取、`TenantDatabaseTargetGuard` 迁移窗口租约、`TenantDatabaseConnectionProtocol` 开前结构绑定 + 开后失配即关闭）。`CrestCreates.Data.EFCore` 单向引用并提供薄转发适配器：`ITenantMigrationTargetGuard`（由 `EfCoreTenantSchemaMigrator` 在 baseline/migrate 前后取放）经 `EfCoreTenantMigrationTargetGuard` 转发，EF 拦截器经 `TenantDatabaseConnectionInterceptor` 转发；`UnitOfWorkExecutionTokenAccessor` 与 `CrestCreates.MultiTenancy.Abstract` 的 `ICurrentUnitOfWorkExecutionTokenAccessor` 不变。provider 专属方言（如 PostgreSQL `system_identifier` + database + schema、advisory lock、`current_schema()` 取原值不得二次归一）仍由消费方供给，平台不内置方言；不要另起第二套目标真相来源、「迁移前检查」或在 Handler 内拼目标键。支持声明：协议核心 **NativeAOT-verified（linux-x64，仅 fixture 已执行场景）**——`CrestCreates.Data.TenantTarget.AotHost` publish/link/run 7 sentinel + no-close/second-connection/rebind-bypass 三条负控 + 未知控制拒绝（#123 矩阵 §2.1/§五）；DbContext 入口与 EF 适配器为 JIT 覆盖，不推导 EF Core 原生能力。Helpdesk/ERP 消费方在 S2 迁移前仍按样例本地实现运行，S2 完成后归档样例本地目录/键/拦截器并加边界守卫。
- `src/Persistence/CrestCreates.Runtime.Persistence.PostgreSql`：承载 runtime state、Control Plane reference data、review/package artifact 持久化与 additive migrations，并提供原生 AotHost 证据。目录位置在 Persistence 依赖层，实际职责跨运行时与控制面持久化；引用仍受依赖边界测试约束。

---

## 常用生成属性

| 属性 | 作用 |
| --- | --- |
| `[CrestModule]` | 模块声明，进入 BuildTasks + SourceGenerator |
| `[CrestService]` | 服务 DI 注册 + Dynamic API 端点生成 |
| `[Entity]` | Repository、DTO、权限、QueryBuilder 生成 |
| `[GenerateCrudService]` | 实体 CRUD 服务生成 |
| `[GenerateRepository]` | 仓储生成，可指定 ORM |
| `[GenerateObjectMapping]` | 编译期对象映射，替代 AutoMapper |
| `[MapFrom]` / `[MapIgnore]` / `[MapName]` | 对象映射属性级控制 |
| `[MapConvert]` | 自定义类型转换器 |
| `[DynamicApiRoute]` / `[DynamicApiIgnore]` | Dynamic API 路由定制或排除 |
| `[UnitOfWorkMo]` | AOP 事务边界，Rougamo/Fody |
| `[CacheMo]` | AOP 缓存拦截 |
| `[PermissionMo]` | AOP 权限拦截 |

---

## 代码规范

- 类名、接口名、属性名、方法名使用 PascalCase。
- 类名必须是名词或名词短语。
- 异步方法以 `Async` 结尾。
- 私有字段使用 `_camelCase`。
- 命名空间避免与第三方库冲突，例如使用 `CrestCreates.Data.EFCore`，不要使用 `CrestCreates.Infrastructure.EntityFrameworkCore`。
- 注释只解释复杂逻辑或设计意图，不写显而易见的注释。

实现偏好：

- 优先代码生成，不优先反射。
- 优先强类型，不优先字符串拼装。
- 优先 contributor / definition / descriptor / provider 模式，不散落拼 cache key、route、provider 语义。
- 优先收口主链，不优先横向扩展模块名。
- 公共 API 不暴露内部基础设施细节。
- Facade / AppService 负责编排，不复制核心运行时逻辑。
- Shared execution core 负责循环、状态迁移、持久化、终态事件等重复行为。

---

## 测试要求

测试基础设施：

- xUnit 2.9.3 + FluentAssertions + Moq + AutoFixture。
- 集成测试使用 `WebApplicationFactory<Program>` + 长驻外部测试服务（不再使用 Testcontainers）。
  服务由 `infra/docker-compose.test-services.yml` 预置，连接经环境变量注入（对照表见 `infra/README.md`），
  缺失即确定性失败；共享 helper 在 `tests/Shared/CrestCreates.TestServices/`。
  故障注入（CAP/Health 停启服务）只操作专属实例，经 podman/docker CLI 停启，禁止指向共享实例。
- 每测试独立 schema，命名形如 `itest_{guid}`；需要整库隔离的用例创建一次性数据库并在结束时删除。
- 环境裁定（用户 2026-12-01）：测试环境不使用 MSSQL，统一单一 PostgreSQL。SQL Server 专属用例
  （如 `SqlServerSinkDdlTimingTests`，opt-in `CREST_LOGGING_TEST_SQLSERVER_CONNECTION`）保持确定性
  跳过并声明「真实 DDL 时序未验证」，不得为其 provision MSSQL 实例。
- 测试基类在 `tests/Framework/Testing/CrestCreates.TestBase/`。

测试基类结构是扁平型，不是线性链式：

```text
TestBase
├── DomainTestBase
├── ApplicationTestBase
├── IntegrationTestBase
│   └── ApiTestBase<TStartup>
```

测试原则：

- 测试信号必须和正式主链一致。
- 如果主链已 AoT 化，不要大量维护 runtime reflection path 测试。
- 优先真实集成测试覆盖认证链路、租户链路、Dynamic API 主链、Setting Management、Feature Management、权限与上下文联动。
- 新增测试前先问：这条路径还是不是正式主链？这个测试会不会误导后续维护者继续修 legacy path？
- 生命周期事件应在持久状态变更之后发布。
- 区分顺序幂等、并发安全和分布式 exactly-once，不要用弱测试暗示强保证。

---

## 当前平台状态

以 `memory.md` 为最新状态记录。当前关键共识：

- vNext 权限内核 B1+B2（已提交 `597bc42e`，2026-12-02）：B1 类型化身份内核 + B2 目录库授权存储/目录/评估缓存
  已落地并通过串行回归（Application 348/348、SaaSHelpdesk 327/327、Runtime.Persistence.PostgreSql 499/499、
  OrmProviders 411/411、DependencyBoundaries 307/307、DynamicApi 179/179、Capability 190/190、
  TicketHttpProjection 7/7、AssetManagement 29/29、ErpManagement 10/10，构建 0 错误）。性能基线
  （JIT 宿主，单实例语义，不构成 AOT 声明）：缓存命中 9.8 µs、冷评估 21.5 µs（kernel）/ 508.2 µs（真实 PG）、
  撤销后下一检查 p99 35.2 µs；门禁 `PermissionKernelPerformanceBaselineTests` + `PermissionKernelDirectoryLatencyTests`
  （预算 250 µs / 2 ms / 5 ms / 20 ms）。B2-4 镜像/同步链、B2-5 租户库播种通道已归档 `99_RecycleBin`；
  B2-5 顺带修复 Helpdesk 迁移基线逐迁移盖戳（PostgreSQL 42701）。B3 准入帧与超管事实已落地
  （已提交 `1f5039b4`）：`ExecutionFrameMiddleware`/`UseExecutionFrame` 为唯一准入点（Authentication 后、
  Authorization 前），发布 immutable `ExecutionFrame`（AsyncLocal），`PermissionChecker` 帧化（无帧 fail-closed、
  超管旁路留痕）；超管事实只认目录 `IsSuperAdmin`（claim 不参与），租户引导管理员为普通主体零授予；
  退役 `TenantBoundaryMiddleware` 归档 `99_RecycleBin`，守卫 `AdmissionDecisionPointArchitectureTests` ADM01–06。
  B3 串行回归：Application 367/367、SaaSHelpdesk 328/328、Runtime.Persistence.PostgreSql 499/499、
  OrmProviders 411/411、DependencyBoundaries 313/313、DynamicApi 179/179、Capability 189/189、
  IntegrationTests 101/101（排除环境缺参的 HealthConnectivity）、ErpManagement 10/10、AssetManagement 29/29、
  TicketHttpProjection 7/7（含原生 publish/link/run linux-x64）。实施细节见 spec §16/§17。
- vNext 权限内核 B4 宿主切换（已提交 `05917c16`，2026-12-03）：Helpdesk/ERP 身份与授权仓储全部宿主绑定
  （`HelpdeskHostDirectory`/`ErpHostDirectory`，`services.Replace` 到宿主 `ConnectionStrings:Default` 目录上下文；
  `IAuditLogRepository` 保持租户绑定），租户库 context 分离为业务-only（`HelpdeskBusinessDbContext` +
  `HelpdeskTenantDbContext`、`ErpBusinessModelConfiguration` + `ErpTenantDbContext`，独立 `TenantSchema/Migrations`；
  ERP 租户目标等于宿主目标时共享宿主全上下文）；`TenantDbContextFactorySourceGenerator` 跳过抽象模型基类；
  `AgentAppService` 去 UoW、身份行创建走框架身份主链逐写自动保存（目录 UoW 与身份流租户绑定 Feature 读取
  冲突被内核逻辑资源守卫正确拒绝，草稿归档 `99_RecycleBin/issue-vnext-permission-kernel-b4-directory-uow/`）；
  模型守卫 `TenantSchemaModelGuardTests`（Helpdesk/ERP）断言租户模型无身份/授权/租户目录表；
  `DualTenantHttpAcceptanceTests` 8/8（Agent 创建落宿主目录且租户库无 `Users`、回填不建租户授权表、
  撤销不复活、租户管理员不可达 Global scope）。B4 串行回归：Application 367/367、SaaSHelpdesk 329/329、
  Runtime.Persistence.PostgreSql 499/499、OrmProviders 411/411、DependencyBoundaries 313/313、
  DynamicApi 179/179、Capability 189/189、IntegrationTests 101/101（排除环境缺 Redis 的 HealthConnectivity）、
  ErpManagement 11/11、AssetManagement 29/29、CodeGenerator 440/440 + MSBuild 48/48、
  TicketHttpProjection 7/7（1 JIT + 6 原生 publish/link/run linux-x64，证据 JSON 重写：矩阵 gateExit 0、
  五负控非零无 sentinel）。诚实边界：pre-B4 租户库不迁移（无兼容期）；Helpdesk/ERP 上下文仍承载宿主全模型
  （目录库）；身份写为逐写自动保存、无目录事务；B4 未新增原生门禁。实施细节见 spec §18。
- vNext 权限内核 B5 语料收尾 + 证据同步 + 全量回归（已提交 `4d00d1e9`，2026-12-03）：active `src/`/`samples/`
  无归档权限类型引用；§11 八件守卫映射到位（租户 schema 模型守卫、B2-5/B4 归档守卫、
  `PermissionIdentityArchitectureTests`、ADM01–06、目录/授予校验与 Ticket 元数据负控）。B5 回归暴露并修复
  两处宿主/夹具缺口（非内核缺陷）：`ExecutionFrameMiddleware`/`UseExecutionFrame` 从 `CrestCreates.Web`
  迁入 `CrestCreates.AspNetCore.Authorization`（Asset AOT 宿主链不引入 Platform/OpenIddict，ADM 白名单与
  中间件测试同步）；Asset 非 HTTP 派发在 B3 帧化后缺帧被 fail-closed——`AssetGoldenExecutionFrame` 改委托
  执行契约 `RunAsync`（AsyncLocal 帧在辅助方法 `await` 后不回流，帧发布与动作必须同处向下传播 scope），
  outbox 消费者经 scoped `AssetExecutionFrameScope` 执行并规避 CCOCA004；Database.Migrations 冒烟夹具三处
  修复。B5 gate（SDK 10.0.114 + 长驻 PG16/RabbitMQ，linux-x64，严格串行）：构建 0 错误，**91 套件全部
  EXIT 0**（Application 367、CodeGenerator 488、PostgreSql 499、OrmProviders 411、ControlPlane 636、
  Tools 408、SaaSHelpdesk 329、DependencyBoundaries 313、Capability 189、DynamicApi 179、Asset E2E
  148+2 skip、IntegrationTests 101 排除环境缺 Redis 的 HealthConnectivity 等），16 个原生 publish/link/run
  门禁全通过（含 §11 指定的 CapabilityEndpoint 13/13；AssetManagement 3/3 与 Procurement 9/9 本轮在
  10.0.114 补验）。诚实边界：仅 linux-x64；B5 未新增原生门禁、不扩大任何 NativeAOT 声明。
  实施细节见 spec §19。
- vNext 权限内核 R1 资源授权契约 + 冻结注册表 + 默认评估器（已提交 `72d22769`，2026-12-03）：
  `ResourceRef`（`Domain.Shared.Permissions`）、`ResourceDataScopeMode`（`Tenant`/`Owner`/`Acl`/`Policy` 一次
  定型）、闭合决策码表（`Allowed`…`PolicyError`，数值 0–9 回归钉死）、`ResourceAuthorizationRequest`/
  `BatchRequest`/`Result`、`IResourceAuthorizationService`（单条 + 批量索引对齐）、`IResourceOwnerProvider`
  （null 即拒绝、异常不转 allow）、`ResourceAuthorizationDefinition`/`IResourceAuthorizationDefinitionProvider`
  落 `CrestCreates.Authorization.Abstractions`；`ResourceAuthorizationRegistry`（singleton，组合期聚合、
  Ordinal 去重即启动失败、只读 `Find`、无运行时注册/无反射）与 `ResourceAuthorizationService`（scoped，帧
  唯一主体来源）落 `CrestCreates.Authorization`。评估顺序：未认证 → 超管旁路（留痕）→ 未注册类型 →
  租户失配（双 null 宿主放行）→ 动作权限（L1 前置防御纵深，provider 不调用）→ 模式（`Tenant` 允许 /
  `Owner` provider 与帧 SubjectId 比对 / `Acl`/`Policy` 固定 fail-closed）。审计复用
  `IPermissionDecisionAuditSink`（事件 additive 增 `ResourceType`/`ResourceId`/`ResourceDecisionCode`；
  允许不记录、拒绝/bypass 记录、批量聚合一条、sink 故障不翻转决策）。单元 27/27 + 架构守卫 RES01–RES04
  （`ResourceAuthorizationArchitectureTests`）；R1 串行回归（SDK 10.0.114，`cc-s1-pg` + `cc-s1-rabbitmq`）：
  构建 0 错误，Application **394/394**、DependencyBoundaries **317/317**、Capability **189/189**、
  DynamicApi **179/179**、SaaSHelpdesk **329/329**、IntegrationTests **101/101**（排除 HealthConnectivity）、
  Asset E2E **148+2 skip**、AssetManagement **29/29**、ErpManagement **11/11**。诚实边界：R1 未进入原生
  执行链、不新增 NativeAOT 覆盖（AOT 兼容性仅为设计约束，未验证）；`Acl`/`Policy` 模式在 R1 只有契约与固定
  拒绝（ACL 已由 R2 落地，见下一条；R3 未开始）；业务 Handler 接入不在 R1。实施细节见 spec §20。
- vNext 权限内核 R2 ACL 存储 + 管理面 + Acl 模式评估（本地完成、未提交，2026-12-03）：`ResourceAclEffect`
  （Allow=1/Deny=2，0 未定义）、`ResourceAclRecord`（结构守卫：身份非空、效果已定义、**Deny 仅 User**）、
  `ResourceAclEntry : Entity<Guid>` + `IResourceAclRepository`/EF 实现、`ResourceAclEntries` 表落宿主目录库
  （`CrestCreatesDbContext` 六列唯一索引；Helpdesk/ERP 宿主 DbContext + `AddResourceAclEntries` 迁移；租户 schema
  模型守卫禁止该表）；`ResourceAclCanonicality` 统一行可见性（全身份列规范拼写才可评估/列举/撤销，非 User Deny
  行不可见；`DeleteForResourceAsync` 按 tenant/resource 身份列清理）。`IResourceAclManager` 为唯一写路径（绑定
  租户=目标租户、宿主上下文拒绝、超管不例外；权限名须在冻结目录；幂等 upsert；`ResourceAclAuditEvent` 经
  `IResourceAclAuditSink` 默认 Null）。Acl 分支评估：帧无租户 → `DeniedByAcl`；匹配 User Deny 立即拒绝、任一
  Allow → Allowed、否则拒绝；`AuthorizeManyAsync` 按 resourceType 分组一次预取（无 N+1）；store 异常传播；
  `Policy` 仍固定拒绝（R3）。管理 HTTP：`/api/resource-acls` 四端点（entries POST/DELETE/GET、by-resource
  DELETE），`Context=Tenant`，读/写=`PermissionManagement.Read`/`Manage`，`ResourceAclHttpProjectionAnchor`
  ExplicitHost 投影。证据：单元 +24（manager 13 + evaluator 11）、守卫 RES05/RES06、`DualTenantHttpAcceptanceTests`
  **12/12**（4 条 ACL 真实 HTTP：宿主目录往返/幂等 Deny/单行+批量删除、跨租户隔离、Deny+Role 400
  `Crest.Request.InvalidArgument`、未定义权限 400、无租户头宿主 403 `Crest.Auth.Forbidden`、无授予用户 403）。
  R2-9 串行回归（SDK 10.0.114，`cc-s1-pg` + `cc-s1-rabbitmq`，一次一个套件）：构建 0 错误；SaaSHelpdesk
  **333/333**、Application **418/418**（R1 394 + ACL 新增 24）、DependencyBoundaries **319/319**（R1 317 +
  RES05/RES06）、OrmProviders **411/411**、Runtime.Persistence.PostgreSql **499/499**、Capability **189/189**、
  DynamicApi **179/179**、IntegrationTests **101/101**（排除环境缺 Redis 的 HealthConnectivity）、Asset E2E
  **148+2 skip**、AssetManagement **29/29**、ErpManagement **11/11**。回归修复三处宿主/测试侧缺口：池调参只
  应用于可解析的 Npgsql 连接串（AMQP URL/Redis 端点原样透传）、`AuthorizationStartupTests` 最小宿主补
  `Mock.Of<IResourceAclRepository>()`、Asset 宿主补 `AssetResourceAclRepository`（内存 ACL 仓储，canonical
  可见性与 `DeleteForResourceAsync` 语义与 EF 实现一致）并注册。
  宿主上下文澄清：seed 创建名为 "host" 的真实租户行，`X-Tenant-Id: host` 是宿主租户绑定上下文；未绑定上下文才是
  被拒对象。诚实边界：R2 未新增原生覆盖（ACL 仅 EF/PG 宿主目录库 JIT 验证）；因 AssetHostModule 改动复跑既存
  Asset 原生门禁（AotFixture 真实 publish/link/run）**3/3** 通过（linux-x64），不扩大任何 NativeAOT 声明；
  判定仅按 (tenant, resource, permission, subject)，无继承/条件/动作级 Deny；R3 未开始；测试侧顺带修复长驻
  PG 连接池容量竞态（`ExternalTestServices` 收紧 `ConnectionIdleLifetime=10`/`ConnectionPruningInterval=2`）。
  实施细节见 spec §21。
- vNext 权限内核 R3 ABAC 策略贡献 + 资源属性端口 + Policy 模式 + 原生门禁（本地完成、未提交，2026-12-03）：
  `IResourceAuthorizationPolicy`（`EvaluateAsync(ResourcePolicyContext)`）+ 闭合判决表 `ResourcePolicyVerdict`
  （Deny=0/Allow=1）+ `ResourcePolicyContext`（帧 SubjectId/TenantId/权限/ResourceRef/帧角色事实/`object?`
  资源快照）+ `IResourceAttributeProvider`（`FindSnapshotAsync`，DI 解析，null 交策略裁量）落
  `Authorization.Abstractions`；策略是代码——无 DSL/外部 PDP/运行时注册。定义构建：`ResourceAuthorizationDefinition`
  增 `AttributeProviderType`/`Policies`，`WithPolicy<TPolicy>(permission)`/`WithAttributeProvider<TProvider>()`
  仅 Policy 模式合法（非 Policy 携带即 Build 失败），同 `(权限, 策略类型)` 重复即 Build 失败、同权限多策略按声明
  序评估；DI `AddResourceAuthorizationPolicy<T>()`/`AddResourceAttributeProvider<T>()`（scoped，
  `PublicConstructors` 注解）。评估（前置阶梯不变）：该 (资源类型, 权限) 无注册策略 → `DeniedByPolicy`（无放行
  路径）；属性端口/策略异常、未定义判决、非调用方取消 → `PolicyError`（调用方取消传播）；任一策略 Deny 立即拒绝
  （Deny 优先于任意 Allow），任一 Allow 且无 Deny → `Allowed`，全 Deny → `DeniedByPolicy`。证据：单元
  `ResourcePolicyEvaluationTests` + registry 扩充（Application **443/443**，R2 418 + 25）；守卫 **RES07**
  （策略/属性端口消费点白名单四文件、`new ResourcePolicyRegistration(` 仅定义文件、Authorization 源码禁运行时
  扫描/反射激活）——§11 守卫⑦（资源类型/策略注册冻结且编译期闭合）自此闭环；RES05/RES06 白名单补 Asset 内存
  ACL 仓储两文件。**原生门禁**：新增 `CrestCreates.Authorization.AotHost` + `.AotFixture.Tests`（linux-x64
  skip 守卫），真实 publish/link/run **11 场景 12 sentinel** + 三条组合冻结负控（重复策略/非 Policy 携带策略/
  非 Policy 携带属性端口）exit 1 无成功 sentinel + 未知控制 exit 2；门禁 **1/1（35s）**。R3-5 串行回归
  （SDK 10.0.114，linux-x64，一次一个套件）：根解决方案（含新登记项目）构建 0 错误；Application **443/443**、
  DependencyBoundaries **320/320**（注 `CREST_RUNTIME_PG_CONNECTION` 指向 `cc-s1-pg` 5497）、Authorization
  原生门禁 **1/1**。诚实边界：NativeAOT 声明只覆盖该 fixture 实际执行的 11 场景/12 sentinel 与其自身源码无 IL
  警告（闭包内 `CrestCreates.Caching/RedisCrestCache` 的既有 IL2026/IL3050 属既有债务、fixture 不触达 Redis），
  不推导 EF/PG ACL 存储、管理 HTTP、真实认证/租户链、其他 RID；Policy 无批量属性预取；业务 Handler 接入不在
  R 轨道；R 轨道 R1–R3 至此全部落地。实施细节见 spec §22。
- #198 EF 全宿主 NativeAOT 阻断收口（本地完成、未提交，2026-12-03）：裁定 EF-backed 全宿主为 JIT-only
  （EF Core 官方 AOT 仍实验性，全宿主启动依赖运行时迁移/模型构建/OpenIddict EF 存储），原生持久化归 #197
  PalORM。新增 `AddCrestEfCoreRepositories()`（`CrestCreates.Data.EFCore.Extensions`）统一开放泛型仓储注册，
  并以 `RuntimeFeature.IsDynamicCodeSupported` 在组合期抛确定性 `NotSupportedException` 取代开放泛型 DI 异常墙；
  5 处注册点收口（`EfCoreOrmModule`、`AddCrestWeb`、ERP/Helpdesk `EntityFrameworkCoreModule`、Helpdesk 测试夹具）。
  证据（SDK 10.0.114，linux-x64，严格串行）：构建 0 错误；OrmProviders 415/415（+4 新 guard 单测）、
  SaaSHelpdesk 333/333（前两轮为环境 inotify 耗尽假失败，`DOTNET_USE_POLLING_FILE_WATCHER=1` 重跑全绿）、
  ErpManagement 11/11、Web.Tests 184/184、IntegrationTests 101/101（排除环境缺 Redis 的 HealthConnectivity）；
  SaaSHelpdesk.Web AOT publish EXIT 0，原生运行 **exit 134** 且仅输出 JIT-only 守卫消息（`VerifyOpenGenericAotCompatibility`
  0 次）；六套既有原生门禁复跑全绿（Authorization 1/1、CapabilityEndpoint 13/13、GeneratedCrud 28/28、Ticket 7/7、
  Asset 3/3、Procurement 9/9）。诚实边界：原生宿主不可运行是设计内 fail-fast，不构成原生执行覆盖；六套门禁为
  复跑，不新增 NativeAOT 声明，不推导其他 RID/Provider；#197 未开始。
- #55 pinned-scope 依赖消除（本地完成、未提交，2026-12-03）：interceptor provider 解析唯一路径收口为
  `IServiceProviderAccessor` 契约（`Aop.Abstractions` 新增 null-safe `ResolveService<T>`；`MethodContextExtensions`
  与 `PermissionMo`/`CacheMo`/`MultiTenantMo`/`AuditedMo` 四拦截器同口径，权限门缺 accessor 仍 fail-closed）；
  删除 `builder.Host.UsePinnedScopeServiceProvider()` 宿主钩子与 `DependencyInjection.StaticAccessor`/
  `Rougamo.Extensions.DependencyInjection.*` 包引用（AOP 项目改引 `Rougamo.Fody`）。移除后 Development 真实
  DI 校验（`ValidateScopes/ValidateOnBuild`）生效：SaaSHelpdesk 测试侧根 provider scoped 解析全部改为
  `CreateScope()`；`AddCapabilityRuntime()` 拆出 opt-in `AddCapabilityDescriptorGovernance()`（校验器 + binding
  status contributor 依赖描述符治理组合），Asset/Procurement 描述符宿主显式调用。证据（SDK 10.0.114，linux-x64，
  严格串行）：构建 0 错误；SaaSHelpdesk 333/333、Application 443/443 等 10 套件全绿；六套原生 publish/link/run
  门禁复跑全绿（Authorization 1/1、CapabilityEndpoint 13/13、GeneratedCrud 28/28、Ticket 7/7、Asset 3/3、
  Procurement 9/9）。诚实边界：SaaSHelpdesk.Web 原生 publish/link 成功（EXIT 0）且 pinned replacer exit 134
  消失（日志零 pinned 痕迹），但原生启动被既有开放泛型仓储 DI AOT 限制阻断（`IRepository<T, Guid>` 值类型
  泛型无法在 AOT 建 call site），EF 全宿主原生执行仍未验证；六套门禁为既有 fixture 复跑，不新增 NativeAOT
  声明，不推导其他 RID/Provider/认证链组合。
- ERP 示例可靠性与测试基础设施（#190，已合并：PR #190 → master `976ec0fa`，四提交 `3a893fa1`/`13397296`/
  `51e8ccf8`/`7cb4fdb2`）：ERP 出站唯一主链（业务 EF UoW 内借受管 Npgsql 事务追加 Outbox，正式
  `AddRabbitMqEventBus` 发布等 confirm，订阅提交 Inbox 后 ACK）+ 报工/结算/MES 持久幂等（操作 ID+指纹+可回放
  结果，同键异参 409）；收货投递状态租户隔离，死信受控重投（保留原消息身份/fencing token）；审计
  canonical PG sink 唯一持久层 + 按记录租户投影；全项目测试退出 Testcontainers 改长驻服务
  （`infra/docker-compose.test-services.yml`，故障注入经校验容器租约）；Helpdesk 开通正式平台管理 HTTP 面，
  retention 路由需内核+store 显式装配（`ActivateSeparately` 拆分激活）；用户创建经 `ITenantProvider` 解析
  权威租户 Id；SaaSHelpdesk 20 红（平台用户面/审计 JSON 闭包/string-enum 断言/最小宿主 DI）清零 165/165。
  证据（串行，~/.dotnet 10.0.114 + 长驻 PG16/RabbitMQ4）：ERP 集成 103/103、SaaSHelpdesk 166/166、
  DynamicApi 159/159、CAP 38/38（含专属停启故障注入）、原生门禁 GeneratedCrud 28/28、CapabilityEndpoint
  13/13、Ticket 6/6、PostgreSql 1/1、RabbitMQ AotHost 2/2（均真实 publish/link/run，linux-x64）。
  支持声明限已执行组合，不外推其他 ORM/RID/NativeAOT。

- Authoring 显式 unsupported / needs-clarification 终态（#159，已合并：PR #160 → master `1bf4a7e7`，Issue completed 关闭）：wire 升为 `8a.v1`，
  `outcome` 判别式 + `UnsupportedIntent` / `NeedsClarification` 两个正式终态（结构化载荷、闭码表、presence
  判定、固定占位 plan/draftset、零草稿）。解析收口为 Stage A 原始信封事实 + Stage B 严格 source-generated
  投影的单条主链，`7g.v1` 不留兼容窗。消费者侧 Asset oracle 采两层判定：**历史归因（`Blocked` + intent-level
  码）不计为新契约覆盖**。证据：单元 139/139（§10.1 全 23 行）、Asset E2E 需 PG 128 通过/2 跳过、样例
  golden scenario 37/37、原生门禁 linux-x64 11/11（逐场景点名 + 9 条独立负控 + 未知控制名拒绝）。
  S5 单次带凭据 live 已执行（按已获准范围：现有 B12 入口一次、16384 输出预算、凭据不打印/入库、仅 `/tmp`
  元数据、不自动重试）：真实 provider 答 `unsupported`（HTTP 200 / `FinishReason=stop` / 预算被接受，故非预算或
  provider 旁因），解析为 `UnsupportedIntent` + 3 条合法条目 + 逐条 `AUTHORING_INTENT_UNSUPPORTED`，Asset oracle
  判 `ExplicitUnsupportedResult`，零草稿/零评审通过/零保存/零 gate、部署清单不变、未伪造能力 ——
  **B12 按 `8a.v1` 计为覆盖**。边界：单次运行不作可重复性声明、单一意图类与单一模型画像，
  `NeedsClarification` 的 live **未执行**（不得写成两终态均已 live 覆盖），且 live 在 JIT 宿主内跑、不新增原生覆盖。
  S0–S5 全部验收后，PR #160 于 2026-11-05 以 merge commit `1bf4a7e7` 合并（审查 head `fc28a95d`），Issue #159 以 completed 关闭。
  遗留三项独立跟进、不阻断该关闭：`NeedsClarification` 的真实模型 live（后续质量评测）、系统 RPM SDK 升级与其余七个原生门禁在
  10.0.114 下复验（环境与发布维护）、全方案测试环境与两组未完成基线核验保持原有证据限制。
  支持声明边界见上文 AOT 分层与本文件「Authoring 线契约是 `8a.v1`」条。

- 能力地图与 TenantId 架构守卫（#131，PR #155 合并于 `9c39e187`）：`docs/Feature/CapabilityMap.md` 为项目/能力导航唯一入口，7 个无消费者项目 + 通用 Draft 实验 + 死契约归档至 `99_RecycleBin/issue-131-capability-map/`；`TenantIdentityArchitectureTests` 以 evaluated MSBuild 输入（缓存仅在依赖可证明完整时启用）扫描 active src/sample 项目，0 违规 0 覆盖失败。有限模式守卫，不是通用安全分析器。
- Tenant Management：主链已基本闭环。
- Setting Management：正式平台能力。
- Feature Management：正式平台能力。
- Dynamic API AoT：generated path 是正式主链。
- Audit Logging：统一写入、脱敏、查询已闭环。旧 cleanup（`AuditLogCleanupAppService`、裸
  `DeleteOlderThanAsync`、日期清理 DTO）已随 #132 归档，不再属于正式链。
- 审计保留治理 V1（#132，PR #157 合并于 `9909365a`）：唯一主链 = Accountability 契约
  （`Retention`：scope/policy/run/batch/hold/`IAuditRetentionStore`/精确 receipt 读取）+
  `AuditRetentionExecutor` 内核（持久 policy 绑定、批预算、终态 run 拒绝新批、取消终态、
  commit Unknown → receipt 对账、receipt-only 批量事实、mirror 首败优先聚合、显式幂等
  receipt 导出）+ Application 统一 admission（身份、`AuditLogging.Retention.*` 权限、Global
  Setting、当前租户，host 名称经 `ITenantProvider` 解析为权威 Id）+ PostgreSQL V016/V017 原子
  协议（ledger 为去重权威、正文+ledger+receipt 同事务、anti-resurrection FK、hold version/
  receipt、typed backfill/quarantine）+ generated HTTP（`AddCrestAuditRetentionHttp()`，
  `/api/audit-retention/*`，含 `POST batches/export`）与 typed job 共用 admission，默认关闭。
  V1 限界：仅 PostgreSQL 固定库、Global 期限、单条 hold，延期其他 Provider/RID、按租户策略、
  批量/法务 hold、archive/WORM、元数据 GC、自动调度（当前 scheduler 不建立认证主体）。
  支持声明：正式 PostgreSQL retention 场景为 **NativeAOT-verified（linux-x64，仅已执行场景）**；
  PR #157 审查轮 R1 的 2 个 P1/2 个 P2 与 R2 的 2 个 P2 已修复并补入回归（终态拒绝新批、
  恢复绑定校验、receipt-only 事实、镜像首败优先与显式导出、确认提交后 receipt 读故障不降级）；
  真实身份/权限/Setting/HTTP 组合由 JIT P08 覆盖，不推导原生认证链；原生负控是 fixture 内
  store 装饰器变异，不等价于真实 SQL/事务变异。证据与 P01–P09 映射见实施计划与 `memory.md`。
- B12 不支持意图负边界（#133，PR #158 合并于 `91d6574e`）：Asset E2E 真实链路（authoring → 确定性评审 → 控制面提交 → 人工批准 → 激活门）落地 9 条确定性负例 + 1 条 opt-in live eval 用例；「不伪造能力、不部署」以测试侧计数器度量（草稿库、评审工件库、控制面审计记录、`IRuntimeActivationGate` 调用/成功数、目录身份对部署基线比对），并配同链路绿色对照（人工批准才 `Activated`）证明判别力；live 与离线回归读写同一组 live 环境变量时共用串行 collection + 进程级捕获门。行为层已带凭据实跑改判：四次 16384 完整运行零草稿/零部署为已观测，一次默认 4096 属 `OutputBudgetExhausted` 单列，不充当第五次拒绝证据。契约层当时确认为缺口：「needs-clarification」不能与畸形/空输出区分（同为 `AUTHORING_INVALID_PROVIDER_OUTPUT`），本 Issue 按边界未改契约；该缺口由 #159 承接并已落地（PR #160 → master `1bf4a7e7`，wire `8a.v1`，见本文件「Authoring 线契约是 `8a.v1`」与当前平台状态的 #159 条目），本条记录保持 #133 当时的范围与裁定身份，不追改为当前契约背书。生产代码零改动；未新增原生执行门禁 ⇒ #123 证据矩阵无新行；不外推到 LibraryManagement/SaaSHelpdesk、其他模型或 RID。
- CRUD 主链（#128 已实施并合并，PR #150，merge commit `196b6f66`）：formal 链 = 真实 `[GenerateCrudService]` 声明 + BuildTasks 前置物化 + JsonContracts root 闭合 + ExplicitHost typed HTTP 投影 + typed query adapter + 生成 JSON context + 唯一 UoW（`[UnitOfWorkMo]` 织入后经 `IServiceProviderAccessor` 契约取得生成服务的 `ServiceProvider` 并接入内核）；旧 bundle/Controller/Legacy 路径已随 #129/PR #152 归档退出（merge commit `2f4c5402`），正式链不保留双轨。证据与支持声明见本文件「平台能力」与 `docs/superpowers/plans/2026-10-14-issue-128-issues-log.md`。
- 权限系统：授予、撤销、缓存、租户边界、SuperAdmin、AOP 已收口。
- 后台作业：ISchedulerService + Quartz + 重试策略 + 租户上下文。
- UnitOfWork：唯一装配（`AddUnitOfWork` + Provider 包 typed `AddUnitOfWorkProvider` binding + 能力声明，无反射/程序集扫描）；唯一执行内核（`UnitOfWorkOptions`、`BeginScope + StartAsync` 调用方帧激活协议、四维结果：参与状态/事务结果/通知结果/释放；join 完成=参与者成功、rollback-only 拒绝部分提交；提交确认即记录 Committed、Unknown 不被回滚改写、提交后通知失败不回滚且保留已提交事实）；受管链 ambient 路由（descendant-or-self 可见性 + 租户/声明/连接先校验后路由）与未完成退出「终结 + 丢弃未 flush 跟踪写入」；操作层 token 组合（正式仓储/Provider 组合传入 CT ⊕ 受管执行 token，AOP/生成端点 deadline 覆盖）；AOP 解析契约收口（`[UnitOfWorkMo]` 织入目标必须实现 `IServiceProviderAccessor`，拦截器按契约而非反射取服务提供者；取不到 `IUnitOfWorkManager` 时确定性拒绝并零业务执行，不再退回「无事务静默放行」）；Provider 能力（隔离级别实测矩阵、及时终止、丢弃）执行业务前 fail closed；requiresNew 经子 DI scope 隔离，不支持的 Provider 确定性诊断；旧双轨与死契约已归档（99_RecycleBin）。状态：#137 已合并（PR #139：切片 1-5 + 三轮审查修复；CAP 参与 lease 契约见交接文档）。
- CAP 分布式事务集成（#125）：唯一装配入口 `AddCrestCapDistributedTransaction`（两层配置校验：注册期输入早期诊断 + 启动期对最终 `CapOptions` 的 `IValidateOptions`/`ValidateOnStart` 权威校验；装配自检：executor registry/声明必需集合/持久化仓库）；原子发布消费 #137 lease/borrower 契约——受管窗口内消息行与业务数据同库同事务写入、由 CAP 存储扫描恢复投递（**名义扫描等待、非时限**；窗口内 `PublishDelayAsync` 确定性拒绝）；全部拒绝路径（未 Start/非事务/终态/未受管原生事务/存储身份不匹配等）先于写入、零副作用）；内存假实现与模块入口已归档（`99_RecycleBin/issue-125-cap-consolidation`）。支持声明按组合：EF Core + Npgsql ↔ CAP PostgreSql（**单一固定数据库**；PG+RabbitMQ 为第一组证据）；SqlServer 存储/Kafka 传输/trim/NativeAOT **未验证**；补偿并发与 `Executing` 崩溃恢复不承诺；「禁用重试」（`FailedRetryCount=0`）在扫描投递模式下不可用。状态：#125 已合并（PR #140，五轮审查闭环；本地证据：CAP 单元 41/41、集成 38/38）。
- LocalEvent 强类型分发与死信重放（#126）：唯一强类型分发索引（`ILocalEventDispatchRegistry`/`LocalEventBinding`/`LocalEventInvoker`，冻结期合并校验；未声明事件确定性失败 `UnknownLocalEventException`，无 fallback）；每程序集生成注册（`AddLocalEvents()`，CCCLE001-005；显式跨程序集激活契约，无扫描兜底）；Replayable codec 经 JsonContracts 工具链静态绑定（`[LocalEvent(Replayable=true)]` 发现；CJC015/016/017 闭包诊断含多态 discriminator 唯一性与 STJ 可恢复集合校验）；共用重放核心（`LocalDeadLetterReplayExecutor`：每次 attempt 重读当前持久化状态、预检先于状态迁移、预算取消息持久值、协作取消恢复 Pending）；EF `LocalReplayKey` additive 列；旧死契约已归档（`99_RecycleBin/issue-126-local-event-typed-dispatch`）。不承诺：重放并发互斥、崩溃遗留 Retrying 恢复、per-handler checkpoint。状态：#126 已合并（PR #142，八轮审查闭环；本地证据：JSON 工具链 126/126、LocalEvent 集成 47/47、NativeAOT 11 场景 + sentinel）。
- RabbitMQ 静态订阅与事件契约（#127）：唯一权威仍是 `GeneratedEventDescriptor`/`IEventRegistry`，RabbitMQ 只持有冻结的传输绑定（发布索引按具体 Type、wire 索引按 `(EventId, EventVersion)`、legacy alias 表、每队列消费计划）；`[CrestEvent]` 生成每程序集 descriptor provider + `AddEventDescriptors()`（CCCEV001-003），Integration 事件经 JsonContracts 工具链生成静态 codec（per-Host `EventJsonCodecRegistration` 贡献，无进程全局表；camelCase wire 策略，CJC018-020）；`[RabbitMqSubscribe]` 生成闭合 typed invoker（CCCRMQ001-005）；冻结全部先于 broker I/O，`AddRabbitMqEventBus` 唯一入口（module/旧 context 重载转发，context 重载 = 同一冻结内的 typed codec 适配器）；envelope additive 增 `EventId`/`EventVersion`（EventType = canonical Name）；SDK confirm 为核心（移除自制账本，channel lease 精确释放）；重试/DLQ 结算状态机（延迟生效、MessageId/CorrelationId 保留、`x-retry-count` 宽容解析、重投 confirm 后才 Ack）；专属消费 channel + settlement 串行门 + 有界停机；恢复窗口连接所有权归 SDK（等待恢复、不替换；取消保持取消语义；看护按 SDK 恢复阶段判断——恢复中不停宿主、稳定后持续关闭短宽限判终态）、重投确认失败受控重入队（不耗业务预算）、delivery 整批 Handler 预解析、codec 贡献逐项校验（同源冲突与顺序无关）、LocalEvent 默认路径共存（共享 IEventValidator 不被内核占用）。旧反射桥/占位测试已归档（`99_RecycleBin/issue-127-rabbitmq-static-bindings`）。不承诺：competing consumers 跨进程语义、quorum DLX 无损、per-handler checkpoint、重放并发互斥、崩溃窗口去重。状态：#127 已合并（PR #145，2026-10-14；R1 6×P1+1×P2 与 R2 1×P1+2×P2 两轮审查闭环，审查探针 11 个入库回归；本地证据：单元 58/58、集成 37/37、生成器全量 365/365、JsonContracts 131/131、Event 41/41、LocalEvent 47/47、CAP 41/41、trim + NativeAOT 双门禁按真实模式通过）。
- ObjectMapping：SourceGenerator，支持多种转换、自定义转换器和导航路径。
- Metadata / Descriptor 治理链路：Topology、Impact、Compatibility、Package、Stable Hash、Canonical Hash profile、Agent Control Plane 等属于严肃治理面，不应把复杂性下放给普通 Runtime Handler。
- Agent 治理面与工件持久化：Authoring → review → package/evidence → approval 链路的契约与边界见「平台能力」；activation request/gate 仍为内存实现，durable activation 按 #88 判为应用侧范围，不重开。
- 支持声明规则：`NativeAOT-verified` 必须指向原生 publish/link/run 证据；未验证项写「未验证/待确认」。当前逐项证据边界与覆盖限制见 `docs/review/2026-10-10-issue-123-native-execution-gates-evidence-matrix.md`，状态随 #121 轨道同步在 `memory.md`。

---

## 工作方式

- 开始重大改动前，先读 `memory.md` 和相关 `docs/superpowers/specs/`。
- 设计或计划要强化主链，不要重新打开已关闭路径。
- 发现文档和代码冲突时，以代码事实 + `memory.md` 最新状态为准，并修正文档。
- 可以保留短期迁移层，但必须标明退出路径。
- 不要为测试方便引入生产主链不会使用的公开扩展点。
- 不要为了局部功能复制认证、权限、租户、审计、配置、Feature 判断逻辑。

参考位置：

- 平台状态记录：`memory.md`
- 能力地图（项目定位/消费者/边界/证据/结论）：`docs/Feature/CapabilityMap.md`
- 设计规格：`docs/superpowers/specs/`
- 工作计划：`docs/superpowers/plans/`
- 示例项目：`samples/LibraryManagement/`、`samples/SaaSHelpdesk/`
- 模块发现 props：`src/Tooling/CrestCreates.BuildTasks/CrestCreates.Modules.props`
- 依赖边界测试：`tests/Boundary/CrestCreates.DependencyBoundaries.Tests/`

---

**最后更新**: 2026-12-03
