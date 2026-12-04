# Issue #197 P3 G3 证据记录：PalORM 有界仓储与查询面

日期：2026-12-04（S9 收尾终跑，含创建审计保全修复后的两条篡改负控）
环境：linux-x64，SDK 11.0.100，专属容器 `cc-197-pg`（PostgreSQL 16.16，127.0.0.1:38645，
`POSTGRES_HOST_AUTH_METHOD=trust`，用户 `postgres`，连接串 `Pooling=false`）；
串行执行（一次一个套件）；IntegrationTests 运行过滤 `FullyQualifiedName!~HealthConnectivityIntegrationTests`
（本机缺其 Redis env，属既有环境裁定，见 AGENTS.md 测试要求）。

## G3 三套件（真实 PG，终跑）

| 套件 | 结果 | 断言重点 | 日志 |
| --- | --- | --- | --- |
| `PalOrmRepositoryContractTests`（Suite A，19 例） | **19/19** | 读写差分：分页/`GetCount`/`Any`/聚合同谓词、戳轮换、软删可见性、缺失行异常类型差分（EF `InvalidOperationException` vs PalORM `CrestConcurrencyException`）、**两条创建审计篡改负控**（`Update_restores_persisted_creation_audit_when_submitted_values_are_forged` / `Soft_delete_restores_persisted_creation_audit_when_submitted_values_are_forged`，S9 发现并修复） | `suite-a-repository-contract.log` |
| `PalOrmTenantDataPermissionContractTests`（Suite B，12 例） | **12/12** | 租户隔离与 Self/Org/OrgAndSub scope 谓词矩阵、宿主上下文仅共享行（D6 有意严于 EF 的行为锁定） | `suite-b-tenant-data-permission.log` |
| `PalOrmWritePathScopeTests`（Suite C，3 例） | **3/3** | 写路径零越权负控：同租户越权按键写 0 行 + DB 零写入；预读后归属并发变更 → 条件写 0 行；重复软删 0 行 | `suite-c-write-path-scope.log` |

运行命令（串行，一次一个；Suite A 为例）：

```bash
export CREST_PALORM_TEST_PG_CONNECTION='Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false'
~/.dotnet/dotnet test tests/Framework/Web/CrestCreates.IntegrationTests --no-build \
  --filter "FullyQualifiedName~PalOrmRepositoryContractTests"
# Suite B / C 同形替换过滤名
```

## S2 RED 证据（保留）

`s2-write-guard-probe-red.log`：crest.2 基线缺口探针 **3/3 通过**——
`Gap_probe_plain_update_matches_by_primary_key_only` / `Gap_probe_plain_delete_matches_by_primary_key_only`
证明 fork 原始 `UpdateAsync`/`DeleteAsync` 仅按主键匹配（越权行可被直接更新/删除，无 guard 语义），
`Registry_probe_reads_seeded_row_through_generated_registration` 证明 SourceGen crest.3 生成注册可读种子行。
该缺口在 crest.3 write-guard seam 落地后由 Suite C 负控以「0 行 + DB 零写入」封死；
探针作为 seam 形状的历史证据保留，不随 guard 落地删除（它们断言的是 crest.2 公共 API 形状）。

## 单元层（无 DB，JIT；全量见 `../s9/`）

- OrmProviders `PalOrmExpressionTranslatorTests`（19）：支持子集逐形态（比较/`&&`/`||`/`!`/null 检查/
  `list.Contains`/`string.Equals`/实例 `Equals`）+ 不支持形态稳定消息 `NotSupportedException`
  （`StartsWith` 等任意方法调用确定性拒收）。
- OrmProviders `PalOrmSqlFragmentTests`（5）：fragment 拼装与参数顺序。

## 诚实边界

- P3 不新增 NativeAOT 声明（原生执行属 P5/G5）；投影查询按内存投影实现属 JIT-only 声明；
  翻译器闭包求值为 JIT-verified only（计划 §5，D5 退出路径已记）。
- 翻译器为**有界子集**，不是通用 LINQ provider；`Distinct` 与任意方法调用确定性 `NotSupportedException`。
- 明示差分（计划 §5.1）：缺失行异常类型（EF `InvalidOperationException` vs PalORM
  `CrestConcurrencyException`，均拒绝）；D6 有意严于 EF（宿主上下文按键写仅作用共享行、单实体软删
  轮换并发戳、范围软删不轮换）；范围写拒绝一切戳实体（`IAuditedEntity : IHasConcurrencyStamp`）。
- 创建审计保全为 adapter 侧预读还原（fork UPDATE 写全部非主键列）；预读不构成授权，归属仍由
  最终条件写 guard 原子判定；行不存在时保持 0 行 fail-closed。
- 仅 PostgreSQL 16 / linux-x64 已执行；不推导其他 Provider/RID。
