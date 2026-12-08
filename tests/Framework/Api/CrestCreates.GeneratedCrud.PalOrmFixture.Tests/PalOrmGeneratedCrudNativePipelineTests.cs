using System.Diagnostics;
using System.Text.Json;
using CrestCreates.GeneratedCrud.PalOrmFixture;
using CrestCreates.TestServices;
using FluentAssertions;
using Xunit;
using Xunit.Sdk;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.Tests;

/// <summary>
/// #197 P4 S7 native pipeline gate: Release publish (<c>CrestCreatesPublishMode=aot</c>) → native
/// link → run the published executable in gate mode, where it provisions one isolated PostgreSQL
/// schema on the dedicated cc-197-pg instance and drives the generated PalORM CRUD matrix inside the
/// native process → per-scenario sentinels + total sentinel → mutation control proving the gate fails
/// when an expectation breaks → evidence capture. The S6 JIT suite remains the fast signal and is not
/// a substitute for this gate.
/// </summary>
[Trait("Category", "NativeAotGate")]
public sealed class PalOrmGeneratedCrudNativePipelineTests
{
    private const string Rid = "linux-x64";

    private static readonly string[] ScenarioSentinels =
    [
        "dual-feature-activation",
        "create",
        "get-by-id",
        "search-filter-sort-page",
        "search-default-sort",
        "update-with-stamp",
        "stale-stamp-rejected",
        "delete-with-stamp",
        "post-delete-get-not-found",
        "tenant-isolation",
        "second-feature-typed-seam",
    ];

    private static readonly Lazy<string> Postgres = new(() =>
        ExternalTestServices.RequiredConnectionString("CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16"));

    private static readonly Lazy<Task<PublishedFixture>> Published = new(PublishFixtureAsync);

    [Fact]
    public async Task Native_gate_runs_the_generated_palorm_crud_matrix_against_the_published_binary()
    {
        RequireLinuxX64();

        var fixture = await Published.Value;
        var evidence = new EvidenceCollector("palorm-generated-crud-native", fixture);
        string? failure = null;
        try
        {
            fixture.PublishExitCode.Should().Be(0, fixture.PublishLog);
            fixture.PublishTimedOut.Should().BeFalse("the bounded publish budget must not be exhausted");
            AssertNativeAotArtifacts(fixture);
            FixtureTaggedIlWarnings(fixture.PublishLog).Should().BeEmpty(
                "the fixture's own projects must not emit AOT/trim warnings");

            var execution = await RunGateAsync(fixture.ExecutablePath, mutation: null);
            evidence.Add("gateExitCode", execution.ExitCode);
            evidence.Add("gateOutput", execution.Output);
            execution.TimedOut.Should().BeFalse("the native gate must terminate by itself");
            execution.ExitCode.Should().Be(0, execution.Output);

            foreach (var scenario in ScenarioSentinels)
            {
                execution.Output.Should().Contain($"{scenario}:PASS",
                    $"scenario '{scenario}' must execute natively");
            }

            execution.Output.Should().NotContain(":FAIL",
                "no scenario may fail in the green run");
            execution.Output.Should().Contain(PalOrmNativeGate.TotalSentinel,
                "the total sentinel must be printed only after every scenario passed");
        }
        catch (Exception exception)
        {
            failure = $"{exception.GetType().Name}: {exception.Message}";
            throw;
        }
        finally
        {
            evidence.Write(failure is null ? "passed" : "failed", failure);
        }
    }

    [Fact]
    public async Task Native_gate_fails_and_recycles_the_process_when_an_expectation_is_wrong()
    {
        RequireLinuxX64();

        var fixture = await Published.Value;
        var evidence = new EvidenceCollector("palorm-generated-crud-native-negative", fixture);
        string? failure = null;
        try
        {
            fixture.PublishExitCode.Should().Be(0, fixture.PublishLog);

            var execution = await RunGateAsync(fixture.ExecutablePath, mutation: "wrong-expectation");
            evidence.Add("gateExitCode", execution.ExitCode);
            evidence.Add("gateOutput", execution.Output);
            evidence.Add("expectationMode", "deliberately-wrong");

            execution.TimedOut.Should().BeFalse(
                "the mutated gate must terminate by itself instead of hanging");
            execution.ExitCode.Should().NotBe(0,
                "a wrong content expectation must fail the gate instead of producing a green signal");
            execution.Output.Should().Contain("create:FAIL",
                "the broken expectation must surface as the create scenario failure");
            execution.Output.Should().NotContain(PalOrmNativeGate.TotalSentinel,
                "the total sentinel must never be printed by a failing run");
        }
        catch (Exception exception)
        {
            failure = $"{exception.GetType().Name}: {exception.Message}";
            throw;
        }
        finally
        {
            evidence.Write(failure is null ? "passed" : "failed", failure);
        }
    }

    /// <summary>
    /// The gate must prove the published entry point is a native artifact: a silently downgraded
    /// self-contained IL publish would satisfy the exit-code assertions while proving nothing.
    /// </summary>
    private static void AssertNativeAotArtifacts(PublishedFixture fixture)
    {
        File.Exists(fixture.ExecutablePath).Should().BeTrue(
            "the native AOT publish must produce the entry executable");

        var header = new byte[4];
        using (var stream = File.OpenRead(fixture.ExecutablePath))
        {
            stream.ReadExactly(header);
        }

        header.Should().Equal(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' },
            "the entry point must be a native ELF binary; a managed apphost would still need the CoreCLR");

        // Build tools copied into the output (e.g. CrestCreates.JsonContracts.Tool) keep their
        // runtimeconfig; only the entry application's absence of one proves a native publish.
        File.Exists(Path.Combine(
                fixture.OutputDirectory, "CrestCreates.GeneratedCrud.PalOrmFixture.runtimeconfig.json"))
            .Should().BeFalse("a native AOT publish must not ship a CoreCLR runtime configuration");

        File.Exists(Path.Combine(fixture.OutputDirectory, "CrestCreates.GeneratedCrud.PalOrmFixture.dll"))
            .Should().BeFalse("the entry assembly must not remain a managed IL assembly");

        // The entry checks above cannot distinguish NativeAOT from a single-file self-contained IL
        // publish (single-file would embed the CoreCLR host libraries inside the executable, hiding
        // them from this file-presence check). This repository does not enable PublishSingleFile on
        // this path, so the composite signal — ELF entry, no managed entry assembly/runtimeconfig,
        // no host libraries — is sufficient here; revisit if single-file publishing is enabled.
        foreach (var hostLibrary in new[] { "libcoreclr.so", "libhostfxr.so", "libhostpolicy.so" })
        {
            File.Exists(Path.Combine(fixture.OutputDirectory, hostLibrary)).Should().BeFalse(
                $"a native AOT publish must not ship the CoreCLR host library '{hostLibrary}'");
        }
    }

    private static async Task<ProcessOutcome> RunGateAsync(string executable, string? mutation)
    {
        var environment = new Dictionary<string, string>
        {
            ["CREST_PALORM_TEST_PG_CONNECTION"] = Postgres.Value,
            // The child inherits the caller's environment: clear a pre-set mutation knob so an
            // ambient variable cannot silently turn the green run into the negative control.
            [PalOrmNativeGate.MutationVariable] = string.Empty,
        };
        if (mutation is not null)
        {
            environment[PalOrmNativeGate.MutationVariable] = mutation;
        }

        return await RunProcessAsync(executable, "--palorm-gate", TimeSpan.FromMinutes(5), environment);
    }

    private static async Task<PublishedFixture> PublishFixtureAsync()
    {
        var root = FindRepoRoot();
        var outputDirectory = Path.Combine(
            Path.GetTempPath(), "crest-palorm-generated-crud-aot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);

        var project = Path.Combine(
            root,
            "tests/Framework/Api/CrestCreates.GeneratedCrud.PalOrmFixture/CrestCreates.GeneratedCrud.PalOrmFixture.csproj");
        var command =
            $"publish \"{project}\" -c Release -r {Rid} --self-contained true " +
            $"-p:CrestCreatesPublishMode=aot --disable-build-servers -o \"{outputDirectory}\"";

        var publish = await RunProcessAsync("dotnet", command, TimeSpan.FromMinutes(30), new Dictionary<string, string>());

        var executable = Path.Combine(outputDirectory, "CrestCreates.GeneratedCrud.PalOrmFixture");
        if (publish.ExitCode == 0 && !publish.TimedOut && !OperatingSystem.IsWindows() && File.Exists(executable))
        {
            File.SetUnixFileMode(
                executable,
                File.GetUnixFileMode(executable)
                | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        return new PublishedFixture(
            OutputDirectory: outputDirectory,
            ExecutablePath: executable,
            Command: "dotnet " + command,
            PublishExitCode: publish.ExitCode,
            PublishTimedOut: publish.TimedOut,
            PublishLog: publish.Output);
    }

    private static IEnumerable<string> FixtureTaggedIlWarnings(string publishLog)
        => publishLog
            .Split('\n')
            .Where(line =>
                (line.Contains("warning IL2026", StringComparison.Ordinal)
                 || line.Contains("warning IL3050", StringComparison.Ordinal))
                && DiagnosticSourcePath(line).Contains(
                    "tests/Framework/Api/CrestCreates.GeneratedCrud.PalOrmFixture", StringComparison.Ordinal));

    /// <summary>MSBuild diagnostic line shape: '&lt;path&gt;(&lt;line&gt;): ... ' — the path is everything before the first ': '.</summary>
    private static string DiagnosticSourcePath(string line)
    {
        var separator = line.IndexOf(": ", StringComparison.Ordinal);
        return separator > 0 ? line[..separator] : line;
    }

    private static async Task<ProcessOutcome> RunProcessAsync(
        string fileName,
        string arguments,
        TimeSpan timeout,
        Dictionary<string, string> environment)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        process.StartInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (var (key, value) in environment)
        {
            process.StartInfo.Environment[key] = value;
        }

        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeoutSource = new CancellationTokenSource(timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        var output = await stdout + await stderr;
        return new ProcessOutcome(timedOut ? -1 : process.ExitCode, output, timedOut);
    }

    private static void RequireLinuxX64()
    {
        if (!OperatingSystem.IsLinux()
            || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
                != System.Runtime.InteropServices.Architecture.X64)
        {
            throw SkipException.ForSkip($"The native gate is pinned to {Rid}.");
        }
    }

    private static string FindRepoRoot()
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

    private static string ResolveSha()
    {
        var sha = Environment.GetEnvironmentVariable("GITHUB_SHA");
        if (!string.IsNullOrWhiteSpace(sha))
            return sha!;

        try
        {
            using var process = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                WorkingDirectory = FindRepoRoot()
            });
            if (process is null)
                return "unknown";
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(10_000);
            return output.Length > 0 ? output : "unknown";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private sealed record ProcessOutcome(int ExitCode, string Output, bool TimedOut);

    private sealed record PublishedFixture(
        string OutputDirectory,
        string ExecutablePath,
        string Command,
        int PublishExitCode,
        bool PublishTimedOut,
        string PublishLog);

    private sealed class EvidenceCollector
    {
        private readonly string _name;
        private readonly Dictionary<string, object?> _fields = new();

        public EvidenceCollector(string name, PublishedFixture fixture)
        {
            _name = name;
            _fields["gate"] = "palorm-generated-crud-native";
            _fields["sha"] = ResolveSha();
            _fields["rid"] = Rid;
            _fields["publishCommand"] = fixture.Command;
            _fields["publishExitCode"] = fixture.PublishExitCode;
            _fields["publishTimedOut"] = fixture.PublishTimedOut;
            _fields["publishLog"] = fixture.PublishLog;
            _fields["writtenUtc"] = DateTime.UtcNow.ToString("o");
        }

        public void Add(string key, object? value) => _fields[key] = value;

        public void Write(string result, string? failure)
        {
            try
            {
                var directory = Path.Combine(FindRepoRoot(), "tests", "artifacts", "aot-native-evidence");
                Directory.CreateDirectory(directory);
                _fields["result"] = result;
                _fields["failure"] = failure;
                File.WriteAllText(
                    Path.Combine(directory, _name + ".json"),
                    JsonSerializer.Serialize(_fields, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception)
            {
            }
        }
    }
}
