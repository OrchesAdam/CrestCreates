# Issue #197 P4a — G4a 证据清单（Evidence Manifest）

本清单是 R6 独立审查 G4A-R6-04 要求的可独立读取的证据摘要；原始日志仍归档在
gitignored 的 `logs/issue-197-p4a/g4a/`（不入库）。本清单**不构成 G4a 全绿自我认证**，
完整 G4a 裁定权在独立审查。

## 0. 身份

- ReviewedHead（独立审查 R6 输入）：`abd8402cd34eca17063e34efa3e8d9298cd581ab`
- 本轮修复：R6 修复提交（本清单随该提交入库；PR #209 正文记录修复后的最终 HEAD）
- SDKVersion：`11.0.100`（`/home/orches/.dotnet/sdk/11.0.100`）
- PackageVersions：`CrestCreates.PalORM.Core / PostgreSql / SourceGen @ 7.1.0-crest.4`
  （feed `third_party/palorm-feed`，fork `OrchesAdam/PalORM @ 9b34c4bb`）
- PostgreSQL：`cc-197-pg`（postgres 16，`127.0.0.1:38645`，每用例独立 schema）
- 执行纪律：所有套件串行（一次一个 `dotnet test`；Web 宿主套件
  `-- xUnit.MaxParallelThreads=1`）；判定以套件摘要为准（`Passed!`/`Failed!`），管道退出码
  仅记录、不作通过依据。

## 1. 证据分类（诚实区分，不将 NOT_RUN 晋升为 PASS）

| Evidence | Status |
| --- | --- |
| 本地受影响回归套件（下表） | `REPORTED_PASS` |
| 本地全解决方案构建（CI 口径） | `REPORTED_PASS`（上一收口轮；本轮 src 仅注释变更） |
| 全量 IntegrationTests（175 例） | `ENVIRONMENT_BLOCKED`（ERP PG/AMQP/RabbitMQ、health PG17/Redis 为已停止的共享外部服务；矩阵在 CI 侧执行） |
| 远端 CI（本分支） | `NOT_RUN`（GitHub Check Runs = 0；最终门禁认证前须执行 CI 或等价完整环境验证） |
| 独立审查 R6 | `COMPLETED_WITH_FINDINGS`（0 P0 / 1 P1 / 3 P2；本清单对应其修复轮） |

## 2. 套件清单（本轮修复后重跑，串行）

| SuiteName | ExecutedCommand | Total | Passed | Failed | Skipped | Environment | ExitCode | EvidenceReference |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| CrestCreates.OrmProviders.Tests | `dotnet test tests/Persistence/CrestCreates.OrmProviders.Tests --no-build` | 538 | 538 | 0 | 0 | linux-x64 / net11 | 0 | `logs/issue-197-p4a/g4a/r6/ormproviders.log` |
| CrestCreates.IntegrationTests（`~PalOrm`） | `CREST_PALORM_TEST_PG_CONNECTION=… dotnet test tests/Framework/Web/CrestCreates.IntegrationTests --no-build --filter "FullyQualifiedName~PalOrm" -- xUnit.MaxParallelThreads=1` | 76 | 76 | 0 | 0 | `cc-197-pg` | 0 | `logs/issue-197-p4a/g4a/r6/integrationtests-palorm.log` |
| `PalOrmExternalMappingPrecompileTests`（定向） | `dotnet test tests/Tooling/CrestCreates.CodeGenerator.Tests --no-build --filter "FullyQualifiedName~PalOrmExternalMappingPrecompileTests"` | 8 | 8 | 0 | 0 | linux-x64 / net11 | 0 | `logs/issue-197-p4a/g4a/r6/precompile-protocol.log` |
| CrestCreates.CodeGenerator.Tests | `dotnet test tests/Tooling/CrestCreates.CodeGenerator.Tests --no-build` | 552 | 552 | 0 | 0 | linux-x64 / net11（18m53s） | 0 | `logs/issue-197-p4a/g4a/r6/codegenerator.log` |
| CrestCreates.PalORM.Materialization.Tests | `CREST_PALORM_TEST_PG_CONNECTION=… dotnet test tests/Persistence/CrestCreates.PalORM.Materialization.Tests --no-build` | 10 | 10 | 0 | 0 | `cc-197-pg` | 0 | `logs/issue-197-p4a/g4a/r6/materialization.log` |

R6 修复未触及以下套件（证据来自上一收口轮 @ `abd8402c`，本表仅登记引用）：

| SuiteName | Total | Passed | Environment | EvidenceReference |
| --- | --- | --- | --- | --- |
| CrestCreates.JsonContracts.BuildTasks.Tests | 162 | 162 | linux-x64 / net11 | `logs/issue-197-p4a/g4a/r4/rerun/buildtasks-jsoncontracts.log` |
| CrestCreates.BuildTasks.Tests | 133 | 133 | linux-x64 / net11 | `logs/issue-197-p4a/g4a/r4/rerun/buildtasks-bootstrap.log` |
| CrestCreates.JsonContracts.Build.PackageTests | 36 | 36 | linux-x64 / net11 | `logs/issue-197-p4a/g4a/r4/rerun/packagetests.log` |
| CrestCreates.Sample.AssetManagement.Tests | 31 | 31 | linux-x64 / net11 | `logs/issue-197-p4a/g4a/r4/rerun/assetmanagement.log` |
| CrestCreates.GeneratedCrud.AotFixture.Tests | 28 | 28 | `cc-197-pg`（`CREST_GENERATED_CRUD_TEST_PG_CONNECTION`） | `logs/issue-197-p4a/g4a/r4/rerun/generatedcrud-aotfixture.log` |
| CrestCreates.DependencyBoundaries.Tests | 333 | 333 | `cc-197-pg`（`CREST_RUNTIME_PG_CONNECTION`，11m17s） | `logs/issue-197-p4a/g4a/r4/rerun/boundary.log` |
| 全解决方案构建 | — | 0 错误 | CI 口径：`dotnet restore CrestCreates.slnx` + `dotnet build CrestCreates.slnx --no-restore` | `logs/issue-197-p4a/g4a/r4/rerun/solution-build.log` |

## 3. R6 Required Fixes 对应关系

- **G4A-R6-01（P1）**：`ConcurrencyStampOutcomeContractTests`（EF Core，4 例）与
  `PalOrmCommitUnknownStampContractTests`（PalORM/真实 PG，4 例）——Unknown × 旧戳 /
  新戳两世界、无错误 committed 通知、新 UoW 快照恢复、无自动重放、实体戳非提交权威。
- **G4A-R6-02（P2）**：计划 §5.2.1 与 §5.2.2、Support Matrix §7 验收入口与
  `MaterializationBenchmarkTests` 注释统一为端到端分配预算对照的限定表述。
- **G4A-R6-03（P2）**：Support Matrix §7.3 wire 契约表 +
  `PalOrmExternalMappingDeclaration` XML 注释 +
  `Prepare_crud_omits_the_factory_key_for_the_object_initializer_strategy`（precompile
  层精确 JSON）。
- **G4A-R6-04（P2）**：本清单。

## 4. 边界

- 本地证据仅覆盖实际执行的 linux-x64 / net11 / PostgreSQL 16 场景。
- 全量 IntegrationTests 与远端 CI 不记通过；最终门禁认证前须在 CI 或等价完整环境执行。
- `logs/` 为 gitignored 归档；本清单字段（ReviewedHead、命令、计数、环境、引用路径）可在
  本地按引用逐条复核。
