# Issue #123 原生执行门禁与能力证据矩阵

日期：2026-10-10
实施基线：master `85bdbb017a479503d250b6edd174a05daf620a7b`（PR #134 merge，重新核对远端后记录）
关联：[Issue #123](https://github.com/OrchesAdam/CrestCreates/issues/123)、[Issue #121](https://github.com/OrchesAdam/CrestCreates/issues/121) 编排、
[#122 校准记录](2026-10-10-framework-architecture-review-follow-up.md)
本地验证环境：linux-x64、.NET SDK 10.0.112；CI 运行记录以 PR 最终 head 的 `ci.yml` / `full-validation.yml` run 与上传的
`aot-native-evidence-<sha>` artifact 为准。

## 结论摘要

1. **HTTP 原生请求门禁已建立并通过。** 执行链为
   `Release publish(CrestCreatesPublishMode=aot) → native link → 启动发布目录中的可执行文件（loopback、随机隔离端口）→ readiness → HTTP 断言 → 进程树回收 → 证据落盘`。
   `ci.yml` 与 `full-validation.yml` 的有效 CI 均调用，任一步失败都会使 CI 失败。
2. **基线缺口被本门禁真实暴露并修复（非人为红灯）。** 基线（85bdbb01）上原生进程可启动、负例返回 400/404，
   但所有成功请求返回 500：`System.NotSupportedException: JsonTypeInfo metadata for type
   'CrestCreates.DynamicApi.DynamicApiResponse`1[System.Object]' was not provided by TypeInfoResolver
   of type '[ApplicationApiJsonContext]'`。修复方式：fixture 按其自身 JsonSerializerContext **声明 envelope 根类型**
   （与 Procurement/Asset golden host 的既有模式一致），未关闭 reflection-disabled JSON 约束、未回退 JIT、未使用静默 fallback。
   修复后 POST/GET 均返回 200 且 payload 与请求唯一值一致。
3. **MCP / Agent.Tools 既有 publish-and-run 测试已接入有效 CI。** 此前 active CI 只 publish 主 fixture、从不调用这两个测试
   （`aot-validation.yml` 为 `on: []` 的禁用文件）。接入时未重造等价 runner；两个测试的 sentinel 对应真实断言（见下）。
4. **门禁自身的失败传播已验证**：进程提前退出、readiness 超时、HTTP 内容断言失败、缺失可执行文件 → 均明确失败；
   所有路径回收本次进程树（仅对本次启动的进程句柄发信号，不按名 kill）。
5. **覆盖 RID 与既有声明一致：仅 linux-x64。** 其他 RID 未验证/待确认，未通过 skip 伪装成支持。

## 一、HTTP native 请求门禁（本项新建）

### 1.1 入口与文件

| 组成 | 位置 |
| --- | --- |
| 被测 fixture | `tests/Framework/Api/CrestCreates.CapabilityEndpoint.AotFixture/`（gen 生成端点 + 兼容投影） |
| 门禁测试 | `tests/Framework/Api/CrestCreates.CapabilityEndpoint.AotFixture.Tests/CapabilityEndpointNativeHttpGateTests.cs` |
| runner 契约测试 | `tests/Framework/Api/CrestCreates.CapabilityEndpoint.AotFixture.Tests/NativeGateRunnerContractTests.cs` |
| 进程/证据支持 | `.../NativeServerProcess.cs`、`.../NativeAotGateSupport.cs` |
| JIT 集成测试（保留） | `.../AotFixtureTests.cs`（WebApplicationFactory，非 native run） |
| CI 调用 | `ci.yml`「Test — CapabilityEndpoint native HTTP gate」；`full-validation.yml` 同 |

### 1.2 受控要求与实现

- publish 显式 `-c Release -r linux-x64 --self-contained true -p:CrestCreatesPublishMode=aot --disable-build-servers -o <每次唯一 GUID 目录>`；
  只执行本次发布目录中的原生可执行文件，不使用旧产物、不执行 `dotnet xxx.dll`。
- 服务仅监听 `127.0.0.1`；端口由 OS 临时端口预留后交给子进程，绑定竞争有界重试（≤3 次，仅针对
  “address already in use”），否则显式失败。
- readiness 双重确认：子进程 stdout 出现 `Now listening on: <本次 baseUrl>`（证明端口归属本次子进程）+
  只读端点 GET 返回 200；等待期间检测进程提前退出；readiness 30s、单请求 10s、publish 20 分钟、执行超时均有界。
- 进程回收：成功、断言失败、启动失败、超时、取消路径统一在 finally 中 `Kill(entireProcessTree: true)` 并
  `WaitForExitAsync`，只操作本次启动的进程句柄。
- 证据（成功与失败均写）：`tests/artifacts/aot-native-evidence/*.json`，含 SHA、RID、publish 命令/exit code/日志、
  进程 PID/退出码、stdout/stderr、请求/响应 transcript（case、method、path、request body、status、response body、耗时）、result/failure。
  evidence 收集先于共享 publish 任务创建：publish 抛异常或超时也会落盘失败 JSON 与 partial publish transcript。
  CI 以 `if: always()` 上传 `aot-native-evidence-<sha>`；无 token/连接串等敏感内容。

### 1.3 HTTP 用例矩阵（全部在原生进程中执行）

| 场景 | 请求 | 必须观察的结果（已断言） |
| --- | --- | --- |
| 合法 POST | `POST /api/greeting/process-greeting`，`{"Name":"gate-<guid>"}` | 200；解析 envelope `code=200`，`data.message == "Hello, gate-<guid>!"`（binding + 业务执行 + 序列化 + 本次唯一值往返） |
| GET 列表 | `GET /api/greeting/list-greetings` | 200；`code=200`；`data` 为数组且长度为 0（envelope 结构与空列表语义） |
| malformed JSON | POST，body `{ this is not valid json` | 400 且空 body（现有 body reader contract），不执行业务 |
| 不兼容字段类型 | POST，body `{"Name":123}` | 400，不执行业务 |
| 未映射路由 | `GET /api/greeting/no-such-endpoint` | 404，无 fallback/成功包装吞掉 |

响应 envelope 实测为 `{"data":...,"code":200,"message":"操作成功"}`；未映射路由由 ASP.NET 路由给出 404。

### 1.4 门禁失败传播证据（“门禁本身会失败”）

| 故障实验 | 方式 | 结果 |
| --- | --- | --- |
| 进程提前退出 | `/bin/bash -c "exit 7"` + readiness 等待 | `NativeFixtureStartupException` 包含 exit code 7；进程已回收（契约测试） |
| readiness 超时 | `/bin/bash -c "sleep 30"` + 1.5s deadline | `TimeoutException` 含 deadline；进程已回收（契约测试） |
| 监听超时（真实启动 helper） | 受控子进程不输出监听行（`echo starting; sleep 30`）+ 1.5s 有界等待 | helper 在 rethrow 前完成回收：`NativeFixtureStartupException` 含 attempt 编号、PID、退出码与保留输出；断言进程已消失（契约测试） |
| 监听行不匹配（真实启动 helper） | 子进程输出其它端口的 `Now listening on:` | 归属断言失败被包装为 `NativeFixtureStartupException`（含 PID/退出码/输出）；进程已回收（契约测试） |
| publish/进程超时 | `RunProcessAsync` 有界超时返回 `TimedOut=true` + partial transcript；门禁侧故障注入（publish 抛异常、publish 超时） | 失败 JSON 落盘（command、partial publishLog、SHA/RID、`publishTimedOut` 标志）；超时进程已回收（契约测试 + 门禁故障注入测试） |
| HTTP 内容断言失败 | 复用同一原生产物，对唯一值故意断言错误值（负例门禁测试） | `XunitException` 传播、证据 `result=failed`、`expectationMode=deliberately-wrong`、进程已回收 |
| 缺失可执行文件 | 指向不存在的路径 | 启动前即 `FileNotFoundException`（契约测试） |
| 旧产物误用 | 每次发布到唯一 GUID 目录并只执行该目录内文件 | 结构上不可能执行旧产物 |

linux-x64 上 CI 必跑（`Category=NativeAotGate` 过滤）；非 linux-x64 环境 skip 并给出明确原因，与支持声明一致。

## 二、能力/场景证据矩阵

> 术语：`NativeAOT-verified` = 真实 `PublishAot` fixture 完成 native link 且执行原生产物并断言业务结果；
> `publish/link` = 仅证明可发布可链接；`JIT-only` / `未验证` 按实标注。SHA 为运行期值：本地为本次分支 head，
> CI 为上表中的 run head；证据位置指 CI artifact `aot-native-evidence-<sha>` 或测试 stdout。

### 2.1 第一方 Runtime

| 能力/场景 | 正式执行入口 | fixture/test | Provider/SDK | RID | publish/link/run/request | 业务断言/sentinel | 覆盖限制 | 结论 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| HTTP 兼容投影端点（Generated AppService） | `ci.yml` native gate 步骤 | CapabilityEndpoint AotFixture + `CapabilityEndpointNativeHttpGateTests` | Kestrel + STJ SourceGen（无 ORM） | linux-x64 | publish/link/**run/request** | 5 用例矩阵（见 §1.3）；证据 `capability-endpoint-native-http.json` | fixture 主动移除 validators/bootstrap contributors：不证明认证、权限、租户、bootstrap 全链；仅 loopback | **NativeAOT-verified**（该 fixture 范围） |
| Ticket 正式 ExplicitHost HTTP 服务（真实 TicketAppService/DTO/validator + 正式生成 bundle） | 本地 `TicketHttpProjection.AotFixture.Tests`（`Category=NativeAotGate`；CI 暂停中） | `tests/Framework/Api/CrestCreates.TicketHttpProjection.AotFixture` + `.Tests` | Kestrel + STJ SourceGen + 正式 AppService HTTP/JSON 工具链；内存 Ticket/SLA 仓储与 UoW；fixture 自有 identity/permission/failure presenter | linux-x64 | publish/link/**run/request** | 15 场景 sentinel + `CRESTCREATES_TICKET_NATIVE_OK`：create/get/all/by-customer/update stamp/assign+active SLA/resolve/close/delete If-Match/unknown 404/invalid body zero-business/permission 403/business failure/metadata rejection；五控制（绿色 + wrong-expectation + wrong-validation-status + late-validation + decoy-metadata），失败控制 exit 1 无总 sentinel；零业务由业务/UoW/写计数器独立断言，metadata 负例锁定 Ticket owner/identities/root；证据 `ticket-native-http*.json` | 内存持久化叶子；不证明 EF/PostgreSQL、真实认证/租户、整个 SaaSHelpdesk、Library HTTP；仅 linux-x64/loopback | **NativeAOT-verified**（该 fixture 范围） |
| MCP 工具调用（typed input/output + handler 执行） | `ci.yml`「MCP native pipeline gate」 | `Mcp.AotFixture.Tests`（本轮接入 CI） | Mcp ToolProjection + Capability runtime | linux-x64 | publish/link/**run** | `MCP_NATIVEAOT_PIPELINE_OK`；`StructuredContent.value=trimmed` 且 handler 收到 `LastInput.Value=trimmed` | fixture 直接调用 `IMcpToolInvoker`：不证明 MCP 宿主/传输层；单次调用 | **NativeAOT-verified** |
| Agent.Tools governed 调用与 replay | `ci.yml`「Agent.Tools native pipeline gate」 | `Agent.Tools.AotFixture.Tests`（本轮接入 CI） | Agent.Tools + Capability + 内存治理组件 | linux-x64 | publish/link/**run** | `AGENT_TOOL_NATIVEAOT_PIPELINE_OK`；catalog 恰 1 工具、两次 invoke 后 `CallCount==1`（replay 不重复执行）、typed 输出 `native-aot` | 内存审批/预算/审计组件；不证明数据库终态 | **NativeAOT-verified** |
| Agent Memory 工具链（pack/expand/compress/curate/promote） | `run-json-contract-aot-gates.sh`（CI 调用） | `Agent.Memory.Tools.AotFixture.Tests` | `AddAgentMemoryRuntime` 默认 **InMemory** stores + InMemory audit sink | linux-x64 | publish/link/**run** | 5 sentinel：`agent_memory_build_pack/expand_source/curation_replay/accountability: OK`、`AGENT_MEMORY_TOOL_NATIVEAOT_PIPELINE_OK`；expand 断言 sanitize 不含 `"adjacent"`；promote 幂等 replay | 内存 store；不证明 PostgreSQL provider 本体 | **NativeAOT-verified**（内存 store 路径） |
| MCP Memory 工具（ctx/memory recall/expand） | 同上脚本 | `Mcp.Memory.AotFixture.Tests` | 4 个 InMemory store 显式注册 | linux-x64 | publish/link/**run** | 6 sentinel：`ctx_recall/ctx_expand/memory_recall/memory_source_expand/memory_accountability: OK`、`MCP_MEMORY_NATIVEAOT_PIPELINE_OK`；JSON `GetTypeInfo` 非空 | 内存 store；不证明 PostgreSQL provider 本体 | **NativeAOT-verified**（内存 store 路径） |
| LocalEvent typed dispatch / dead-letter replay（#126，PR #142 合并） | `ci.yml`/`full-validation.yml`「LocalEvent typed dispatch/replay native gate」（step 已预备；workflows 维持禁用，本地证据为准） | `CrestCreates.EventBus.Local.AotHost.Tests` | 内存 DLQ store + JsonContracts 工具链 + STJ SourceGen（`JsonSerializerIsReflectionEnabledByDefault=false`） | linux-x64 | publish/link/**run** | sentinel `CRESTCREATES_LOCALEVENT_TYPED_REPLAY_NATIVE_OK` + 逐场景 `{scenario}:PASS` sentinel（#146 S4 扩展）；（1）typed dispatch（泛型/非泛型同索引 + scoped 实例）、（2）失败入 DLQ + 手工重放（key/版本/payload round-trip → Retried）、（3）真实后台重试服务、（4）拒绝契约（未声明/未知 key/未知版本/坏 JSON 零预算/零 handler/缺 codec 冻结期）、（5）channel 全链、（6）codec 隔离与同源冲突（Host B 未激活贡献必失败，Host A 正常分发）、（7）单次准备（transient 每执行一次构造、同实例执行）、（8）稳定键 + 旧 key alias 重放、（9）指定治理版本拒绝（Inactive 精确版本拒绝 + Active 放行）、（10）tenant/correlation 跨 channel 与重放的捕获/恢复/调用方帧还原（确定性内存 tenant provider + audit fakes，仅证框架协议）、（11）async 释放结果（恰好一次释放 + 成功后的释放失败独立上报且不改写执行事实）；证据 `local-event-typed-replay.json` | 仅内存 DLQ store、单进程 hosted；tenant/correlation 场景使用确定性内存 provider（不推导真实数据库 tenant provider / EF DLQ / 完整授权审计链）；重放并发互斥、崩溃遗留 Retrying 恢复、per-handler checkpoint 不承诺 | **NativeAOT-verified**（该 fixture 范围） |
| RabbitMQ 静态订阅与 canonical 事件契约（#127，PR #145 合并） | `ci.yml`/`full-validation.yml`「RabbitMQ static bindings trim + native gates」（step 与 rabbitmq service 已预备；workflows 维持禁用，本地证据为准） | `CrestCreates.EventBus.RabbitMQ.AotHost.Tests`（trim 与 NativeAOT 双门，按 `CrestCreatesPublishMode` 真实求值：trim 产物无 native link） | RabbitMQ.Client 7.2.0 + 真实 RabbitMQ 4.0 broker（harness 预置 vhost）+ JsonContracts 工具链 + STJ SourceGen（`JsonSerializerIsReflectionEnabledByDefault=false`） | linux-x64 | publish/link/**run** | sentinel `CRESTCREATES_RABBITMQ_STATIC_BINDINGS_NATIVE_OK`；六场景：跨程序集 typed 载荷（decimal+列表）与同短名隔离、per-delivery async scope、坏 envelope/未知与不完整 identity 入真实 DLQ 且零业务调用、显式 legacy alias、重试后成功（1s 延迟）、预算耗尽入 DLQ、unroutable typed 失败；证据 `rabbitmq-static-bindings-{trim,native-aot}.json` | 单进程、broker 由 harness 提供、direct exchange + DLX 拓扑；不推导 EF DLQ / Outbox / Kafka / CAP / 认证权限租户链路；competing consumers、quorum DLX 无损、per-handler checkpoint、重放并发互斥、崩溃窗口去重不承诺。R1/R2 审查修复后重跑：trim/native 分别 publish/link/run（2026-10-13，head ef1897fa） | **NativeAOT-verified**（该 fixture 范围；trim 门禁为独立 trimming-verified 证据） |
| Control Plane JSON 契约 | 本地 `ControlPlaneJsonContractsAotFixtureTests`（CI 暂停中；原 `ci.yml` 步骤存在） | `ControlPlane.JsonContracts.AotFixture.Tests` | 纯 STJ SourceGen | linux-x64 | publish/link/**run** | 逐场景点名 sentinel（`ReflectionFallback_IsDisabled`、`AgentDraftIdentityBinding`、`ReviewHashInputSourceGeneratedRoundTrip`、`AgentAuthoringOptionalReferences`、`AgentAuthoringUpdateBaseVersion`、`AgentAuthoringOutcomeRequiredRoots`、两条显式终态往返、`AgentAuthoringOutcomeShapeConflict`、`AgentAuthoringCodeTableRejection`、`AgentAuthoringEnvelopeUnknownMember`、`AgentAuthoringEnvelopeDuplicatePrecedence`、`AgentAuthoringWireDisclosure`、聚合行）+ 群/总 sentinel；publish 不含 JsonContracts.BuildTasks/Tool | **与 PostgreSQL provider 互相不背书**；不含 HTTP/工作流执行 | **NativeAOT-verified**（JSON 契约面） |
| Agent Authoring `8a.v1` 显式 unsupported / needs-clarification 终态（#159 S1–S3） | 本地 `dotnet test tests/Runtime/Agent/CrestCreates.Agent.ControlPlane.JsonContracts.AotFixture.Tests -c Release`（**验收入口为用户目录官方 SDK 10.0.114 + 隐式 ILCompiler 10.0.14**；默认 `/usr/bin/dotnet` 仍 10.0.113） | 同上 fixture + `.Tests`（`AgentAuthoringOutcomeNativeAotFixture`） | 纯 STJ SourceGen（parser + 契约两侧 context） | linux-x64 | publish/link/**run**（11/11：1 绿色点名运行 + 9 条负控逐条独立运行 + 1 未知控制名拒绝） | 原生进程内断言：两个显式终态的结构化往返（含**读回 `Status`**）、presence 七形态（`null`/`{}`/`[]`/有内容同等被拒）、两张闭码表越界与 Ordinal 大小写、Stage A 词表（item 层 `extra` + 别名 `Unsupported`）与「payload 子对象重复 + 单一错 hash」的类别优先级、四条披露示例逐条过正式 parser、必需 JSON 根可解析且反射兜底关闭。负控两层分开：正确拒绝=绿色 exit 0 + 自身 sentinel；门禁负控=非零且无群/总 sentinel，输入篡改类还必须先出 `CONTROL_SETUP_LANDED` 见证，设置失败走 `:SETUP-FAIL` 通道不得冒充目标拒绝。判别回证：生产守卫变异 M1–M4 各只红名下场景；反例 CF-1（只删状态写入）与 CF-2（只删两条读回状态比较）均得 9 通过/2 失败 | 只覆盖实际执行的信封样本，**不外推 §10.1 全 23 行矩阵**（全矩阵为 JIT 单测证据）、不外推其他 RID、不外推认证/审批/activation 链；不推导 Asset 真实链路（JIT + PG 证据另列）与带凭据模型行为（S5 已另行完成单次 JIT live，见能力地图 §8；不新增原生覆盖）。其余七个原生门禁仍按升级前工具链列账，未在 10.0.114 复验 | **NativeAOT-verified**（所列样本，linux-x64，SDK 10.0.114 入口） |
| Runtime 持久化 / Workflow / HumanTask / Outbox（PostgreSQL 直连 Npgsql） | `ci.yml`「Persistence / PostgreSQL direct Npgsql provider」 | `Runtime.Persistence.PostgreSql.AotFixture.Tests`（AotHost） | Npgsql + PostgreSQL 16（`CREST_RUNTIME_PG_CONNECTION`） | linux-x64 | publish/link/**run**（需 DB） | `PHASE9B_*`、`PHASE9C_*`、`CRESTCREATES_RUNTIME_OUTBOX_OK`、`CRESTCREATES_HUMANTASK_RELIABLE_DELIVERY_OK`、`CRESTCREATES_WORKFLOW_CONTINUATION_RESUME_NATIVE_OK`、`CRESTCREATES_OUTBOX_TERMINAL_ALREADY_APPLIED/STALE_FENCE_OK`、`CRESTCREATES_WORKFLOW_CONDITION_AOT_OK`、`CRESTCREATES_DURABLE_CONTROL_PLANE_WORKFLOW_CAPABILITY/HUMAN_TASK/SUBWORKFLOW_OK`、`CRESTCREATES_DURABLE_AGENT_MEMORY_OK`、`CRESTCREATES_AGENTTOOL_PREDISPATCH_CW04/05/07/08/09_OK` 等；2026-11-24 新增断言：continuation `RunOperationId == CompletionEventId`，正式执行完成后同 acceptance 重放返回 `NoResumeRequired` | 依赖 DB；崩溃窗口为 kill 子进程模拟而非真实崩溃；无 HTTP；`CRESTCREATES_WORKFLOW_ACCOUNTABILITY_ACCEPTED_BEFORE_RESTART_OK` 打印但未断言；V019 恢复 claim 的跨 provider 并发、失败释放与旧 revision 拒绝由 JIT PostgreSQL 回归证明，原生行只证明正式完成/拒绝重放路径，不承诺 lease 到期后分布式 exactly-once | **NativeAOT-verified**（所列场景；边界见覆盖限制） |
| Agent Tool pre-dispatch 崩溃恢复（CW04/05/07/08/09） | 同上（`AotHost <conn> <schema> predispatch-scenario`） | 同上 | Npgsql | linux-x64 | publish/link/run（需 DB） | 重派生子进程打印 `PREDISPATCH_CWxx_<attemptId>`，父进程回收后 reconciliation 断言 `Abandoned`/`Released`、二次 reconcile `AlreadyReleased` | kill-based 模拟 | **NativeAOT-verified** |
| Control Plane reference data / versioned org cache | 同上（`AotScenarioVariant` 逐场景 + C12 ledger） | 同上 | Npgsql | linux-x64 | publish/link/run（需 DB） | `CRESTCREATES_DURABLE_REFERENCE_ORGANIZATION_OK`、`CRESTCREATES_DURABLE_REFERENCE_DATA_PERMISSION_OK`、`CRESTCREATES_DURABLE_CONTROL_PLANE_CAPABILITY_CONTEXT_OK`、`CRESTCREATES_DURABLE_CONTROL_PLANE_REFERENCE_DATA_OK`、`CRESTCREATES_VERSIONED_ORGANIZATION_CACHE_OK` | 仅记录 `CaseId.C12 / RequiredRunner.Aot` 执行向量 | **NativeAOT-verified** |
| 租户数据库目标平台协议核心（S1：目录/租约/受验证连接，`CrestCreates.Data.TenantTarget`） | 本地 `dotnet test tests/Persistence/CrestCreates.Data.TenantTarget.AotFixture.Tests`（SDK 10.0.114 入口；CI 未接入） | `CrestCreates.Data.TenantTarget.AotHost` + `.AotFixture.Tests` | 裸 Npgsql + 隔离 PostgreSQL 16（`CREST_RUNTIME_PG_CONNECTION`）；协议核心不引用 EF Core | linux-x64 | publish/link/**run**（需 DB；每场景独立 schema，预约 sticky 不复用） | 7 sentinel：`CRESTCREATES_TENANT_TARGET_LEASE_OK`（单目录连接 + 租约窗口开关）、`INTERCEPTOR_OK`、`CLOSE_ON_FAILURE_OK`（失配关闭 + 重开重验）、`REBIND_MUTEX_OK`（advisory 锁串行）、`QUOTED_SCHEMA_OK`（引号大小写保真，会话身份取原值）、`PREOPEN_BINDING_OK`（开前结构绑定拒绝、零会话读）、总 `NATIVE_OK`；三条负控 `no-close`/`second-connection`/`rebind-bypass` 各自 exit 1 + `NEGATIVE_CONTROL_CAUGHT` 且无成功 sentinel；未知控制名 setup 前 exit 2；publish 无 IL2026/IL3050 警告 | 仅协议核心原语路径；DbContext 转发入口与 EF 拦截器适配器为 JIT 覆盖（EF Core 无原生证据）；方言/目录为 fixture 实现，不推导消费方（Helpdesk/ERP）迁移后的组合；不承诺跨宿主分布式协调 | **NativeAOT-verified**（该 fixture 范围，2026-12-01） |
| 资源授权内核（R3：`ResourceAuthorizationService` + 冻结注册表 + Tenant/Owner/Acl/Policy 四模式 + ABAC 策略） | 本地 `dotnet test tests/Framework/Infrastructure/CrestCreates.Authorization.AotFixture.Tests`（SDK 10.0.114 入口；CI 未接入） | `tests/Framework/Infrastructure/CrestCreates.Authorization.AotHost` + `.AotFixture.Tests` | 真实 `ResourceAuthorizationRegistry` + `ResourceAuthorizationService`（无 ORM/HTTP）；仅 fixture 帧访问器/审计 sink/服务提供者/ACL 内存 store/owner/属性端口/策略叶子 | linux-x64 | publish/link/**run** | 11 场景 12 sentinel：`TENANT`/`OWNER`/`ACL`/`POLICY_ALLOW`/`POLICY_DENY`/`POLICY_MISSING`/`POLICY_ERROR`/`DENY_PRIORITY`/`BATCH`/`SUPERADMIN_BYPASS`/`BASELINE_FAIL_CLOSED` + 总 `CRESTCREATES_AUTHORIZATION_NATIVE_OK`；三条组合冻结负控（重复策略/非 Policy 携带策略/非 Policy 携带属性端口）各自 exit 1 + `NEGATIVE_CONTROL_CAUGHT` 且无成功 sentinel；未知控制名 setup 前 exit 2；fixture 自身源码无 IL2026/IL3050 警告（闭包内 Caching/Redis 既有警告为既有债务、fixture 不触达 Redis） | 内存 ACL store 与 fixture 策略/端口叶子；不证明 EF/PG ACL 存储、管理 HTTP、真实认证/租户链、其他 RID；Policy 无批量属性预取；业务 Handler 接入不在 R 轨道 | **NativeAOT-verified**（该 fixture 范围，2026-12-03） |

### 2.2 Golden App 组合执行（含 HTTP 自请求）

| 能力/场景 | 正式执行入口 | fixture/test | Provider/SDK | RID | publish/link/run/request | 业务断言/sentinel | 覆盖限制 | 结论 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Procurement 端到端（HTTP + MCP + human task + agent 去重 + accountability 链） | `ci.yml`「Procurement Approval Golden Sample」 | `ProcurementApproval/scripts/run-nativeaot-golden-scenario.sh` + `Procurement.AotFixture.Tests` | **InMemory** runtime persistence | linux-x64 | publish/link/run/**request（宿主内 HttpClient 自请求）** | `CRESTCREATES_PROCUREMENT_HTTP_OK`、`CRESTCREATES_PROCUREMENT_SAMPLE_OK`、`CRESTCREATES_ACCOUNTABILITY_OK`；审批状态迁移、agent replay `store.Count==before+1`、审计链 `http.request→capability.execute→method.invoke→workflow.started→workflow.suspended` 因果字段 | 内存 provider；不证明 PostgreSQL 持久化 | **NativeAOT-verified** |
| Asset 端到端 + candidate v2（多 store、重启恢复、SQL 直查） | `ci.yml`「Asset Management Golden Sample」 | `AssetManagement/scripts/run-nativeaot-golden-scenario.sh` + `Asset.AotFixture.Tests` | PostgreSQL runtime（`ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING` 或 Testcontainers）+ SQLite 应用库 | linux-x64 | publish/link/run/**request** | `CRESTCREATES_ASSET_MANAGEMENT_GOLDEN_OK`、`CRESTCREATES_ASSET_MANAGEMENT_CANDIDATE_V2_GOLDEN_OK`；v2 4 案例（approve/reject 组合）、`Skipped` 终态、`SELECT COUNT(*) ... MaintenanceRecords` 直查、负例 profile 校验 | 需要 DB/Docker | **NativeAOT-verified** |

### 2.3 Core 与组合边界的口径

- Core 的“已验证”只能指向**具体被执行行为**：上述 native 运行实际执行了 capability dispatcher、兼容投影
  binding/result、accountability 记录链、模块内生成注册、STJ SourceGen 序列化路径等；不能由 ProjectReference
  或“引用了 Core”推导整个 Core verified。
- Workflow/HumanTask/Outbox 的覆盖分别对应 §2.1 PG AotHost 行中的条件分支、suspension、reliable delivery、
  outbox 终态、restart 与 continuation 完成后的拒绝重放语义；未列场景（如真实进程崩溃、跨集群投递、
  lease 到期后的并发恢复）未验证，也不承诺分布式 exactly-once。
- Memory / ControlPlane 的 JSON 契约验证与 PostgreSQL provider 本体互不背书；Golden App 的
  approved inventory → fresh-host loading 组合证据保留在 Asset fixture 内（本轮未删改）。

## 三、本轮明确未验证 / 不得外推

- 非 linux-x64 RID（CI 仅覆盖 linux-x64；`aot-validation.yml` 的跨平台矩阵继续禁用，未批量启用）。
- HTTP fixture 的认证/权限/租户/bootstrap 全链（fixture 移除相关 contributors）；HTTP 仅 loopback。
- MCP 宿主/传输层实现（fixture 直达 `IMcpToolInvoker`）。
- PostgreSQL provider 之外的一切 ORM/驱动（EF Core/FreeSql/SqlSugar 及其 AOT 边界留给 #130）。
- UnitOfWork 工厂/Provider 装配（#124 轨道；本轮未触碰）。
- **工具链版本边界（2026-11-05 追加；2026-11-20 收敛）**：#159 S3 的原生门禁以用户目录官方 SDK **10.0.114**（隐式 ILCompiler/runtime pack **10.0.14**，修复 GHSA-p3jp-9v83-76w9）为验收入口。默认 `/usr/bin/dotnet` 仍为 10.0.113，在该入口下 `dotnet build` 仍命中 `error NU1903`（审计保持开启，未加 NoWarn/未降级）；系统 RPM 升级属环境维护项，本矩阵不宣称全环境已迁移。**2026-11-20 复验收敛（PR #190 合并前验证，`7cb4fdb2`）**：七个门禁中的五个已在 10.0.114 下真实 publish/link/run 复验——GeneratedCrud 28/28（含负控）、CapabilityEndpoint 13/13、Ticket 6/6（含 15 场景 + 五控制与 `TicketNativeGate` string-enum 断言修复）、PostgreSql 1/1（2026-11-24 于 10.0.114 复验，含 V019 continuation 完成/拒绝重放 sentinel）、RabbitMQ AotHost 2/2（trim + NativeAOT 双门，凭据/管理 API 改经文档 env，无硬编码 guest）；**AssetManagement、Procurement 两个门禁仍是升级前工具链证据**，未在 10.0.114 复验；任何任务/CI 复用门禁必须显式选择 10.0.114（含 harness 内部 `dotnet publish` 子进程的 `DOTNET_ROOT`/`PATH`），否则裸 `dotnet` 会静默回退旧 host。
- 三个主 fixture 的发布日志中存在**依赖项目**既有 IL2026/IL3050 警告（`CrestCreates.Application.Contracts`
  QueryExecutor、`CrestCreates.Aop` 配置 provider）；HTTP 门禁将警告断言限定在 fixture 自身编译单元，
  依赖警告与本次 HTTP 执行缺口无关，保留原样并记录，不作为本门禁的阻塞信号。

## 四、变更与 CI 接入清单

| 类别 | 变更 |
| --- | --- |
| fixture 修复 | `ApplicationApiJsonContext` 增加 `[JsonSerializable(typeof(DynamicApiResponse<object>))]`、`[JsonSerializable(typeof(List<GreetingResponse>))]`（envelope 根类型声明，golden host 同款模式） |
| 新增门禁 | `CapabilityEndpointNativeHttpGateTests`、`NativeGateRunnerContractTests`、`NativeServerProcess`、`NativeAotGateSupport`（`Category=NativeAotGate` trait） |
| MCP/Agent.Tools | 既有测试接入有效 CI；增加证据落盘与 12 分钟有界 publish 超时；断言未放宽 |
| `ci.yml` | 删除 3 个 publish-only 步骤（避免同 gate 重复 publish，由门禁测试自发布）；新增 3 个 native gate 步骤 + 证据 reset/上传（`if: always()`）；JIT 步骤改用 `Category!=NativeAotGate`；job `timeout-minutes: 120` |
| `full-validation.yml` | `aot-fixture-publish` → `native-aot-gates`：同三门禁 + 证据上传 + 有界超时；主 job 同步过滤 |
| 未改动 | `aot-validation.yml` 保持禁用；无历史脚本/fixture 被替换，无需归档 |

## 五、验证记录（本地，2026-10-10）

| 命令 | 结果 |
| --- | --- |
| `dotnet test .../CapabilityEndpoint.AotFixture.Tests`（整项目） | 13/13 通过（含发布+原生运行，≈1m32s） |
| 同上 `--filter "FullyQualifiedName~CapabilityEndpointNativeHttpGateTests"` | 4/4 通过（正例 + 负例 + 2 个 publish 故障注入） |
| 同上 `--filter "FullyQualifiedName~NativeGateRunnerContractTests"` | 6/6 通过（含启动 helper 监听超时/监听行不匹配回收、RunProcess 超时保留 partial output） |
| 同上 `--filter "Category!=NativeAotGate"` | 3/3 JIT 集成测试通过（268ms） |
| `dotnet test tests/Integrations/CrestCreates.Mcp.AotFixture.Tests` | 1/1 通过（28s，热缓存） |
| `dotnet test tests/Runtime/Agent/CrestCreates.Agent.Tools.AotFixture.Tests` | 1/1 通过（31s，热缓存） |
| `dotnet test tests/Framework/Api/CrestCreates.DynamicApi.Tests` | 73/73 通过 |
| `dotnet test tests/Framework/Api/CrestCreates.CompatibilityProjection.E2E.Tests` | 9/9 通过 |
| `dotnet build CrestCreates.slnx` | 0 错误 |
| 基线缺口复现（修复前） | 500 NotSupportedException（`DynamicApiResponse` object envelope），见 §结论摘要 2 |

审查修复（2026-10-10，PR #135 review）：
- R135-1：启动逻辑提取为 `NativeServerLauncher`，成功交付前由 helper 承担完整所有权；所有异常路径先回收再抛出，
  仅“address already in use”决定是否重试；异常携带 PID/退出码/输出。回归经真实 helper（非 waiter 直调）验证。
- R135-2：`EvidenceCollector` 先于共享 publish 任务创建；`RunProcessAsync` 超时返回 `TimedOut=true` 并保留 partial
  transcript；新增 publish 抛异常/超时的故障注入测试断言失败 JSON 与 partial logs 落盘。

CI 有效性以 PR 最终 head 的 `ci.yml`/`full-validation.yml` 运行为准；关闭要求中的“有效 CI 的 native 门禁通过”
以该 run 为最终证据。

S1 租户目标协议核心（2026-12-01，本地，~/.dotnet 10.0.114 + 隔离 PG16 `cc-s1-pg`）：

| 命令 | 结果 |
| --- | --- |
| `dotnet test tests/Persistence/CrestCreates.OrmProviders.Tests --filter "FullyQualifiedName~TenantTargetProtocolTests"` | 17/17 通过（JIT 协议套件，Sqlite + scripted dialect，570ms） |
| `dotnet test tests/Persistence/CrestCreates.Data.TenantTarget.AotFixture.Tests` | 1/1 通过（真实 publish/link/run，7 sentinel + 2 负控 exit 1 + 未知控制 exit 2，23s 热缓存） |

首跑失败记录：AotHost 原引用 Data.EFCore，EF Core 反射/动态路径（IL2026/IL3050，migrations）进入
原生编译图导致 ilc 失败；按原语边界裁定拆分独立 EF-free 项目 `CrestCreates.Data.TenantTarget`
（CapabilityMap §3 准入）后重跑通过。负控首跑另暴露门禁脚本共享 schema 问题（sticky 预约冲突），
改为每场景独立 schema 后可重复执行。后续复审发现当时的 second-connection 计数包含第一条连接，详见下方修复复验。

S3/S5/S6 集成树复验（2026-12-01，本地，~/.dotnet 10.0.114 + 单一隔离 PG16 `cc-s1-pg` 127.0.0.1:5497，串行）：

| 命令 | 结果 |
| --- | --- |
| `dotnet test tests/Persistence/CrestCreates.Data.TenantTarget.AotFixture.Tests --no-build` | 1/1 通过（真实 publish/link/run，7 sentinel + 2 负控 + 未知控制拒绝，29s） |
| `dotnet test tests/Framework/Api/CrestCreates.GeneratedCrud.AotFixture.Tests --no-build` | 28/28 通过（含负控，1m36s） |
| `dotnet test tests/Framework/Api/CrestCreates.CapabilityEndpoint.AotFixture.Tests --no-build` | 13/13 通过（含 loopback 请求断言与进程回收，51s） |
| `dotnet test tests/Persistence/CrestCreates.Runtime.Persistence.PostgreSql.AotFixture.Tests` | 1/1 通过（真实 publish/link/run，2m39s） |
| `dotnet test tests/Boundary/CrestCreates.DependencyBoundaries.Tests` | 301/301 通过（含证据账本门禁；需 Organization 223/223、DescriptorDraft 132/132、Runtime.Persistence.PostgreSql 497/497 先行执行写入 executed tuples，3m23s） |
| `dotnet test tests/Framework/Api/CrestCreates.TicketHttpProjection.AotFixture.Tests`（JIT 回归链内） | 6/6 通过（1 JIT + 5 原生事实，集成 fixture：S3 `ContextRequirementMiddleware` + S5 客户 eligibility/绑定租户种子，3m33s） |

复验对象是 S1+S3+S5+S6 文件级集成后的主工作区（跨切片修复：TicketFixtureComposition 双切片合并、
MemoryCustomerRepository 种子租户对齐 fixture 绑定租户、CapabilityContractSpec 两字段 ADP002 分类）。
环境裁定（用户 2026-12-01）：测试环境不使用 MSSQL，统一单一 PostgreSQL；`SqlServerSinkDdlTimingTests`
两条真实 DDL 时序控制保持确定性跳过，**真实 DDL 时序未验证**。AssetManagement/Procurement 两门禁
仍为升级前工具链证据，本轮未复验；其余门禁支持声明边界不变（linux-x64，仅已执行场景）。

复审修复后使用同一隔离 PostgreSQL 16 和 .NET SDK 10.0.114 串行复验：

| 门禁 | 实跑结果 |
| --- | --- |
| TenantTarget AotFixture | 1/1。原生 publish/link/run，7 个成功 sentinel，no-close、second-connection、rebind-bypass 三条独立负控均以 1 退出并输出对应控制标记，无成功 sentinel。未知控制以 2 退出。|
| PostgreSqlRuntime AotFixture | 1/1。原生 publish/link/run。新增 `CRESTCREATES_DURABLE_CONTROL_PLANE_CAPABILITY_CONTEXT_OK` 断言，经草稿存储真实往返保留 Tenant/Authenticated 字段与两类 canonical hash。 |

## vNext 权限内核 B5 全量回归中的原生门禁复跑（2026-12-03，本地，~/.dotnet 10.0.114 + 长驻 PG16 `cc-s1-pg` + RabbitMQ `cc-s1-rabbitmq`，linux-x64，严格串行）

B5 gate 要求全量串行回归（spec §19），其中对全部既有原生门禁做 publish/link/run 复跑；B4/B5 均未新增
原生门禁，本轮只复验既有声明，不扩大任何 `NativeAOT-verified` 范围。16 个门禁全部通过：

| 门禁 | 结果 |
| --- | --- |
| Core.AotHost | 2/2（16s） |
| Data.Abstractions AotFixture | 1/1（36s） |
| TenantTarget AotFixture | 1/1（29s） |
| Runtime.Persistence.PostgreSql AotFixture | 1/1（2m56s） |
| GeneratedCrud AotFixture | 28/28（1m41s） |
| CapabilityEndpoint AotFixture | 13/13（1m30s，§11 指定的 B5 复跑项） |
| TicketHttpProjection AotFixture | 7/7（3m27s） |
| Mcp AotFixture | 1/1（35s） |
| Mcp.Memory AotFixture | 1/1（43s） |
| Agent.ControlPlane.JsonContracts AotFixture | 11/11（1m12s） |
| Agent.Memory.Tools AotFixture | 1/1（39s） |
| Agent.Tools AotFixture | 1/1（27s） |
| EventBus.Local AotHost | 1/1（34s） |
| EventBus.RabbitMQ AotHost | 2/2（2m28s） |
| AssetManagement AotFixture | 3/3（4m13s） |
| Procurement AotFixture | 9/9（2m25s） |

说明：AssetManagement/Procurement 两门禁此前按升级前工具链列账，本轮在 10.0.114 下完成补验；
其余门禁此前已于 10.0.114 复验（见上两节），本轮为 B5 回归中的全量复跑。证据边界不变：仅 linux-x64、
仅实际执行的样本场景，不推导其他 RID/Provider/认证链组合。

## #55 pinned-scope 移除后的原生门禁复跑（2026-12-03，本地，~/.dotnet 10.0.114 + 长驻 PG16 `cc-s1-pg`，linux-x64，严格串行）

#55 将 AOP/权限/缓存/租户/审计拦截器的 provider 解析收口为 `IServiceProviderAccessor` 契约，并删除
`UsePinnedScopeServiceProvider()` 宿主钩子与 `DependencyInjection.StaticAccessor`/`Rougamo.Extensions.*`
包引用。下列既有门禁在改动后按真实 publish/link/run 复跑，全部通过；本轮不新增门禁、不扩大任何
`NativeAOT-verified` 声明：

| 门禁 | 结果 |
| --- | --- |
| Authorization AotFixture | 1/1（36s） |
| CapabilityEndpoint AotFixture | 13/13（1m29s） |
| GeneratedCrud AotFixture | 28/28（1m43s，`CREST_GENERATED_CRUD_TEST_PG_CONNECTION` 指向 `cc-s1-pg`） |
| TicketHttpProjection AotFixture | 7/7（3m34s） |
| AssetManagement AotFixture | 3/3（4m28s） |
| Procurement AotFixture | 9/9（2m24s） |

SaaSHelpdesk.Web（EF 全宿主）附带的原生探索结果：`-p:CrestCreatesPublishMode=aot` publish/link 成功
（EXIT 0）；Development 原生启动中，原 `ServiceScopeFactoryPinnedReplacer` "The ServiceProvider
implementation has changed" 崩溃（exit 134）消失，日志零 pinned 痕迹；现阻断为既有的 NativeAOT DI
组合限制——开放泛型仓储 `IRepository<T, Guid>`/`ICrestRepositoryBase<T, Guid>` 的 `Guid` 为值类型，
`CallSiteFactory.VerifyOpenGenericAotCompatibility` 无法在 AOT 下为开放泛型生成 call site（`ValidateOnBuild`
与运行期解析同因）。该限制属 EF 全宿主原生链未验证边界，与 pinned scope 无关，不在 #55 范围；
SaaSHelpdesk.Web 全宿主原生执行仍未验证。证据边界不变：仅 linux-x64、仅实际执行的样本场景，不推导
其他 RID/Provider/认证链组合。

## #198 EF 全宿主 JIT-only 裁定与组合期 fail-fast（2026-12-03，本地，~/.dotnet 10.0.114 + 长驻 PG16 `cc-s1-pg`，linux-x64，严格串行）

#198 将 EF-backed 全宿主正式裁定为 **JIT-only**（EF Core 官方 AOT 仍实验性；全宿主启动依赖运行时
迁移/模型构建/OpenIddict EF 存储）。开放泛型仓储注册收口到 `AddCrestEfCoreRepositories()`，AOT 组合期
以确定性 `NotSupportedException` fail-fast，替代此前 `VerifyOpenGenericAotCompatibility` 的 10 层 DI
异常墙。原生证据：

- `SaaSHelpdesk.Web`：`-p:CrestCreatesPublishMode=aot` publish/link **EXIT 0**（仅既有 OpenIddict
  IL2026）；原生二进制运行 **exit 134**，唯一根异常
  `System.NotSupportedException: EF Core persistence is JIT-only: runtime model building, migrations and
  open generic repositories require dynamic code, so an EF-backed host cannot start under NativeAOT. ...`
  栈为 `AddCrestEfCoreRepositories` ← `AddCrestWeb` ← `Program`；`VerifyOpenGenericAotCompatibility`
  出现 **0 次**。**原生宿主不可运行是设计内 fail-fast，不构成原生执行覆盖。**
- 六套既有门禁复跑（不新增门禁、不扩大任何 `NativeAOT-verified` 声明）：

| 门禁 | 结果 |
| --- | --- |
| Authorization AotFixture | 1/1（35s） |
| CapabilityEndpoint AotFixture | 13/13（1m26s） |
| GeneratedCrud AotFixture | 28/28（1m39s，`CREST_GENERATED_CRUD_TEST_PG_CONNECTION` 指向 `cc-s1-pg`） |
| TicketHttpProjection AotFixture | 7/7（3m28s） |
| AssetManagement AotFixture | 3/3（4m32s） |
| Procurement AotFixture | 9/9（2m31s） |

JIT 侧配套（同一轮串行）：构建 0 错误；OrmProviders 415/415（+4 新 guard 单测）、SaaSHelpdesk
333/333（前两轮为宿主构建期环境失败——`fs.inotify.max_user_instances=128` 耗尽，堆栈在
`WebApplication.CreateBuilder` 的 FileSystemWatcher，无产品断言失败；以 `DOTNET_USE_POLLING_FILE_WATCHER=1`
重跑全绿）、ErpManagement 11/11、Web.Tests 184/184、IntegrationTests 101/101（排除环境缺 Redis 的
HealthConnectivity；ERP 夹具 `CREST_ERP_TEST_RABBIT_CONTAINER=cc-s1-rabbitmq` 仅用于每夹具临时 vhost
建删，不停止/重建共享实例）。证据边界不变：仅 linux-x64、仅实际执行的样本场景，不推导其他
RID/Provider/认证链组合；#197 PalORM 原生持久化未开始。
