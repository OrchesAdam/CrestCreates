# Issue #197 P2 G2 证据记录：PalORM UoW Provider 契约 + 真实 PostgreSQL 故障证据

日期：2026-12-03
环境：linux-x64，SDK 11.0.100，专用容器 `cc-197-pg`（PostgreSQL 16.16 alpine，127.0.0.1:38645），
串行执行（一次一个套件）。

## G2 门禁定义（Issue #197 §4）

> G2: existing applicable UoW provider tests + real PostgreSQL failure evidence; depends G1.

## 套件与结果

| 套件 | 用例数 | 结果 | 证据 |
| --- | --- | --- | --- |
| `CrestCreates.OrmProviders.Tests`（`FullyQualifiedName~PalOrm`，无 DB） | 15 | 15/15 通过 | `logs/issue-197-p2/green/ormproviders-green.log` |
| `CrestCreates.IntegrationTests.PalOrmUnitOfWorkPostgresTests`（真实 PG 16） | 13 | 13/13 通过 | `logs/issue-197-p2/green/pg-green.log` |

RED 先行证据（夹具先行阶段，实现尚为 NotImplementedException）：
`logs/issue-197-p2/red/ormproviders-red.log`（11 failed / 3 passed）、
`logs/issue-197-p2/red/pg-red.log`（9 failed）。

## 真实 PostgreSQL 故障/边界场景矩阵（G2 核心）

`PalOrmUnitOfWorkPostgresTests` 使用真实 Npgsql 连接（`Pooling=false`，`Application Name=crest-palorm-uow-probe`），
每测试独立 schema `paluow_{Guid}`，表 `palorm_uow_probe`。

| 场景 | 测试 | 断言要点 | Invariant |
| --- | --- | --- | --- |
| 提交持久 | `Commit_persists_writes_and_reports_committed` | State=Completed, TransactionOutcome=Committed, 行可见 | PORM-I02 |
| 回滚丢弃 | `Rollback_discards_writes_and_reports_rolled_back` | RolledBack, 零行 | PORM-I02 |
| 隔离级别实测 | `Declared_isolation_levels_reach_the_actual_transaction`（×3） | `SHOW transaction_isolation` 实测 ReadCommitted/RepeatableRead/Serializable | 能力声明真实可达 |
| Join 参与完成 | `Join_participant_completes_inside_the_owner_transaction` | join 完成时 owner.TransactionOutcome=NotStarted（未提前结算） | 唯一执行内核 |
| Join 回滚标记 | `Join_rollback_marks_the_owner_rollback_only_and_discards_all_writes` | `UnitOfWorkRollbackOnlyException`，全部写入丢弃 | rollback-only 语义 |
| 取消 | `Begin_with_cancelled_token_fails_without_leaving_a_managed_session` | OCE，ManagedResourceContext 为 null | PORM-I03（无半开会话） |
| 连接回收 | `Managed_session_connections_are_released_after_commit_and_rollback` | pg_stat_activity 中会话连接 1→0（commit/rollback 各一次） | PORM-I03 |
| 业务 SQL 失败 | `Failed_statement_inside_the_transaction_rolls_back_with_the_scope` | `Npgsql.PostgresException`，SqlState=23505，作用域回滚 | 失败结算是回滚不冒充成功 |
| 后端终止 + 未提交 Dispose | `Uncommitted_dispose_after_backend_termination_reports_unknown_not_rolled_back` | `UnitOfWorkCleanupException`（phases: abandon），State=Failed，TransactionOutcome=Unknown，RollbackTerminationFailure is `UnitOfWorkAbandonFailureException` | PORM-I04（Unknown ≠ 已知回滚） |
| 后端终止 + Commit | `Commit_after_backend_termination_reports_unknown_instead_of_committed_or_rolled_back` | `pg_terminate_backend` 杀会话后 Complete 抛，Unknown+Failed | PORM-I04（Unknown ≠ 成功/已知回滚） |
| 未完成 Dispose | `Uncompleted_dispose_terminates_the_transaction_and_reports_rolled_back` | 自动终止事务，RolledBack | 释放即终结 |

故障注入方式：

- 连接级：`pg_terminate_backend(pid)` 终止受管会话后端（真实网络级故障）。
- 连接建立失败：行为套件用 `127.0.0.1:1` 拒绝连接（无 DB 用例）。
- SQL 级：主键唯一冲突（23505）。
- 取消：已取消的 CancellationToken。

## 重要契约事实（PalORM 冻结包 7.1.0-crest.1 实测）

1. 原生 SQL 命令失败**透传驱动异常**（如 `Npgsql.PostgresException`），不翻译为
   `PalORM.UniqueConstraintViolationException`；adapter 不做异常翻译。
2. PalORM 连接池默认回池；连接计数度量必须 `Pooling=false`（连接串经 PalORM rewrite 保留该开关）。
3. 会话级重连不支持（LIFE-002），故障后连接不再可用——与 PORM-I03「不静默重连」一致。

## 诚实边界

- **提交确认后清理失败**路径（`UnitOfWorkCommitCleanupFailureException`）无法用真实 PG 制造
  （无注入点），仅经代码审查与 EF 蓝本逐行对齐，未执行证据。
- **lease provider/borrower 未实现**：P2 内无验收夹具消费者（CAP 组合属单独探测），
  `IUnitOfWorkManagedResource` 四属性已实现并被测试覆盖，lease 签发/借用核对留 P3/P5。
- `RequiresNew` 不支持（`supportsRequiresNew: false`，FreeSql/SqlSugar 先例），
  注册套件断言在 BeginScope 期确定性拒绝。
- 仅 PostgreSQL 16 / linux-x64 / JIT 宿主；不推导其他 Provider、RID 或 NativeAOT 状态。
- 未探测 CAP/runtime transaction composition（Issue 要求单独探测后再声明）。
