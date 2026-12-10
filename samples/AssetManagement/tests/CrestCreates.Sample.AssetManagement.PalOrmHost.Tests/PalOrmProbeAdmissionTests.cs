using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// G5-R1-02 验收：P5 写入探针与崩溃 seam 的显式测试宿主准入。
/// 普通 palorm 宿主（含经配置激活）不注册写入探针；测试宿主中 seam 参数在任何业务副作用
/// 之前完成准入——禁用 seam（含 after-commit）与未知切点均零残留拒绝。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmProbeAdmissionTests
{
    private const string TenantA = "tenant-a";
    private const string ContractId = AssetRecordChangedEvent.ContractId;
    private const string TenantHeader = "X-Asset-Tenant";
    private const string UserHeader = "X-Asset-User";
    private const string RolesHeader = "X-Asset-Roles";
    private const string SeamHeader = "X-P5-Crash-Seam";

    [Fact]
    public async Task Normal_palorm_host_does_not_expose_test_write_probe()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(TenantHeader, TenantA);
            client.DefaultRequestHeaders.Add(UserHeader, "p5-probe-user");
            client.DefaultRequestHeaders.Add(RolesHeader, "asset-manager");
            var code = $"P5-PROBE-HIDDEN-{Guid.NewGuid():N}";

            using var response = await client.PostAsync(
                $"/api/p5/asset-record-change?code={Uri.EscapeDataString(code)}&name=hidden", content: null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "the write probe must only be registered in the explicit test-host mode");
            BusinessCount(factory, code).Should().Be(0);
            OutboxCount(factory).Should().Be(0);
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Unauthorized_probe_request_cannot_write()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        var sqlitePath = TempSqlitePath();
        try
        {
            await using var host = await ProbeHost.StartAsync(factory, sqlitePath);
            var code = $"P5-PROBE-UNAUTH-{Guid.NewGuid():N}";

            using var response = await host.PostRecordAsync(code, seam: null, includeIdentity: false);

            response.IsSuccessStatusCode.Should().BeFalse(
                "a request without the execution identity must never reach a business write");
            BusinessCount(factory, code).Should().Be(0);
            OutboxCount(factory).Should().Be(0);
        }
        finally
        {
            File.Delete(sqlitePath);
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Disabled_before_commit_seam_leaves_zero_residue()
    {
        await AssertDisabledSeamLeavesZeroResidueAsync(AssetRecordChangeSeam.BeforeCommit);
    }

    [Fact]
    public async Task Disabled_after_commit_seam_leaves_zero_residue()
    {
        // 修复前该请求在业务行与 outbox 行提交之后才被拒绝（假失败 + 已提交副作用）。
        await AssertDisabledSeamLeavesZeroResidueAsync(AssetRecordChangeSeam.AfterCommit);
    }

    [Fact]
    public async Task Unknown_seam_value_is_rejected_before_business_write()
    {
        await AssertDisabledSeamLeavesZeroResidueAsync("during-write");
    }

    [Fact]
    public async Task Missing_marker_admission_is_rejected_before_business_write()
    {
        // G5-R2-N02：seam 模式已启用但缺就绪标记 env——请求在任何业务写入前拒绝。
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        var sqlitePath = TempSqlitePath();
        try
        {
            await using var host = await ProbeHost.StartAsync(factory, sqlitePath, crashSeamsEnabled: true);
            var code = $"P5-PROBE-MARKER-{Guid.NewGuid():N}";

            using var response = await host.PostRecordAsync(code, AssetRecordChangeSeam.BeforeCommit, includeIdentity: true);

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError,
                "a seam request without the readiness marker must fail closed");
            BusinessCount(factory, code).Should().Be(0);
            OutboxCount(factory).Should().Be(0);
        }
        finally
        {
            File.Delete(sqlitePath);
            await factory.DropSchemasAsync();
        }
    }

    private static async Task AssertDisabledSeamLeavesZeroResidueAsync(string seam)
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        var sqlitePath = TempSqlitePath();
        try
        {
            // Test-host mode ON, crash-seam mode OFF: every non-empty seam request must be
            // rejected deterministically before the recorder opens its unit-of-work window.
            await using var host = await ProbeHost.StartAsync(factory, sqlitePath);
            var code = $"P5-PROBE-SEAM-{Guid.NewGuid():N}";

            using var response = await host.PostRecordAsync(code, seam, includeIdentity: true);

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError,
                "the seam admission must reject the request before any business write");
            BusinessCount(factory, code).Should().Be(0,
                "no business row may be written when the seam request is refused");
            OutboxCount(factory).Should().Be(0,
                "no outbox row may be written when the seam request is refused");
        }
        finally
        {
            File.Delete(sqlitePath);
            await factory.DropSchemasAsync();
        }
    }

    private static string TempSqlitePath()
        => Path.Combine(Path.GetTempPath(), $"crest-p5-probe-{Guid.NewGuid():N}.db");

    private static long BusinessCount(AssetPalOrmHostFactory factory, string code)
        => Scalar(factory.BusinessConnectionString,
            "select count(*) from asset_catalog_entries where code = @code", ("code", code));

    private static long OutboxCount(AssetPalOrmHostFactory factory)
        => Scalar(new NpgsqlConnectionStringBuilder(factory.BusinessConnectionString)
        {
            SearchPath = factory.RuntimeSchema
        }.ConnectionString,
            "select count(*) from runtime_outbox_messages where contract_id = @contract",
            ("contract", ContractId));

    private static long Scalar(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToInt64(command.ExecuteScalar());
    }

    private sealed class ProbeHost : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly HttpClient _client;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;

        private ProbeHost(Process process, HttpClient client, Task<string> stdout, Task<string> stderr)
        {
            _process = process;
            _client = client;
            _stdout = stdout;
            _stderr = stderr;
        }

        public static async Task<ProbeHost> StartAsync(
            AssetPalOrmHostFactory factory, string sqlitePath, bool crashSeamsEnabled = false)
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
            if (crashSeamsEnabled)
            {
                // Seam mode ON without ASSET_MANAGEMENT_P5_CRASH_MARKER: admission must still
                // refuse the request before any business write.
                startInfo.Environment["ASSET_MANAGEMENT_P5_CRASH_SEAMS"] = "1";
            }
            // By default crash-seam mode stays OFF: the admission gate must refuse seam requests
            // before any business write instead of failing after a commit.

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("The P5 probe host process could not be started.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"The P5 probe host exited during startup (code {process.ExitCode}). " +
                        $"Stderr: {await SafeReadAsync(stderr)} Stdout: {await SafeReadAsync(stdout)}");
                }

                try
                {
                    using var response = await client.GetAsync("/api/p5/health");
                    if (response.IsSuccessStatusCode)
                    {
                        return new ProbeHost(process, client, stdout, stderr);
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
                $"The P5 probe host did not become ready. Stderr: {await SafeReadAsync(stderr)}");
        }

        public Task<HttpResponseMessage> PostRecordAsync(string code, string? seam, bool includeIdentity)
        {
            var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/p5/asset-record-change?code={Uri.EscapeDataString(code)}&name={Uri.EscapeDataString("p5 " + code)}");
            if (includeIdentity)
            {
                request.Headers.Add(TenantHeader, TenantA);
                request.Headers.Add(UserHeader, "p5-probe-user");
                request.Headers.Add(RolesHeader, "asset-manager");
            }

            if (seam is not null)
            {
                request.Headers.Add(SeamHeader, seam);
            }

            return _client.SendAsync(request);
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
