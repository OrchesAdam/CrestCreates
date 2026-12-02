using System.Runtime.InteropServices;
using CrestCreates.TestServices;
using FluentAssertions;
using Npgsql;
using Xunit;

namespace CrestCreates.Data.TenantTarget.AotFixture.Tests;

/// <summary>
/// S1 native gate: the platform tenant-target protocol core (lease, verified-connection
/// lifecycle, shared directory lock, structural binding, quoted-schema fidelity) runs as a
/// NativeAOT binary against real PostgreSQL sessions. The DbContext forwarding entry stays
/// JIT-covered (EF Core itself is not NativeAOT-verified).
/// </summary>
public sealed class TenantTargetAotFixtureTests
{
    [Fact]
    public async Task TenantTargetProtocol_Should_PublishLinkAndRun()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw Xunit.Sdk.SkipException.ForSkip("The tenant-target NativeAOT gate is pinned to linux-x64.");

        var root = FindRepositoryRoot();
        var connectionString = ExternalTestServices.RequiredConnectionString(
            "CREST_RUNTIME_PG_CONNECTION", "PostgreSQL 16");
        var output = Path.Combine(Path.GetTempPath(), "crest-tenant-target-aot-" + Guid.NewGuid().ToString("N"));
        var schemas = new List<string>();
        Exception? failure = null;

        try
        {
            Directory.CreateDirectory(output);
            var project = Path.Combine(root,
                "tests/Persistence/CrestCreates.Data.TenantTarget.AotHost/CrestCreates.Data.TenantTarget.AotHost.csproj");
            var publish = await TestServiceControl.RunProcessAsync("dotnet",
                ["publish", project, "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
                    "-p:CrestCreatesPublishMode=aot", "--disable-build-servers", "-o", output],
                TimeSpan.FromMinutes(8), new Dictionary<string, string?> { ["MSBUILDDISABLENODEREUSE"] = "1" });
            publish.ExitCode.Should().Be(0, publish.Output);
            publish.Output.Should().NotContain("warning IL2026");
            publish.Output.Should().NotContain("warning IL3050");

            var executable = Path.Combine(output, "CrestCreates.Data.TenantTarget.AotHost");
            File.SetUnixFileMode(executable, File.GetUnixFileMode(executable)
                | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

            // Each scenario gets a fresh directory schema: reservations are sticky, so a shared
            // schema would make later runs conflict with the green run's reserved target.
            var execution = await RunScenarioAsync();
            execution.ExitCode.Should().Be(0, execution.Output);
            string[] successSentinels =
            [
                "CRESTCREATES_TENANT_TARGET_LEASE_OK",
                "CRESTCREATES_TENANT_TARGET_INTERCEPTOR_OK",
                "CRESTCREATES_TENANT_TARGET_CLOSE_ON_FAILURE_OK",
                "CRESTCREATES_TENANT_TARGET_REBIND_MUTEX_OK",
                "CRESTCREATES_TENANT_TARGET_QUOTED_SCHEMA_OK",
                "CRESTCREATES_TENANT_TARGET_PREOPEN_BINDING_OK",
                "CRESTCREATES_TENANT_TARGET_NATIVE_OK",
            ];
            foreach (var sentinel in successSentinels)
            {
                execution.Output.Should().Contain(sentinel, execution.Output);
            }

            foreach (var control in new[] { "no-close", "second-connection", "rebind-bypass" })
            {
                var controlExecution = await RunScenarioAsync("negative", control);
                controlExecution.ExitCode.Should().Be(1, controlExecution.Output);
                var controlLines = controlExecution.Output.Split('\n', StringSplitOptions.TrimEntries);
                controlLines.Should().ContainSingle(line =>
                    line == $"CRESTCREATES_TENANT_TARGET_NEGATIVE_CONTROL_CAUGHT {control}", controlExecution.Output);
                foreach (var sentinel in successSentinels)
                {
                    controlExecution.Output.Should().NotContain(sentinel, controlExecution.Output);
                }
            }

            var unknown = await RunScenarioAsync("negative", "bogus");
            unknown.ExitCode.Should().Be(2, unknown.Output);
            unknown.Output.Should().Contain("unknown negative control 'bogus'");
            unknown.Output.Should().NotContain("CRESTCREATES_TENANT_TARGET_");

            Task<(int ExitCode, string Output)> RunScenarioAsync(params string[] arguments)
            {
                var schema = $"itest_{Guid.NewGuid():N}";
                schemas.Add(schema);
                // The child derives these from the run schema; the parent must own cleanup too so a
                // timed-out or killed child cannot leak them.
                schemas.Add("Tenant" + schema[^8..] + "M");
                schemas.Add("Unreserved" + schema[^8..] + "U");
                return TestServiceControl.RunProcessAsync(executable,
                    [connectionString, schema, .. arguments], TimeSpan.FromMinutes(3));
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var cleanup = schemas.Select<string, Func<Task>>(schema => () => DropSchemaAsync(connectionString, schema)).ToList();
        cleanup.Add(() =>
        {
            if (Directory.Exists(output))
                Directory.Delete(output, recursive: true);
            return Task.CompletedTask;
        });
        await ExternalTestServices.CleanupAsync(cleanup, failure);
    }

    private static async Task DropSchemaAsync(string connectionString, string schema)
    {
        var cleanupConnection = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false, Timeout = 5, CommandTimeout = 10,
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var connection = new NpgsqlConnection(cleanupConnection.ConnectionString);
        await connection.OpenAsync(deadline.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
        await command.ExecuteNonQueryAsync(deadline.Token);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
                return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}