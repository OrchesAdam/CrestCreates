# Issue #197 P5 — G5 Evidence Manifest（R1 收口，2026-12-10）

本清单独立入库，可通过远端源码直接读取；原始日志/运行产物位于 gitignored `logs/issue-197-p5/`
与 `artifacts/asset-nativeaot/`（本地归档，作为引用而非来源）。对照上一轮 G4a 的
Evidence Manifest 口径：准确 SHA、命令、计数、跳过数、Native profile、故障切点、
环境限制与 `NOT_RUN` 严格分离。

## 审查与提交链

- 独立审查 R1：Reviewed HEAD `5e014710b62d25b1886fa8972ce5e22498456334`，裁定
  `PENDING_FINAL_FIX`（0 P0 / 3 P1 / 3 P2）；P5 架构 APPROVED，P4a/Route B APPROVED_RETAINED。
- R1 修复提交（本地，`Refs #197`）：
  - G5-R1-01 + G5-R1-02 准入修复 — `b24e8df7`
    `fix: close the P5 admission findings with explicit test-host and CAP markers`
  - G5-R1-03 结算语义组合 — `d8d94b02`
    `test: compose the P5 settlement semantics with unknown and notification failures`
  - G5-R1-04 lease 活性 — `069d4eb7`
    `fix: bind the PalORM lease liveness to the native transaction`
  - G5-R1-05 回执契约 — `a8abb49a`
    `docs: align the asset record-change receipt contract`
  - G5-R1-06 本清单 + 文档收口 — 本提交（docs）
- 原始 G5 证据链（S1–S9）：`7c955474` / `1845e8e8` / `7a9654c6` / `ff5e1d52` /
  `3f7702d1` / `8a828f2b` / `b5f821fd` / `7ea384ee` / `b07a037b` / `5e014710`。

## Finding → 修复 → 验收映射

| Finding | 修复 | 验收测试 |
| --- | --- | --- |
| G5-R1-01 CAP 假阳性 | CAP 正式入口注册 `DistributedTransactionCompositionMarker`（`ProviderName="CAP"`，无反射）；宿主以编译期类型解析标记并在启动期拒绝 | `PalOrmCapCompositionContractTests`（3）：真实入口一致 DI 形状拒绝 / CAP 缺席可启动 / 拒绝不依赖具体 hosted service 解析；`CapCompositionMarkerTests`（CAP 侧真实入口注册锚定） |
| G5-R1-02 探针/Seam 准入 | 写入探针仅显式测试宿主模式注册（`ASSET_MANAGEMENT_P5_TEST_HOST=1` 或 `AssetManagement:P5TestHost=1`，独立于 palorm profile）；seam 参数（未知切点/未启用/缺标记）在业务副作用前校验 | `PalOrmProbeAdmissionTests`（5）：普通宿主不暴露探针 / 无身份请求不可写 / 禁用 before-commit / 禁用 after-commit / 未知切点，均断言零业务与 outbox 残留 |
| G5-R1-03 结算语义缺口 | 新增结算组合套件（复用 P4a 两世界夹具 + 内核通知路径）；A/B 进程 Kill 测试保留 | `PalOrmBusinessSettlementContractTests`（4）：Unknown 未提交世界双零 / Unknown 已提交世界双持久且投递恢复 / Unknown 不发已提交通知 / 确认提交 + 通知失败保留 outbox 且投递继续 |
| G5-R1-04 lease 活性 | `IUnitOfWorkTransactionIdentity.IsCompleted` 增加原生事务活性（复用受管会话事实：对象终结或连接不可操作即失效） | `PalOrmLeaseLivenessContractTests`（3）：死事务 lease 失效 / 借用拒绝 / 外部资源 lease 拒绝 |
| G5-R1-05 回执契约 | 文档/DDL/代码注释限定效果身份 = `(message_id, tenant_id, asset_id)`；载荷完整性由 writer 写入期保证 | `AssetRecordChangeReceiptContractTests`（1）：Inserted→Duplicate→身份差异 Conflict |
| G5-R1-06 证据入库 | 本清单（独立可读，远源码可见） | — |

## 本轮执行验证（修复头 = `a8abb49a`；严格串行）

| 项 | 命令（环境） | 结果 |
| --- | --- | --- |
| PalOrmHost.Tests | `dotnet test samples/AssetManagement/tests/CrestCreates.Sample.AssetManagement.PalOrmHost.Tests`（`ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING` = cc-197-pg 38645） | **34/34**（含新增 16；~1m） |
| DistributedTransaction.Tests | `dotnet test tests/Runtime/DistributedTransaction/CrestCreates.DistributedTransaction.Tests` | **42/42** |
| OrmProviders.Tests · `~PalOrm` | `dotnet test tests/Persistence/CrestCreates.OrmProviders.Tests --filter 'FullyQualifiedName~PalOrm'`（cc-197-pg） | **117/117** |
| IntegrationTests · `~PalOrm` | `dotnet test tests/Framework/Web/CrestCreates.IntegrationTests --filter 'FullyQualifiedName~PalOrm'`（cc-197-pg） | **76/76** |
| AssetManagement.Tests | `dotnet test samples/AssetManagement/tests/CrestCreates.Sample.AssetManagement.Tests` | **31/31** |
| AssetManagement E2E | `dotnet test samples/AssetManagement/tests/CrestCreates.Sample.AssetManagement.E2E.Tests`（cc-197-pg） | **148 passed / 2 skipped**（live 门控） |
| 整解构建 | `dotnet build CrestCreates.slnx` | **0 errors**（1m33s） |
| Native palorm | `ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING=… bash samples/AssetManagement/scripts/run-nativeaot-golden-scenario.sh palorm` | **SCRIPT_EXIT=0**；sentinel `CRESTCREATES_ASSET_PALORM_GOLDEN_OK`；invalid-selector 负控通过；产物复合信号（ELF `7f454c46`、无入口 runtimeconfig/托管 DLL、无 CoreCLR 宿主库）；产物 `artifacts/asset-nativeaot/run-68g6y8` |

## Native 证据区分

- 本轮 Native 实际执行提交：`a8abb49a`（修复头）。其后仅为 docs 变更（本清单提交）。
- 原始 S7 Native（`all` profile、4 sentinel）执行提交：`7ea384ee`；最终 PR HEAD 与
  Native 执行提交不一致时以本节说明为准，不将 docs-only 变更表述为重新执行过 Native。
- 平台承诺：仅 linux-x64 / PostgreSQL 16 已执行。

## 环境与限制

- PostgreSQL：`cc-197-pg`（`127.0.0.1:38645`，trust，唯一用户 postgres）；
  Native 业务 DDL 由脚本在宿主启动前经临时 psql 容器显式应用（PORM-I08）。
- 故障切点：进程 Kill（before-commit / after-commit，env 门控 seam）、PG backend 终止
  （Unknown 未提交世界）、先行提交原生事务后再让结算失败（Unknown 已提交世界，
  **确定性结算结果证据**——模拟 COMMIT 确认丢失后的结算分支，不是传输层 COMMIT
  回执拦截/网络故障注入）、确定性通知失败（`IDomainEventPublisher` 测试替身）。
- **NOT_RUN**：远端 CI（R1 时该分支 Check Runs = 0）；未在本轮执行的还包括
  fork 侧 PalORM 包回归（由 fork 发布治理 PR 承载）与 `~PalOrm` 之外的完整
  IntegrationTests 矩阵。以上保持 `NOT_RUN`，不提升为 PASS。
- 诚实边界沿用 G5 README（CAP 不支持、同库约束、lease 签发域、seam 覆盖切点、
  平台承诺、single-file IL 盲区登记）。
