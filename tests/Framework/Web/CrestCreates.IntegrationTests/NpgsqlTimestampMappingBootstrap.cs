using System.Runtime.CompilerServices;
using CrestCreates.Data.EFCore.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// SqlSugarPostgresIntegrationTests 构造 SqlSugar PostgreSQL 客户端时，SqlSugar 会在
/// PostgreSQLProvider 构造函数里翻转进程级 Npgsql.EnableLegacyTimestampBehavior 开关；
/// 而 Npgsql EF provider 的 NpgsqlTypeMappingSource 在静态构造时只读取一次该开关。
/// 若 SqlSugar 夹具先于任何 EF 模型构建运行，本进程后续所有 EF 上下文都会映射到
/// timestamp（UTC 写入立即抛异常）。在程序集加载时先构建一次模型把映射钉在 timestamptz，
/// 使套件结果与并行测试的调度顺序无关。
/// </summary>
internal static class NpgsqlTimestampMappingBootstrap
{
    [ModuleInitializer]
    internal static void PinTimestampMapping()
    {
        var options = new DbContextOptionsBuilder<CrestCreatesDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=bootstrap;Username=bootstrap", o => o.SetPostgresVersion(16, 0))
            .Options;
        using var context = new CrestCreatesDbContext(options);
        _ = context.Model;
    }
}
