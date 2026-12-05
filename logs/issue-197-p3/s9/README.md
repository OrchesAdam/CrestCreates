# Issue #197 P3 S9 串行回归证据

日期：2026-12-04
环境：linux-x64，SDK 11.0.100；长驻 `cc-s1-pg`（127.0.0.1:5497，test/test）+
`cc-s1-rabbitmq`（5672）+ 专属 `cc-197-pg`（38645，trust）；严格串行，一次一个套件。

## 全量回归

| 套件 | 结果 | 说明 | 日志 |
| --- | --- | --- | --- |
| `CrestCreates.IntegrationTests` | **164/164**（1m3s） | 166 条装配 − 2 条 `HealthConnectivityIntegrationTests`（本机缺其 Redis env，既有环境裁定排除）；含 P2 26 条 + P3 37 条（Suite A 19 + B 12 + C 3 + seam 探针 3） | `integration-full.log` |
| `CrestCreates.OrmProviders.Tests` | **509/509**（3s） | R4-G 基线 485 + P3 24（翻译器 19 + fragment 5） | `ormproviders-full.log` |
| `CrestCreates.DependencyBoundaries.Tests` | **323/323**（7m20s） | 含 PORM-I01 守卫演进（白名单增加两个纯契约层引用 + 更名） | `boundary-full.log` |

IntegrationTests 环境矩阵（全量运行必需）：

```bash
export CREST_ERP_TEST_PG_CONNECTION='Host=127.0.0.1;Port=5497;Database=crest_test;Username=test;Password=test'
export CREST_ERP_TEST_AMQP_CONNECTION='amqp://test:test@127.0.0.1:5672/'
export CREST_ERP_TEST_RABBIT_CONTAINER='cc-s1-rabbitmq'
export CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false'
~/.dotnet/dotnet test tests/Framework/Web/CrestCreates.IntegrationTests --no-build \
  --filter "FullyQualifiedName!~HealthConnectivityIntegrationTests"
```

DependencyBoundaries 需 `CREST_RUNTIME_PG_CONNECTION`（指向 `cc-s1-pg`）。

## 过程注记

- Boundary 首跑 322/323：唯一失败为旧版 PORM-I01 守卫（白名单未含 P3 新增的两个上下文抽象引用）。
  按 EF `Data.EFCore` 同口径核对后更新守卫（纯契约层放行 + 测试更名），重建 0 错误后全量重跑
  **323/323** 通过。首跑日志未保留（被重跑覆盖前的中间态，结论以本目录终跑为准）。
- IntegrationTests 首版全量 162/162 为创建审计修复**前**的中间程序集；S9 修复 + 补两条篡改负控后，
  在最终程序集上重跑 **164/164**（上述日志为终跑）。
- G3 三套件终跑见 `../g3/`（19/19 + 12/12 + 3/3）。
- P2 (#205 → master `ce10c692`) 与 #206 上下文裁剪合并进本分支后，全部套件在合并树上复跑，
  数字不变：IntegrationTests 164/164、OrmProviders 509/509、Boundary 323/323、G3 19/19 + 12/12 + 3/3
  （本目录日志已刷新为合并树终跑；memory.md 随 #206 删除，本 README 与 g3 README 为状态记录）。
