# Issue 197 P0 本地验收记录

> **归档说明（2026-12-03）**：本目录是 2026-12-01 P0 实验的日志归档（`logs/` 与 `status.tsv`），
> 证据身份是 **CrestCreates net10.0 契约基线（`d0505d77`，SDK 10.0.114）+ PalORM net11 工具链**。
> 原始可复跑工作区（SDK、包缓存、生成包、源码副本，约 4.8G）位于 `/tmp/crest-197-p0.cYM6Dr`，
> 属临时目录；重建入口为其中的 `env.sh` / `qualify.sh` / `qualify-candidate.sh` / `qualify-composition.sh`。
> PR #201 完成 net11 升级后，P0 组合证据需按 ADR §8 在 net11 线重跑；此前不得引用为 net11 结论。

执行日期为 2026-12-01。诊断、临时源码、SDK、仓库副本、锁文件和包均位于本目录。数据库来自专用 loopback 容器，PG 16.16 与 MySQL 8.4.13。继承集成测试同时使用两种数据库，独立消费和跨框架组合仅使用 PostgreSQL。

| 验收点 | 结果 | 证据 |
| --- | --- | --- |
| PalORM 原样 Release 构建 | 0 warning、0 error | [构建](logs/inherited-build.log) |
| PalORM 原样继承套件 | Core 824/824，SourceGen 278/278，Integration 727/727，零跳过 | [Core](logs/inherited-core.log) · [SourceGen](logs/inherited-sourcegen.log) · [Integration](logs/inherited-integration.log) |
| SDK、驱动和编译器 | SDK 10 解析负控、net10 NuGet NU1202、Analyzer CS9057、单改 TFM 编译失败。Npgsql 11 在 SDK 10 上真实执行 SELECT 1 | [SDK10](logs/sdk10-exact-build.log) · [NU1202](logs/consumer-net10-runtime-red.log) · [CS9057](logs/analyzer-net10.log) · [TFM 试改](logs/retarget-net10-clean-provenance.log) · [驱动](logs/driver-net10.log) |
| 原包 ID 独立 PostgreSQL 消费 | JIT 通过，Linux x64 NativeAOT publish/link/run 通过 | [JIT](logs/consumer-jit.log) · [原生发布](logs/consumer-native-publish.log) · [ELF](logs/consumer-native-file.log) · [执行](logs/consumer-native.log) |
| fork 独立包 ID | Core/PG/SG 三包，SourceGen 文件名轴 RED→GREEN，验证 nuspec、许可证、包内容、targets 导入、锁定还原和真实 PG 原生运行 | [包检查](logs/candidate-package-contents.log) · [打包负控](logs/candidate-package-id-only-red.log) · [targets 导入](logs/candidate-imported-build-items.log) · [锁定还原](logs/candidate-locked-restore.log) · [原生执行](logs/candidate-native.log) |
| Crest net10 契约和两个生成器 | Crest Core.Abstractions 和 CodeGenerator 使用 SDK 10 编译，SDK 11 主机消费该契约并在同一次编译运行两套生成器。Trim 和真实 PostgreSQL NativeAOT 执行均通过 | [Trim 发布](logs/composition-trim-publish.log) · [Trim 执行](logs/composition-trim.log) · [原生发布](logs/composition-native-publish.log) · [原生执行](logs/composition-native.log) |
| P1 受管事务探针 | JIT 和原生都拒绝借入另一物理连接上的活事务，退出 10。JIT 同连接正向对照回滚后观察为零，失效事务在 JIT 和原生都连续两次拒绝写入 | [JIT RED](logs/probe-external-connection.log) · [原生 RED](logs/consumer-native-external-red.log) · [回滚](logs/probe-same-session-rollback.log) · [失效](logs/consumer-native-expired.log) |

[独立包锁文件](candidate-consumer/packages.lock.json) · [独立包校验和](logs/candidate-package-sha256.txt) · [原生校验和](logs/native-sha256.txt) · [SDK 校验](logs/sdk-checksum.log) · [本地证据汇总](logs/local-evidence-verified.log)

## 复跑

在本目录执行以下命令可复核留存日志、案例状态、包图、包哈希和 ELF 文件。无需数据库。

```bash
python verify-evidence.py
```

复跑执行夹具时，将 [env.sh](env.sh) 中的 PostgreSQL 连接换成新的专用测试数据库，并导出 `PALORM_MYSQL_CONNECTION` 后执行以下命令。组合脚本使用同一专用 PostgreSQL 实例下名为 `palorm_composition` 的独立数据库。测试会创建、修改和清理表，应使用空的临时数据库。全量复跑用新包缓存和本地 feed，以免复用旧的同版本包。

```bash
bash qualify.sh
bash qualify-candidate.sh
bash qualify-composition.sh
```

候选包从当前快照重建时，使用 [打包差异](logs/package-identity.diff) 和 `bash qualify-candidate.sh`。其包元数据写入基线 SHA，实际本地制品还包含该打包差异。正式发行需使用包含变更的提交 SHA。临时原始打包和改名试验的失败记录保留在 [状态账本](logs/status.tsv)。[ADR](ADR-issue-197-P0.md) 记载支持边界及 G0 评审条件。
