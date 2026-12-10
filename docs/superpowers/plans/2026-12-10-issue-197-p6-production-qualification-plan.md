# Issue #197 P6 — Production Qualification 计划（设计稿，待维护者评审）

日期：2026-12-10；状态：**设计稿**（未获准执行体量类工作前只做设计/记录）。
上承：P5/G5 独立复审 R2（PR #209 @ `b4ee1596`）——G5 实现审查 `APPROVED`，
Full G5 Execution Certification `PENDING_CI`；维护者裁定 P5 产品代码停止开发、进入 P6。
冻结面：P4a / Route B `APPROVED_RETAINED`；crest.4 包身份冻结（`third_party/palorm-feed/`）。

## 1. 目标与退出条件

在不新增功能的前提下完成 Production Qualification：闭合 Final Execution Gate 的执行
义务，验证金链在长时间运行与并发条件下的生产适用性，并清结 R2 三项非阻断结转。
P6 完成 = Q1–Q4 全部关闭且证据独立入库 + Q5 卫生项关闭；Q6 按维护者批准的预算
执行或显式延期。合并/发布动作仍由维护者决定，不自动合并。

## 2. 硬边界（R2 Stop Conditions）

- 无 R3 架构复审；无新增 P5 功能；无 SG / ORM 重构；无第二套事务协调器。
- 无投机性测试扩张——Q6 仅在维护者批准时长/并发预算后执行。
- 冻结 crest.4 包身份；不改上游仓库。
- `NOT_RUN` 不得被静默豁免或提升为 PASS；未执行项须显式记录或书面风险接受。

## 3. 工作项

### Q1 Final Execution Gate（P0，执行义务自 R2 结转）

在最终 HEAD 执行完整验证矩阵（远端 CI 或等价本地完整串行矩阵），逐套件记录
命令/计数/跳过/环境门控：

- OrmProviders 全量、IntegrationTests 全量（含 `~PalOrm` 之外的矩阵；依赖共享
  ERP/RabbitMQ/health 服务的用例按环境门控单列，不得隐式通过）、DependencyBoundaries、
  CodeGenerator、PackageTests（如涉及）、samples 三套（AssetManagement/PalOrmHost/E2E）、
  Native `all` + `palorm` 两 profile。
- 产出：更新 `docs/superpowers/plans/2026-12-09-issue-197-p5-g5-evidence-manifest.md`
  或新增 P6 evidence manifest；远端 CI 不可用时记录等效矩阵与残余缺口，由维护者
  书面裁定（风险接受须明确未执行矩阵与结转义务）。
- 备注：R1 期间 Materialization 套件的 136 残留 schema 事件表明长矩阵前必须先完成 Q5。

### Q2 G5-R2-N01 Lease 签发语义对齐（P1 跟进）

`TryAcquireCurrentLease` 与原生事务活性对齐：死事务（对象终结/连接不可操作）应返回
`false` 且 `lease = null`，而不是签发出 `IsValid=false` 的新 lease。借用方/appender
的现有拒绝保持不变；补签发拒绝夹具（死事务 → 不签发），受管窗口正常路径零回归
（PalOrmHost 34/34 基线 + OrmProviders `~PalOrm` + IntegrationTests `~PalOrm`）。

### Q3 G5-R2-N02 探针边界收口（P2 跟进）

- 文档语义：缺执行身份的请求拒绝 **不等于** Capability 授权语义，探针整体仍仅限
  显式测试宿主域；在边界文档/清单中明确区分。
- 缺标记准入：登记为聚焦用例——`ASSET_MANAGEMENT_P5_CRASH_SEAMS=1` 但缺
  `ASSET_MANAGEMENT_P5_CRASH_MARKER` 时 seam 请求在任何业务写入前拒绝（零残留）。
- 生产资格声明：生产部署检查清单禁止 `ASSET_MANAGEMENT_P5_TEST_HOST` /
  `AssetManagement:P5TestHost` / crash seam 变量；Native/生产 profile 不注册写入探针。

### Q4 G5-R2-N03 故障证据归因修正（P2 跟进）

把「先行提交原生事务」的世界在 manifest/README/PR 文本中统一表述为**确定性结算结果
证据**（settlement-outcome evidence，模拟丢失 COMMIT 确认后的结算分支），不得与
传输层 COMMIT 回执拦截/网络故障注入混同。

### Q5 Test Infrastructure Hygiene（P1 前置，R1 §5 建议）

进入长矩阵与 Q6 前建立独立卫生工作项：每次运行 schema 的创建/清理/异常中断回收、
E2E fixture 的 schema 泄漏治理、共享 PostgreSQL 测试服务的资源卫生与数据库级操作
隔离。验收：连续两次完整矩阵运行后 pg_namespace 无增长；异常中断场景可回收。

### Q6 长时间运行与并发资格（P2，条件性）

Q5 关闭后，按维护者批准的时长/并发预算执行金链长跑与并发压力（含 outbox 投递、
效果一次、lease 借用与崩溃恢复窗口），不新增功能面。未获批准前不启动。

## 4. 执行与证据纪律

严格串行测试（一次一个套件；长套件后台 + 完成通知，不并行）；证据归档 gitignored
`logs/issue-197-p6/` + 独立入库 manifest；每工作项窄提交、`Refs #197`；推送/PR/合并
逐次放行。环境沿用 `cc-197-pg`（38645，trust）；共享容器不动。

## 5. 待维护者裁定

1. 本设计稿是否照此执行，或调整工作项范围/顺序。
2. Q1 矩阵的远端 CI 路径（CI 若可运行，优先 CI；否则等价本地矩阵 + 书面风险接受口径）。
3. Q6 是否在 P6 内执行及其时长/并发预算。

## 6. 执行记录（2026-12-10）

### Q5 Test Infrastructure Hygiene — DONE（双跑零增长）

- 初始实现 `061dff4c`：`PostgreSqlTestSchemaCleanup`（进程级注册表 +
  `AppDomain.ProcessExit` 兜底、`GeneratedRegex` 校验 schema 名）+ E2E/PalOrm 夹具接线 +
  `TestSchemaHygieneTests`（candidate factory dispose 后 schema 消失，1/1）+
  `drop-orphaned-test-schemas.sh`（dry-run 默认）+ Native 脚本 trap 清理。
- 首轮全矩阵（green）后归因发现缺口：**vstest testhost 中 ProcessExit 兜底不可靠** —
  E2E 套件绿色通过仍遗留 6 个 `crest_asset_production_*` + 1 个 `crest_asset_release_*`
  schema；显式 `TryDrop` 路径（runtime_e2e/itest_/candidate/golden/fixture）集合零增长。
  旧 schema 上个别「今日」文件经 `pg_stat_user_tables` 与文件 mtime 交叉核对，为
  ANALYZE/hint-bit 触碰噪声，非今日测试写入。
- 修复 `2af6bec7`：`HostDatabase` 成为 schema 所有者（`IDisposable` → 显式 `TryDrop`），
  全部构造点改为测试作用域 `using var database`；同测试跨 factory 重启场景在作用域末尾
  最后释放，语义不变；ProcessExit 仅保留为崩溃兜底。
- 双跑终验：修复后**连续两遍完整等价矩阵**（build + JIT 全段 + NativeAOT 14 门）均
  **102/102 PASS**，且两遍前后 crest-test-pg16 与 cc-197-pg 的 schema 集合均**零增长**
  （台账 `logs/issue-197-p6/q1/status-pass2.tsv` / `status.tsv`）。Q5 接线前的历史残留
  （crest-test-pg16 57 个 / cc-197-pg 22 个，主体为 11-19/11-20 及更早运行，另含修复前
  本次首轮遗留的 7 个）保持原样，由 `drop-orphaned-test-schemas.sh` 可枚举回收，
  不在测试路径中自动删除。

### Q2 G5-R2-N01 — DONE

- `36952268`：`PalOrmUnitOfWork.TryAcquireCurrentLease` 在原生事务不可用
  （连接非 `Open` 或读取异常）时返回 `false` 且 lease 为 `null`；
  `PalOrmLeaseLivenessContractTests` 断言死事务不再获得 lease。

### Q3 G5-R2-N02 — DONE

- `12544e45`：新增 missing-marker 准入用例（seam 开启、无就绪标记 → 500、业务/outbox
  零残留）；支持矩阵补充「缺执行身份 = 适配器鉴权缺失，非 Capability 授权语义」与
  生产禁用测试专属激活设置的清单。

### Q4 G5-R2-N03 — DONE

- `bb216281`：结算契约注释与证据 manifest 统一为「确定性结算结果证据
  （settlement-outcome）」，与传输层 COMMIT 回执拦截/网络故障注入区分。

### Q1 Final Execution Gate — 本地 CI 等价矩阵 DONE，远端 CI 运行中

- 远端 CI 工作流此前 `disabled_manually`，已启用（`CI` = active；`pull_request` +
  `workflow_dispatch`）。
- 远端首次运行 `48463172572`（@ `a812c843`）：前 38 步全 PASS（含 AssetManagement 全链、
  Integration、CAP、Tooling、MCP），在 `Test — Dependency Boundaries` 失败——
  `CapabilityMapCoverageArchitectureTests.MapLinks_AllResolve`：
  `CapabilityProjectIndex.json` 的 #197 navigation 指向 gitignored 的
  `logs/issue-197-p3/g3/README.md`，干净 checkout 必然断链（本地因工作树残留该文件而
  假绿）。后续台账门与 NativeAOT 门未执行（skipped）。
- 修复 `20a3936f`：navigation 改指已提交的 P3 计划文档；`MapLinks_AllResolve` 增加
  防护——解析目标落入仓库 `logs/`（gitignored 证据目录）即视为断链，杜绝同类假绿。
- 修复后远端运行 `48474002852`（@ `52fb038a`）：**success，1h41m31s**，全步骤执行通过
  ——含 `Dependency Boundaries`、Control Plane 台账门、全部 NativeAOT 门（Capability/
  Core/GeneratedCrud/GeneratedCrud PalORM/Ticket/Authorization/MCP/Agent.Tools/UoW/
  LocalEvent/RabbitMQ 真 broker/Memory JSON/ControlPlane JsonContracts）、
  native 证据 artifact 上传与 Phase 9c 元组守卫。Q1 远端执行门关闭。
- 本地驱动 `logs/issue-197-p6/q1/run-matrix.sh` 逐步镜像 `ci.yml`（多项目步骤拆为
  单套件行，严格串行、逐行 continue-on-error 汇总）。台账 103 行：102 PASS；
  唯一 FAIL 为 `IntegrationTests` 首跑 —— `TestServiceControl` 的 docker 分支要求
  `DOCKER_HOST`，本机 `docker` 为 podman shim（无 `/var/run/docker.sock`）；
  切换受支持的 `CREST_TEST_CONTAINER_CLI=podman` 本地映射后重跑 **179/179 PASS**。
  属环境映射，非产品缺陷；CI（真 Docker）保持 docker 分支不变。
- PASS 步骤累计 4930s（≈82 min）+ 构建段（restore 4s / build 67s / compose 14s）；
  NativeAOT 14/14 PASS（含 GeneratedCrud PalORM 原生门、RabbitMQ 真 broker、
  Memory/ControlPlane JSON 契约门）；Phase 9c 元组守卫 PASS；全部步骤实际执行，
  无 NOT_RUN 提升。
- 证据：`logs/issue-197-p6/q1/status.tsv` + 每步独立日志（gitignored）。

### Q6 — 未启动

等待维护者批准时长/并发预算。

### 范围外流转

- CI 性能优化（NuGet 缓存、并行 job 拆分、NativeAOT 独立 job；容器运行时保持 Docker）
  另立 follow-up issue #210，不并入 P6 验收。

### Final Review P2 收尾（2026-12-10）

Final Production Qualification Review（HEAD `dd625ff4`，0 P0 / 0 P1 / 2 non-blocking P2，
APPROVED_TO_MERGE）的两条 P2 处置：

- **P6-N01（DONE，`207c4489`）**：`PostgreSqlTestSchemaCleanup.TryDrop` 改为 **DROP 成功后
  才注销**；连接/DDL 失败保留登记并记录可观察诊断（`CleanupFailures` + 进程退出 stderr），
  进程退出兜底会重试失败项。新增判别测试
  `Failed_drop_keeps_registration_so_the_exit_failsafe_retries`（不可达连接 → 返回 false、
  登记保留、诊断可观察）。`drop-orphaned-test-schemas.sh` 注明 `--apply` 不得接入 CI 自动化。
- **P6-N02（DONE，`d3111c63`）**：`CapabilityProjectIndex.json` 的 #197 条目更新为
  「JIT 与 NativeAOT 均已资格验证」，navigation 增补 Support Matrix §6 与 P6 资格记录
  （链接守卫保持全绿）。
- 验证（串行）：Boundary 映射类 5/5、卫生探针 2/2、E2E 全量 150/152（+2 skipped）、
  PalOrmHost 35/35、PalOrm 5/5；随后推送触发远端 CI，该 run 终态作为合并前门。
