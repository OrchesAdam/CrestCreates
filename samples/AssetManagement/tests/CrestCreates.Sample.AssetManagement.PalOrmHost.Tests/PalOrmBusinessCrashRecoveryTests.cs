using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// P5 S5（进程级）：spawn 真实 AssetManagement 宿主（palorm 模式）→ seam 阻塞 → kill 进程树 →
/// 重启断言。A 类：提交确认前崩溃 → 业务/outbox 零残留；B 类：提交确认后崩溃（未通知/未投递）
/// → 重启后 outbox 重放一次、业务行一行、消费效果无重复（丢失确认后的重复投递仍单效果）。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmBusinessCrashRecoveryTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string ContractId = AssetRecordChangedEvent.ContractId;
    private const string TenantHeader = "X-Asset-Tenant";
    private const string UserHeader = "X-Asset-User";
    private const string RolesHeader = "X-Asset-Roles";
    private const string SeamHeader = "X-P5-Crash-Seam";

    private readonly AssetPalOrmHostFactory _factory = new();
    private readonly string _sqlitePath = Path.Combine(Path.GetTempPath(), $"crest-p5-crash-{Guid.NewGuid():N}.db");
    private readonly string _markerPath = Path.Combine(Path.GetTempPath(), $"crest-p5-crash-marker-{Guid.NewGuid():N}");

    public async Task InitializeAsync() => await _factory.PrepareBusinessSchemaAsync();

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _factory.DropSchemasAsync();
        File.Delete(_markerPath);
        File.Delete(_sqlitePath);
    }

    [Fact]
    public async Task A_crash_before_commit_leaves_no_business_or_outbox_residue()
    {
        var code = $"P5-CRASH-A-{Guid.NewGuid():N}";
        await using (var host = await CrashHost.StartAsync(_factory, _sqlitePath, _markerPath, pauseOutbox: true))
        {
            var request = host.SendRecordChangeAsync(code, AssetRecordChangeSeam.BeforeCommit);
            await WaitForMarkerAsync(AssetRecordChangeSeam.BeforeCommit);
            host.Kill();
            await AssertRequestAbortedAsync(request);
        }

        BusinessScalar("select count(*) from asset_catalog_entries where code = @code", ("code", code))
            .Should().Be(0, "the business row was never committed");
        RuntimeScalar(
            "select count(*) from runtime_outbox_messages where contract_id = @contract and tenant_id = @tenant",
            ("contract", ContractId), ("tenant", TenantA))
            .Should().Be(0, "the outbox row must roll back with the aborted transaction");
    }

    [Fact]
    public async Task A_crash_after_commit_replays_the_durable_fact_exactly_once_after_restart()
    {
        var code = $"P5-CRASH-B-{Guid.NewGuid():N}";
        await using (var host = await CrashHost.StartAsync(_factory, _sqlitePath, _markerPath, pauseOutbox: true))
        {
            var request = host.SendRecordChangeAsync(code, AssetRecordChangeSeam.AfterCommit);
            await WaitForMarkerAsync(AssetRecordChangeSeam.AfterCommit);
            host.Kill();
            await AssertRequestAbortedAsync(request);
        }

        BusinessScalar("select count(*) from asset_catalog_entries where code = @code", ("code", code))
            .Should().Be(1, "the business row must survive the post-commit crash");
        var messageId = RuntimeString(
            "select message_id from runtime_outbox_messages where contract_id = @contract and tenant_id = @tenant",
            ("contract", ContractId), ("tenant", TenantA));
        messageId.Should().NotBeNull("the outbox row must be durable before the crash");
        RuntimeScalar(
            "select status from runtime_outbox_messages where message_id = @id", ("id", messageId))
            .Should().Be(0, "the paused outbox worker must not have delivered the fact before the kill");

        await using (var restarted = await CrashHost.StartAsync(_factory, _sqlitePath, _markerPath, pauseOutbox: false))
        {
            (await WaitForOutboxDeliveredAsync(messageId!, minimumAttempts: 1)).Should().BeTrue(
                "the restarted host must replay the committed durable fact exactly by claim");
            EffectCount(messageId!).Should().Be(1, "the consumer effect must apply once");
            ResetOutboxToPending(messageId!);
            (await WaitForOutboxDeliveredAsync(messageId!, minimumAttempts: 2)).Should().BeTrue(
                "the simulated lost ack must make the same fact eligible again");
            EffectCount(messageId!).Should().Be(1, "redelivery must not duplicate the consumer effect");
        }

        BusinessScalar("select count(*) from asset_catalog_entries where code = @code", ("code", code))
            .Should().Be(1);
    }

    private async Task WaitForMarkerAsync(string point)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (File.Exists(_markerPath) && File.ReadAllText(_markerPath) == point)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"The crash seam '{point}' did not signal within the budget.");
    }

    private static async Task AssertRequestAbortedAsync(Task<HttpResponseMessage> request)
    {
        try
        {
            using var response = await request.WaitAsync(TimeSpan.FromSeconds(30));
            response.IsSuccessStatusCode.Should().BeFalse(
                "the process was killed while the request was blocked in the seam");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException)
        {
            // The killed process aborts the blocked request; that is the expected crash signal.
        }
    }

    private async Task<bool> WaitForOutboxDeliveredAsync(string messageId, int minimumAttempts)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (RuntimeScalar(
                    "select count(*) from runtime_outbox_messages " +
                    "where message_id = @id and status = 2 and attempt_count >= @attempts",
                    ("id", messageId), ("attempts", minimumAttempts)) == 1)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private void ResetOutboxToPending(string messageId)
        => RuntimeExecute(
            "update runtime_outbox_messages set status = 0, lease_owner_id = null, lease_expires_at = null, " +
            "delivered_at = null, dead_lettered_at = null, terminal_lease_owner_id = null, " +
            "terminal_fencing_token = null, terminal_failure_code = null, last_failure_code = null, " +
            "last_failure_at = null, available_at = clock_timestamp() where message_id = @id",
            ("id", messageId));

    private long EffectCount(string messageId)
        => BusinessScalar(
            "select count(*) from asset_record_change_effects where message_id = @id", ("id", messageId));

    private long BusinessScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(_factory.BusinessConnectionString, sql, parameters);

    private long RuntimeScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(RuntimeConnectionString(), sql, parameters);

    private string? RuntimeString(string sql, params (string Name, object? Value)[] parameters)
        => Execute(RuntimeConnectionString(), sql, parameters, scalar: true) as string;

    private void RuntimeExecute(string sql, params (string Name, object? Value)[] parameters)
        => Execute(RuntimeConnectionString(), sql, parameters);

    private string RuntimeConnectionString()
        => new NpgsqlConnectionStringBuilder(_factory.BusinessConnectionString)
        {
            SearchPath = _factory.RuntimeSchema
        }.ConnectionString;

    private static long Scalar(string connectionString, string sql, params (string Name, object? Value)[] parameters)
        => Convert.ToInt64(Execute(connectionString, sql, parameters, scalar: true));

    private static object? Execute(
        string connectionString, string sql, (string Name, object? Value)[] parameters, bool scalar = false)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return scalar ? command.ExecuteScalar() : command.ExecuteNonQuery();
    }

    private sealed class CrashHost : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly HttpClient _client;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;

        private CrashHost(Process process, HttpClient client, Task<string> stdout, Task<string> stderr)
        {
            _process = process;
            _client = client;
            _stdout = stdout;
            _stderr = stderr;
        }

        public static async Task<CrashHost> StartAsync(
            AssetPalOrmHostFactory factory, string sqlitePath, string markerPath, bool pauseOutbox)
        {
            var hostDll = ResolveHostDll();
            var port = FreePort();
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"\"{hostDll}\" --urls http://127.0.0.1:{port}",
                WorkingDirectory = Path.GetDirectoryName(hostDll)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.Environment["AssetManagement__RuntimeConnectionString"] = factory.ServerConnectionString;
            startInfo.Environment["AssetManagement__RuntimeSchema"] = factory.RuntimeSchema;
            startInfo.Environment["AssetManagement__PalOrmConnectionString"] = factory.ServerConnectionString;
            startInfo.Environment["AssetManagement__PalOrmSchema"] = factory.BusinessSchema;
            startInfo.Environment["AssetManagement__GoldenScenarioProfile"] = "palorm";
            startInfo.Environment["AssetManagement__DatabasePath"] = sqlitePath;
            startInfo.Environment["ASSET_MANAGEMENT_P5_TEST_HOST"] = "1";
            startInfo.Environment["ASSET_MANAGEMENT_P5_CRASH_SEAMS"] = "1";
            startInfo.Environment["ASSET_MANAGEMENT_P5_CRASH_MARKER"] = markerPath;
            if (pauseOutbox)
            {
                startInfo.Environment["ASSET_MANAGEMENT_P5_OUTBOX_PAUSED"] = "1";
            }

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("The crash host process could not be started.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"The crash host exited during startup (code {process.ExitCode}). " +
                        $"Stderr: {await SafeReadAsync(stderr)} Stdout: {await SafeReadAsync(stdout)}");
                }

                try
                {
                    using var response = await client.GetAsync("/api/p5/health");
                    if (response.IsSuccessStatusCode)
                    {
                        return new CrashHost(process, client, stdout, stderr);
                    }
                }
                catch (HttpRequestException)
                {
                    // Kestrel is not listening yet.
                }

                await Task.Delay(100);
            }

            process.Kill(entireProcessTree: true);
            throw new TimeoutException(
                $"The crash host did not become ready. Stderr: {await SafeReadAsync(stderr)}");
        }

        public Task<HttpResponseMessage> SendRecordChangeAsync(string code, string? seam)
        {
            var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/p5/asset-record-change?code={Uri.EscapeDataString(code)}&name={Uri.EscapeDataString("p5 " + code)}");
            request.Headers.Add(TenantHeader, TenantA);
            request.Headers.Add(UserHeader, "p5-crash-user");
            request.Headers.Add(RolesHeader, "asset-manager");
            if (seam is not null)
            {
                request.Headers.Add(SeamHeader, seam);
            }

            return _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        }

        public void Kill()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }

            _process.WaitForExit();
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }

                await _process.WaitForExitAsync();
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }

            _client.Dispose();
            _process.Dispose();
        }

        private static async Task<string> SafeReadAsync(Task<string> read)
        {
            try
            {
                return await read.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                return "<unreadable>";
            }
        }

        private static string ResolveHostDll()
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null && !File.Exists(Path.Combine(current.FullName, "CrestCreates.slnx")))
            {
                current = current.Parent;
            }

            var root = current?.FullName
                ?? throw new InvalidOperationException("Repository root (CrestCreates.slnx) was not found.");
            var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name
                ?? throw new InvalidOperationException("Build configuration directory was not found.");
            return Path.Combine(
                root,
                "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/bin",
                configuration,
                "net11.0",
                "CrestCreates.Sample.AssetManagement.Host.dll");
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }
}
