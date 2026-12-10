using System.Diagnostics;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// P5 D7/S6 golden profile gate: spawn the sample host with
/// <c>--golden-scenario --golden-scenario-profile=palorm</c> against real PostgreSQL (business DDL
/// applied beforehand, PORM-I08) and require the palorm total sentinel. The run composes the three
/// tracks: existing golden chain through the PalOrm-backed asset store, generated CRUD matrix, and
/// same-request outbox commit/rollback.
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmGoldenProfileTests : IAsyncLifetime
{
    private readonly AssetPalOrmHostFactory _factory = new();
    private readonly string _sqlitePath = Path.Combine(Path.GetTempPath(), $"crest-p5-golden-{Guid.NewGuid():N}.db");

    public async Task InitializeAsync() => await _factory.PrepareBusinessSchemaAsync();

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _factory.DropSchemasAsync();
        File.Delete(_sqlitePath);
    }

    [Fact]
    public async Task Golden_palorm_profile_runs_all_tracks_and_prints_the_sentinel()
    {
        var hostDll = ResolveHostDll();
        File.Exists(hostDll).Should().BeTrue("the sample host must be built as a ProjectReference artifact");

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{hostDll}\" --golden-scenario --golden-scenario-profile=palorm",
            WorkingDirectory = Path.GetDirectoryName(hostDll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.Environment["AssetManagement__RuntimeConnectionString"] = _factory.ServerConnectionString;
        startInfo.Environment["AssetManagement__RuntimeSchema"] = _factory.RuntimeSchema;
        startInfo.Environment["AssetManagement__PalOrmConnectionString"] = _factory.ServerConnectionString;
        startInfo.Environment["AssetManagement__PalOrmSchema"] = _factory.BusinessSchema;
        startInfo.Environment["AssetManagement__GoldenScenarioProfile"] = "palorm";
        startInfo.Environment["AssetManagement__DatabasePath"] = _sqlitePath;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The golden profile host could not be started.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The palorm golden profile did not finish. Stdout: {await stdout}");
        }

        var log = await stdout;
        var errors = await stderr;
        process.ExitCode.Should().Be(0, $"the palorm golden profile must pass. Stderr: {errors}");
        log.Should().Contain(AssetPalormGoldenScenario.Sentinel,
            "the palorm total sentinel must print only after all three tracks pass");
        log.Should().NotContain(":FAIL");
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
}
