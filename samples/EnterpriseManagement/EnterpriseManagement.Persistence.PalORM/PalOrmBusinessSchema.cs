using System.Runtime.CompilerServices;
using EnterpriseManagement.Domain.Entities;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Persistence.PalORM;

/// <summary>
/// #197 P5 I08 的示例侧落地——版本化业务 DDL 由显式脚本应用（幂等），
/// 启动期以 PalORM 映射逐聚合校验列集合；生产部署不随启动建表（ApplySchema 缺省关闭）。
/// 共享业务 schema 承载 MES 与 CRM 模块。
/// </summary>
public static class PalOrmBusinessSchema
{
    public static async Task ApplyAsync(
        string connectionString,
        string schema,
        string script,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(script);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var createSchema = connection.CreateCommand())
        {
            createSchema.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{schema.Replace("\"", "\"\"", StringComparison.Ordinal)}\";";
            await createSchema.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = script;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task ValidateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // 映射由本程序集的模块初始化器注册；显式触发，避免依赖解析时序。
        RuntimeHelpers.RunModuleConstructor(typeof(MesProductionOrderStore).Module.ModuleHandle);
        await using var session = await DataSession<PostgreSqlProvider>.CreateAsync(new DbOptions
        {
            ConnectionString = connectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(5),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0
        });
        await session.ValidateSchemaAsync<MesProductionOrder>(cancellationToken);
        await session.ValidateSchemaAsync<MesWorkOrder>(cancellationToken);
        await session.ValidateSchemaAsync<MesOperationReport>(cancellationToken);
        await session.ValidateSchemaAsync<CrmLead>(cancellationToken);
        await session.ValidateSchemaAsync<CrmOpportunity>(cancellationToken);
        await session.ValidateSchemaAsync<CrmQuote>(cancellationToken);
        await session.ValidateSchemaAsync<CrmContract>(cancellationToken);
        await session.ValidateSchemaAsync<OaAnnouncement>(cancellationToken);
        await session.ValidateSchemaAsync<OaLeaveRequest>(cancellationToken);
        await session.ValidateSchemaAsync<OaExpenseClaim>(cancellationToken);
    }
}
