# Issue 197 P0 本地验收记录

> **归档说明（2026-12-03）**：本目录是 2026-12-01 P0 实验的日志归档（`logs/` 与 `status.tsv`），
> 证据身份是 **CrestCreates net10.0 契约基线（`d0505d77`，SDK 10.0.114）+ PalORM net11 工具链**。
> 原始可复跑工作区（SDK、包缓存、生成包、源码副本，约 4.8G）位于 `/tmp/crest-197-p0.cYM6Dr`，
> 属临时目录；重建入口为其中的 `env.sh` / `qualify.sh` / `qualify-candidate.sh` / `qualify-composition.sh`。
> PR #201 完成 net11 升级后，P0 组合证据需按 ADR §8 在 net11 线重跑；此前不得引用为 net11 结论。

执行日期为 2026-12-01。本目录为**归档副本**：保留全部日志（`logs/`，71 文件）、三个候选包（`candidate-feed/`，`CrestCreates.PalORM.*` 7.1.0-p0.6360a997）、消费者与夹具源码（`consumer/`、`candidate-consumer/`、`composition/`，含锁文件与还原图）、包内容检查脚本（`check-packages.py`）以及复跑脚本（`verify-evidence.py`、`env.sh`、`qualify*.sh`）。原始工作区的其余内容（钉版 SDK、1.7G 包缓存、生成源码、诊断、原生 ELF 二进制，约 4.8G）不随仓库提交，保留在 `/tmp/crest-197-p0.cYM6Dr` 临时目录；原生二进制的 SHA256 记录在 [native-sha256.txt](logs/native-sha256.txt)。数据库来自专用 loopback 容器，PG 16.16 与 MySQL 8.4.13。继承集成测试同时使用两种数据库，独立消费和跨框架组合仅使用 PostgreSQL。

| 验收点 | 结果 | 证据 |
| --- | --- | --- |
| PalORM 原样 Release 构建 | 0 warning、0 error | [构建](logs/inherited-build.log) |
| PalORM 原样继承套件 | Core 824/824，SourceGen 278/278，Integration 727/727，零跳过 | [Core](logs/inherited-core.log) · [SourceGen](logs/inherited-sourcegen.log) · [Integration](logs/inherited-integration.log) |
| SDK、驱动和编译器 | SDK 10 解析负控、net10 NuGet NU1202、Analyzer CS9057、单改 TFM 编译失败。Npgsql 11 在 SDK 10 上真实执行 SELECT 1 | [SDK10](logs/sdk10-exact-build.log) · [NU1202](logs/consumer-net10-runtime-red.log) · [CS9057](logs/analyzer-net10.log) · [TFM 试改](logs/retarget-net10-clean-provenance.log) · [驱动](logs/driver-net10.log) |
| 原包 ID 独立 PostgreSQL 消费 | JIT 通过，Linux x64 NativeAOT publish/link/run 通过 | [JIT](logs/consumer-jit.log) · [原生发布](logs/consumer-native-publish.log) · [ELF](logs/consumer-native-file.log) · [执行](logs/consumer-native.log) |
| fork 独立包 ID | Core/PG/SG 三包，SourceGen 文件名轴 RED→GREEN，验证 nuspec、许可证、包内容、targets 导入、锁定还原和真实 PG 原生运行 | [包检查](logs/candidate-package-contents.log) · [打包负控](logs/candidate-package-id-only-red.log) · [targets 导入](logs/candidate-imported-build-items.log) · [锁定还原](logs/candidate-locked-restore.log) · [原生执行](logs/candidate-native.log) |
| Crest net10 契约和两个生成器 | Crest Core.Abstractions 和 CodeGenerator 使用 SDK 10 编译，SDK 11 主机消费该契约并在同一次编译运行两套生成器。Trim 和真实 PostgreSQL NativeAOT 执行均通过 | [Trim 发布](logs/composition-trim-publish.log) · [Trim 执行](logs/composition-trim.log) · [原生发布](logs/composition-native-publish.log) · [原生执行](logs/composition-native.log) |
| P1 受管事务探针 | JIT 和原生都拒绝借入另一物理连接上的活事务，退出 10。JIT 同连接正向对照回滚后观察为零，失效事务在 JIT 和原生都连续两次拒绝写入 | [JIT RED](logs/probe-external-connection.log) · [原生 RED](logs/consumer-native-external-red.log) · [回滚](logs/probe-same-session-rollback.log) · [失效](logs/consumer-native-expired.log) |

[独立包锁文件](candidate-consumer/packages.lock.json) · [独立包校验和](logs/candidate-package-sha256.txt) · [原生校验和](logs/native-sha256.txt) · [SDK 校验](logs/sdk-tarball-hash.txt) · [本地证据汇总](logs/local-evidence-verified.log)

## 复跑

在本目录执行以下命令可复核归档内容：留存日志、案例退出码、sentinel、继承套件计数、候选包 SHA256/SHA512 contentHash（对照锁文件）以及原生二进制的 SHA256 记录。无需数据库，也不需要完整工作区；若把原始工作区中的原生二进制放回对应相对路径（`native/Consumer` 等），脚本会额外校验 ELF 与哈希。

```bash
python verify-evidence.py
```

复跑执行夹具时，将 [env.sh](env.sh) 中的 `P0_DIR` 和 PostgreSQL 连接换成新的专用实例，并导出 `PALORM_MYSQL_CONNECTION` 后执行以下命令。组合脚本使用同一专用 PostgreSQL 实例下名为 `palorm_composition` 的独立数据库。测试会创建、修改和清理表，应使用空的临时数据库。全量复跑用新包缓存和本地 feed，以免复用旧的同版本包。

### 从干净检出重建工作区

脚本按 `env.sh` 的 `P0_DIR` 布局读取工作区（`fork/`、`inherited/`、`candidate/`、`consumer/`、`candidate-consumer/`、`composition/`、`crest-contracts/`、`feed/`、`logs/`、`sdk/`）。归档提供复跑脚本与消费者/夹具源码；其余按固定输入重建：

1. 钉版 SDK 11.0.100：官方 `dotnet-sdk-11.0.100-linux-x64.tar.gz` 的 SHA-512（已与 .NET 11 release metadata 核对）见 [sdk-tarball-hash.txt](logs/sdk-tarball-hash.txt)；解压到 `$P0_DIR/sdk` 并创建 `.ready`。原始 `sdk-checksum.log` 只是当时 `sha256sum -c` 的 OK 记录，不作为重建依据。
2. PalORM 源：克隆 `OrchesAdam/PalORM` 并检出 `6360a997`。`fork/` 为原树（产出 `PalORM.*` 原包 ID 包）；`candidate/` 叠加 [包身份差异](logs/package-identity.diff)（包 ID/RepositoryUrl/LICENSE/targets 改名，产出 `CrestCreates.PalORM.*`）；`inherited/` 为跑继承套件的树。
3. Crest 契约：检出 `d0505d77` 到 `crest-contracts/`；组合脚本另需 `~/.dotnet` SDK 10.0.114（历史证据身份的一部分）。
4. 数据库：专用 loopback PostgreSQL 16.16（`palorm` 与 `palorm_composition` 两库）与 MySQL 8.4.13。
5. 包缓存：新建 `nuget/`、`nuget-http/`、`feed/`，不复用同版本旧包。

`qualify.sh` 对必需步骤做**双重断言**：既检查退出码（既知 RED：`consumer-net10-runtime-red`=1 且日志必须含 `NU1202`；`probe-external-connection`=10、`consumer-native-external-red`=10），也检查本次运行日志中的诊断/sentinel（`P0_PACKAGE_POSTGRESQL_OK`、`P0_SAME_SESSION_ROLLBACK_OK`、`P0_EXPIRED_TRANSACTION_OK`、`P0_RED_EXTERNAL_CONNECTION`；继承套件 `succeeded: 824/278/727` + `failed: 0` + `skipped: 0`）；原生产物必须为 ELF（magic + `file` 输出）。任一偏差、错误原因的 RED（如 `NU1301` 顶替 `NU1202`）或静默无 sentinel 都会打印 `QUALIFY_FAILED` 命名清单并非零退出。沙箱已验证四类注入全部被捕获：分包 19、继承构建 17、恢复失败 `NU1301`、原生 exit 10 无输出。`qualify-candidate.sh` 与 `qualify-composition.sh` 以 `set -euo pipefail` + sentinel grep + ELF magic 收口。

```bash
bash qualify.sh
bash qualify-candidate.sh
bash qualify-composition.sh
```

候选包从当前快照重建时，使用 [打包差异](logs/package-identity.diff) 和 `bash qualify-candidate.sh`。其包元数据写入基线 SHA，实际本地制品还包含该打包差异。正式发行需使用包含变更的提交 SHA。临时原始打包和改名试验的失败记录保留在 [状态账本](logs/status.tsv)。[ADR](../2026-12-03-issue-197-p0-adr.md) 记载支持边界及 G0 评审条件。
