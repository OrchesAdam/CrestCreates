# Issue #197 P4 G4 证据记录：映射、SourceGen 与 Generated CRUD（PalORM）

日期：2026-12-07（S7–S9 收尾终跑）
基线：head `0f1b1f3de652d4a165d6527abb42f3861163ab1e`（worktree 脏：P4 S1–S8 全部改动未提交），
branch `feat/issue-197-p4-generated-crud-typed-adapter-20261207`
环境：linux-x64，SDK 11.0.100；专属容器 `cc-197-pg`（PostgreSQL，127.0.0.1:38645，trust，
`Pooling=false`）；串行执行（一次一个套件，从不并行）。每条日志头部含
`# run/# head/# branch/# start/# cmd/# end/# exit` 元数据。

## G4 对照

| G4 项 | 证据 |
| --- | --- |
| 真实声明→诊断→生成链（独立 NuGet/MSBuild 消费者） | `s8-crud-consumers-class.log`（5/5，含 Package 变体仅凭打包 toolchain/analyzer + vendored PalORM feed 构建）；`s8-negative-consumers.log`（CCCRUD009/CCCREPO003 真实构建失败） |
| 编译顺序断言 | S8 Repository 用例断言 JSON 生成物含 `JsonSerializable(typeof(global::CrudConsumer.Contracts.WidgetDto))`（CRUD bundle 先于 JSON 输入采集进 `Compile`），outputs 清单记录 DTO 所有权；S4 既有 manifest 顺序断言保留 |
| 映射负控 | S3/S4 单测（CCCREPO003/004/005、CCCRUD009 模型层）+ S8 实链（未知 Provider→CCCRUD009，缺 `[Table]`→CCCREPO003） |
| Trim/Native publish-link-run + 真实 PG | `s7-native-gate-suite.log`（NativeAOT publish-link-run 2/2：11 场景全 PASS + 总 sentinel `CRESTCREATES_PALORM_GENERATED_CRUD_NATIVE_OK` + EXIT=0；负控失败回收）；`s7-negative-control-jit.log`（mutation `wrong-expectation` → 逐场景 FAIL、无 sentinel、EXIT=1） |
| JSON/注册闭合 | S7 gate `dual-feature-activation`（handler modules=3、contributions/permissions/json configurators=2、JSON 链含双 context）；S8 JSON 根闭合断言 |
| EF 零 diff / 零回归 | S5 golden 逐字节（CodeGenerator.Tests）；`s9-codegen-full.log` 510/510；`s9-ef-generated-crud-aot.log` 28/28（EF 既有 GeneratedCrud 全矩阵 + EF Native 门禁正负控）；`s9-ormproviders-full.log` 532/532 |
| Provider 切换增量 | `s8-provider-switch.log`（EfCore→PalOrm→EfCore，bundle 逐步重建、回切逐字节复原） |

## 套件结果（串行）

| 套件 | 结果 | 日志 |
| --- | --- | --- |
| `PalOrmGeneratedCrudNativePipelineTests`（NativeAOT 发布+运行+负控） | **2/2**（内部 11 场景 sentinel 全 PASS，EXIT=0） | `s7-native-gate-suite.log` |
| PalORM gate 负控（direct host，JIT 冒烟） | create:FAIL 等 5 项失败、无总 sentinel、EXIT=1 | `s7-negative-control-jit.log` |
| PackageTests 全量（含既有 JSON 契约 29 例 + 新 CRUD 消费者 5 例） | **34/34** | `s8-package-tests-suite.log` |
| `CrudPalOrmConsumerContractTests` | **5/5** | `s8-crud-consumers-class.log` |
| Provider 切换（单例） | **1/1** | `s8-provider-switch.log` |
| 负控消费者（CCCRUD009 / CCCREPO003） | **2/2** | `s8-negative-consumers.log` |
| OrmProviders.Tests（含 EF/PalORM 仓储契约全量） | **532/532** | `s9-ormproviders-full.log` |
| CodeGenerator.Tests（含 CRUD goldens、模型、MSBuild 基线） | **510/510** | `s9-codegen-full.log` |
| IntegrationTests（`FullyQualifiedName~PalOrm`：P3 三套件 + S6 生成 CRUD 契约） | **69/69** | `s9-integration-palorm.log` |
| GeneratedCrud.AotFixture.Tests（EF 既有矩阵 + Native 门禁） | **28/28** | `s9-ef-generated-crud-aot.log` |

运行环境变量（日志头部 `# cmd` 为准）：

```bash
export CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false'
export CREST_GENERATED_CRUD_TEST_PG_CONNECTION="$CREST_PALORM_TEST_PG_CONNECTION"   # EF 生成 CRUD 关系型用例需要
```

## S8 消费者说明（独立 NuGet/MSBuild）

`CrudPalOrmConsumerContractTests` 在夹具临时目录生成两类消费者：

- **Repository 变体**：import 仓库 build 文件（镜像 in-repo Feature），分析器以
  `ProjectReference OutputItemType=Analyzer` 引入；
- **Package 变体**：仅依赖本地 feed 的 `CrestCreates.JsonContracts.Build`（toolchain）与
  `CrestCreates.CodeGenerator`（analyzer，`SuppressDependenciesWhenPacking=true`）、
  `CrestCreates.Core.Abstractions`，PalORM 包来自 vendored `third_party/palorm-feed`。

框架运行时引用走仓库 ProjectReference（真实包分发不在 P4 范围）。CRUD 消费者引用完整框架
依赖图，故不隔离 `globalPackagesFolder`（复用机器缓存 + nuget.org 源），避免每次夹具全量重下载；
toolchain 包仍来自“每夹具一次性临时 feed”，版本固定 1.0.0。

## 诚实边界

- 仅 PostgreSQL（cc-197-pg）/ linux-x64 执行；不推导其他 Provider/RID。
- S8 断言的是生成链与诊断，不是 PalORM 运行时行为（运行时由 S6/S7 覆盖）。
- PalORM typed seam 的三值逻辑/ LIKE 排序规则差异、枚举仅 TEXT 存储等方言边界已在计划 §5
  登记；EF 路径产物零变化由 S5 golden 逐字节锁定。
- Native 门禁的 11 场景中 `second-feature-typed-seam` 只覆盖激活与只读 seam（该 Feature
  故意未织入 `[UnitOfWorkMo]`），写路径由主 Feature 场景覆盖。
