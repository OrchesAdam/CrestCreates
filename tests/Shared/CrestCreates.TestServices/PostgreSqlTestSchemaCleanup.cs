using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Npgsql;

namespace CrestCreates.TestServices;

/// <summary>
/// P6 Q5：测试 schema 生命周期卫生。夹具在创建 schema 前 <see cref="Register"/>，
/// 正常清理路径经 <see cref="TryDrop"/> 删除并注销；进程正常退出时兜底清理仍未注销的
/// schema（断言失败、Initialize 失败等异常路径）。SIGKILL / 进程崩溃等无法兜底的情形
/// 由 samples/AssetManagement/scripts/drop-orphaned-test-schemas.sh 手工回收。
/// </summary>
public static partial class PostgreSqlTestSchemaCleanup
{
    private static readonly ConcurrentDictionary<(string ConnectionString, string Schema), byte> Registered = new();
    private static readonly ConcurrentQueue<string> Failures = new();

    static PostgreSqlTestSchemaCleanup()
    {
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => DropRegistered();
    }

    /// <summary>当前仍登记（未在正常路径清理）的 schema 数。</summary>
    public static int RegisteredCount => Registered.Count;

    /// <summary>清理失败的诊断记录（schema + 异常摘要），供夹具断言与进程退出日志使用。</summary>
    public static IReadOnlyCollection<string> CleanupFailures => Failures.ToArray();

    public static void Register(string connectionString, string schema)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || !SafeSchema().IsMatch(schema))
        {
            return;
        }

        Registered[(connectionString, schema)] = 0;
    }

    /// <summary>注销并尽力删除 schema（幂等）。</summary>
    public static bool TryDrop(string connectionString, string schema)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || !SafeSchema().IsMatch(schema))
        {
            return false;
        }

        try
        {
            using var connection = new NpgsqlConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
            command.ExecuteNonQuery();
        }
        catch (NpgsqlException exception)
        {
            RecordFailure(schema, exception);
            return false;
        }
        catch (InvalidOperationException exception)
        {
            RecordFailure(schema, exception);
            return false;
        }

        // P6-N01：仅在 DROP 成功后注销；失败保留登记，进程退出兜底会再次尝试。
        Registered.TryRemove((connectionString, schema), out _);
        return true;
    }

    /// <summary>兜底清理全部仍登记 schema（进程退出钩子使用；也可在夹具收尾显式调用）。</summary>
    public static void DropRegistered()
    {
        foreach (var (connectionString, schema) in Registered.Keys)
        {
            TryDrop(connectionString, schema);
        }

        foreach (var failure in Failures)
        {
            Console.Error.WriteLine($"[test-schema-cleanup] {failure}");
        }
    }

    private static void RecordFailure(string schema, Exception exception)
        => Failures.Enqueue($"{schema}: {exception.GetType().Name}: {exception.Message}");

    [GeneratedRegex("^[A-Za-z0-9_]+$")]
    private static partial Regex SafeSchema();
}
