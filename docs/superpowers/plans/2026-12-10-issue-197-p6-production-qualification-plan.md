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
