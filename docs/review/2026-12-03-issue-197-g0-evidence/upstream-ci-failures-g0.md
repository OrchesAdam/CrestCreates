# G0-4 上游 CI 失败根因备忘（yuebo119/PalORM @ 6360a997）

核实时间：2026-12-03。对象：上游基线 `6360a997b1a8e760eb1684453b8e686c40138697` 上两类长期红。
结论：两处均为上游工作流/供应链缺陷，不是产品代码缺陷；未改门禁、未静默禁用，按「根因已核实」记录。

## 1. Nightly Test Lanes — CI Health Check job

- 证据：已逐一核实 5 个近期 schedule run（46911906888 / 46608670198 / 46329845903 / 46203473806 / 46093692404，
  2026-11-25 至 12-02 出现），每次唯一失败 job 均为 `CI Health Check`；其余 8 个 lane 全部 success。
  另有 2 个同类观察未逐一展开（46139005365 等 Mutation 类 run 正常）。
- 失败点（run 46911906888 日志）：
  `##[error]gh run list 失败（exit 4）：gh: To use GitHub CLI in a GitHub Actions workflow, set the GH_TOKEN environment variable.`
  → `Process completed with exit code 2`。
- 根因：`scripts/ci-health-check.cs` 通过 `gh run list` 查询近期 run（脚本第 60 行上下文），
  但 `nightly.yml` 的 `CI Health Check` job 只声明 `permissions: {contents: read, actions: read}`，
  未给该 step 注入 `GH_TOKEN`（日志 env 仅 `DOTNET_ROOT`）。gh 在 Actions 中强制要求 GH_TOKEN，
  故脚本确定性 exit 2。该 job 自引入起从未成功，属确定性工作流缺陷，不是 flake，也不是被监控 lane 的真实健康问题。
- 修复路径（上游侧，G0 范围外）：`nightly.yml` health-check step 增加
  `env: { GH_TOKEN: ${{ github.token }} }`（job 已有 actions:read 权限，token 语义足够）。

## 2. Performance Gate — SQLite Benchmark Gate job

- 证据：run 46248910736（2026-11-29，schedule）唯一 job `SQLite Benchmark Gate` 失败于 restore 阶段。
- 失败点：
  `error NU1109: Detected package downgrade: Microsoft.Bcl.AsyncInterfaces from 11.0.0 to centrally defined 10.0.14.`
  `PalORM.Benchmarks -> BenchmarkDotNet -> Microsoft.Bcl.AsyncInterfaces (>= 11.0.0)` vs `-> Microsoft.Bcl.AsyncInterfaces (>= 10.0.14)`。
- 根因：`perf-gate.yml` 在运行时 `git clone --depth 1 "$BDN_FORK_URL"`（默认 `https://github.com/dotnet/BenchmarkDotNet.git`，
  **未钉 commit/tag**）；上游 BDN main 已将该依赖推进到 `>= 11.0.0`，而本仓
  `Directory.Packages.props`（6360a997 第 120 行）仍钉 `Microsoft.Bcl.AsyncInterfaces 10.0.14`
  → 中央版本管理触发 NU1109，restore 必败。属「未钉上游引用 + 中央版本滞后」的供应链漂移；
  基线注释也记录过该门禁历史上多次因 restore 失败（perf-gate.yml 第 10 行注释）。
- 修复路径（上游侧，G0 范围外）：① 将 `BDN_FORK_URL` 钉到固定 commit/tag（或 Variables 覆盖）；② 或提升
  `Microsoft.Bcl.AsyncInterfaces` 中央版本到 `11.0.0`。二者择一即可恢复 restore；门禁逻辑本身未被执行到。
- 豁免依据（G0 冻结资格语境）：该门禁在 PR run 中为 skipped、仅 schedule 运行；失败发生在基准启动前的
  restore 解析阶段，未产生任何基准数据，不构成对 fork 候选提交（f3119749 = 6360a997 + 包身份补丁）的性能证据；
  与 #197 G0 的包资格、组合 Trim/Native、P1 探针证据无交集。

## 备注

- 两处失败均复现在 `main@6360a997`，fork 分支 `crest/freeze-7.1.0-crest.1`（f3119749）未改
  `.github/`、`scripts/`、`Directory.Packages.props` 中的相关行（补丁仅 Directory.Build.props/targets 与
  SourceGen targets 改名），故 fork 上同名工作流的红点语义与上游一致，不引入新红。
- 处置建议按 G0-4 记录为「根因核实」，不以禁用/跳过门禁的方式变绿；上游修复或 BDN 钉版另行跟进。
