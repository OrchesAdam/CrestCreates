# PalORM 冻结包本地 feed（Issue #197）

本目录存放 `CrestCreates.PalORM.*` 冻结 NuGet 包的受控本地 feed，由仓库根 `NuGet.Config`
以 source mapping 独占解析（`CrestCreates.PalORM.*` 只允许来自本 feed）。

## 7.9.0-crest.7 回归候选（2026-12-25）

来源：fork `OrchesAdam/PalORM` @ `8b1b87ef005b877d77851075ea1b5f9b7ce194fd`（上游 v7.9.0 @ `4018a04c` + Crest fork v7.6.0-crest.6 合并）。此分支待完整 CI 资格确认，不覆盖下方既有冻结证据。

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.9.0-crest.7 | `58203d89c1a12ae9f1ed01297ef0176026f2be12e8f7d3c3105eb96a16390e97` |
| `CrestCreates.PalORM.PostgreSql` | 7.9.0-crest.7 | `db52a51d6bfae377b58da0d31d39c03f3480fe4d07a615083b20551f730a47ca` |
| `CrestCreates.PalORM.SourceGen` | 7.9.0-crest.7 | `cdda497c415c7e45e7b1dd4febbd0e6391a262e59188b352059524a8f9130bcc` |

- 上游 7.8 移除结果缓存和熔断器；Crest 原有熔断器配置均为 0，仅移除无效配置。
- 外部映射诊断改号 PALORM065 → PALORM090（065 被上游新诊断占用）；协议仍为 schemaVersion=1。
- 保留受管会话、条件写守卫与静态工厂物化，包的 buildTransitive/程序集身份不变。
- Release 包在上述合并提交上以 .NET 10 SDK 构建，未绕过包验证；完整 CI 仍待验证。

## 7.6.0-crest.6 冻结包身份（保留）

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.6.0-crest.6 | `329f7ef2a689a1de1939e3082d2109783559e6486268302a512f4def387afa7f` |
| `CrestCreates.PalORM.PostgreSql` | 7.6.0-crest.6 | `0d6de27a181a99a72fa136769ad98bbebb4de5b6103a38011b8f31912e9f440f` |
| `CrestCreates.PalORM.SourceGen` | 7.6.0-crest.6 | `b22d6e4c264ad269aa4f2cccbaf410a030208fc2df6640c583cd3b39e79df554` |

crest.6 来源：fork `OrchesAdam/PalORM` 提交 `8c54d742`（main：上游 `yuebo119/PalORM`
v7.6.0 合并提交 `a97b7b98` + ApiCompat 抑制对齐 `8c54d742`，已推送 origin）。相对 crest.4：

- 上游基线 7.1.0 → 7.6.0：net10.0 单目标、Roslyn 5.9、TUnit 1.90；7.4 的公共 API 改名
  （`Include`→`JoinRelated`、`ExecuteNonQueryAsync`→`ExecuteUpdateAsync`、
  `BulkUpdateBatchAsync`→`BulkUpdateSetBasedAsync`）随基线生效；7.5/7.6 新增迁移锁
  （`EnableMigrationLock`/`MigrationLockTimeout`）、编译计划清册与兜底释放、批量显式批宽；
- 外部映射诊断改号 `PALORM060` → `PALORM065`（060 被上游 Select 预览占用，064 由上游
  SQL 参数对账占用）；协议本身不变（`schemaVersion=1`，重复/未知字段 fail-closed）；
- fork 契约不变：RMC 约束放宽（`IDbProvider.BulkInsertAsync<T>` 无 `new()`，CP0021 抑制
  已对齐 7.6.0 基线 TFM）、受管会话（`AttachManaged`/`ManagedSessionLease`）、调用方写守卫
  （`UpdateAsync`/`DeleteAsync` + `FormattableString`）；
- 包依赖：Core → `Microsoft.Extensions.Logging.Abstractions 11.0.1`；PostgreSql → `Npgsql 11.0.0`。

注意：包哈希随 nuspec `repository commit` 变化，重建须 checkout 上述提交后打包：
`Directory.Build.props` 已载明 `7.6.0-crest.6`，打包命令不需要 `-p:Version` 覆盖：

```bash
dotnet pack src/PalORM.Core -c Release -o <out>
dotnet pack src/PalORM.PostgreSql -c Release -o <out>
dotnet pack src/PalORM.SourceGen -c Release -o <out>
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```

### crest.4（P4a 正式化，保留）

crest.4 来源：fork `OrchesAdam/PalORM` 提交 `9b34c4bb40afa8b82d087d63891fff4efc4c07af`
（`crest/p4a-formal`，基线 `02249f09` = P4a S-A0.1 收尾提交；F01–F06 依次为
`903e48c3` / `5a936949` / `9b34c4bb`）。相对 crest.3 的正式化变更：

- 外部映射协议严格化（`*.palorm-mapping.json`：整数 `schemaVersion=1`，重复 key/未知字段/
  非法语法/重复列名 → PALORM060 fail-closed）与静态工厂参数精确绑定；
- RMC 源码兼容面：`IDbProvider.BulkInsertAsync<T>` 移除 `new()` 约束（CP0021 有意变更，
  已登记 `CompatibilitySuppressions.xml`；二进制消费方须整体重编译）；
- 版本元数据链对齐：`Directory.Build.props Version` = 生成物 `GeneratedCode` 版本 = 包版本；
- 增量生成/增量构建证据与 100/500/1000 规模基线（非运行时行为变更）。

注意：包哈希随 nuspec `repository commit` 变化，重建须 checkout 上述提交后打包；
`Directory.Build.props` 已载明 `7.1.0-crest.4`，打包命令不再需要 `-p:Version` 覆盖：

```bash
dotnet pack src/PalORM.Core -c Release -o <out>
dotnet pack src/PalORM.PostgreSql -c Release -o <out>
dotnet pack src/PalORM.SourceGen -c Release -o <out>
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```

### crest.3（P3 写守卫 seam，保留）

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.1.0-crest.3 | `12cd8afd95978d865c523c1133fb3e6a0f12396de31d22e707dec252c79776a7` |
| `CrestCreates.PalORM.PostgreSql` | 7.1.0-crest.3 | `2b8c8866d0046787fd34fc6f489aed9fc8d243effb8f5baaa1e360599eb8defa` |
| `CrestCreates.PalORM.SourceGen` | 7.1.0-crest.3 | `cf8feb53318b81e9ac609d14de5086ab36a7123548808b8d1cade60ac833697e` |

crest.3 来源：fork `OrchesAdam/PalORM` 提交 `c72491ea`（`crest/p3-write-guard`，
基线 `b711b198` = crest.2 来源；新增 write-guard seam：
`UpdateAsync<T>(T, FormattableString, CancellationToken)` /
`DeleteAsync<T>(object, FormattableString, CancellationToken)`——guard 以
`AND (<formatted>)` 追加 WHERE 尾部、参数按 baseIndex 偏移绑定、存在 guard 时跳过命令复用槽、
0 行返回由调用方解释 fail-closed；空 guard 入口拒绝）。
打包命令（在 fork clone 内、该提交上）：

```bash
dotnet pack src/PalORM.Core -c Release -o <out> -p:Version=7.1.0-crest.3
dotnet pack src/PalORM.PostgreSql -c Release -o <out> -p:Version=7.1.0-crest.3
dotnet pack src/PalORM.SourceGen -c Release -o <out> -p:Version=7.1.0-crest.3
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```

### crest.2（P2/P3 前置基线，保留）

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.1.0-crest.2 | `3ee99b47d8bf2413f948ce61f88c9553c432118b4d74256eaa1b7d41e91e34fb` |
| `CrestCreates.PalORM.PostgreSql` | 7.1.0-crest.2 | `16f78d1d2f586116b2bf85979cf19af2cfea322914344a463cfc5a68e0e4dd37` |
| `CrestCreates.PalORM.SourceGen` | 7.1.0-crest.2 | `a569e3767a9f488f719bc6a51eb8148a84cfeff118f4771d8ebd0aa18d997413` |

crest.2 来源：fork `OrchesAdam/PalORM` 提交 `b711b19801600658fdcd3d71041e3b2409467c9e`
（`crest/p1-managed-session`，含 P1 受管会话 seam：`DataSession.AttachManaged` /
`ManagedSessionLease` / 禁降级守卫；上游基线 `6360a997` + 冻结包身份 `f3119749`）。
打包命令（在 fork clone 内、该提交上）：

```bash
dotnet pack src/PalORM.Core -c Release -o <out> -p:Version=7.1.0-crest.2
dotnet pack src/PalORM.PostgreSql -c Release -o <out> -p:Version=7.1.0-crest.2
dotnet pack src/PalORM.SourceGen -c Release -o <out> -p:Version=7.1.0-crest.2
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```

`SourceGen` 与 Core/PostgreSql 同源同提交（P3 起消费：编译期实体注册 `ModuleInitializer`
片段，analyzer 形态，`analyzers/dotnet/cs` + `buildTransitive` 内容）。

程序集名保持 `PalORM.*`；包 ID 由 fork `Directory.Build.targets` 固定为 `CrestCreates.*`。

### crest.1（G0 冻结证据，保留）

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.1.0-crest.1 | `ef6df8f90219560a7f9b04169f4259644fe53666d37ba014dd3eeabe06ee402f` |
| `CrestCreates.PalORM.PostgreSql` | 7.1.0-crest.1 | `63e15bd6f2901c35345937f525ce2c4fa589ea372ef7cd4ac602e654f82d5b1a` |

来源：fork 冻结提交 `f311974924febc56ca31df6a29b11dfe6b6ab76b`（tag `crest/7.1.0-crest.1`，
上游基线 `6360a997`）。哈希与 G0 冻结记录
（`docs/review/2026-12-03-issue-197-g0-evidence/freeze-metadata.txt`，PR #203）逐字节一致。
crest.1 无受管会话 seam，仅供 G0/G1 证据重放，不得作为 P2 消费版本。

## 使用规则

- 禁止把 `PalORM.*`（上游包 ID）与 `CrestCreates.PalORM.*`（fork 包 ID）混入同一宿主（ADR §5）。
- 升级本 feed（新增包/升级版本）必须同步更新本表、`Directory.Packages.props` 与消费方 lock 文件，
  并附 fork 侧新提交/包哈希证据。
- 本目录只放包文件；不在此放源代码或构建产物。

## 重建方式

在本机 fork clone 内按 G0 证据脚本从冻结提交打包：

```bash
git -C <fork-clone> checkout f3119749
dotnet pack src/PalORM.Core -c Release -o <out>
dotnet pack src/PalORM.PostgreSql -c Release -o <out>
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```
