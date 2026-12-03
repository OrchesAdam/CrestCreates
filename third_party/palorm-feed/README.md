# PalORM 冻结包本地 feed（Issue #197）

本目录存放 `CrestCreates.PalORM.*` 冻结 NuGet 包的受控本地 feed，由仓库根 `NuGet.Config`
以 source mapping 独占解析（`CrestCreates.PalORM.*` 只允许来自本 feed）。

## 当前包身份

| 包 | 版本 | SHA256 |
| --- | --- | --- |
| `CrestCreates.PalORM.Core` | 7.1.0-crest.2 | `3ee99b47d8bf2413f948ce61f88c9553c432118b4d74256eaa1b7d41e91e34fb` |
| `CrestCreates.PalORM.PostgreSql` | 7.1.0-crest.2 | `16f78d1d2f586116b2bf85979cf19af2cfea322914344a463cfc5a68e0e4dd37` |

crest.2 来源：fork `OrchesAdam/PalORM` 提交 `b711b19801600658fdcd3d71041e3b2409467c9e`
（`crest/p1-managed-session`，含 P1 受管会话 seam：`DataSession.AttachManaged` /
`ManagedSessionLease` / 禁降级守卫；上游基线 `6360a997` + 冻结包身份 `f3119749`）。
打包命令（在 fork clone 内、该提交上）：

```bash
dotnet pack src/PalORM.Core -c Release -o <out> -p:Version=7.1.0-crest.2
dotnet pack src/PalORM.PostgreSql -c Release -o <out> -p:Version=7.1.0-crest.2
sha256sum <out>/CrestCreates.PalORM.*.nupkg   # 必须与上表一致
```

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
