using System.Runtime.InteropServices;
using CrestCreates.TestServices;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Authorization.AotFixture.Tests;

/// <summary>
/// The R3 native gate: the frozen resource-authorization kernel (registry composition checks,
/// four data scope modes, Policy mode with attribute snapshots, fail-closed decision codes,
/// batch alignment and decision audit) runs as a NativeAOT binary. Persistence-backed Acl rows
/// and the HTTP management surface stay JIT-covered; this fixture uses in-memory fixture ports.
/// </summary>
public sealed class AuthorizationAotFixtureTests
{
    [Fact]
    public async Task ResourceAuthorizationKernel_Should_PublishLinkAndRun()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw Xunit.Sdk.SkipException.ForSkip("The authorization NativeAOT gate is pinned to linux-x64.");

        var root = FindRepositoryRoot();
        var output = Path.Combine(Path.GetTempPath(), "crest-authorization-aot-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;

        try
        {
            Directory.CreateDirectory(output);
            var project = Path.Combine(root,
                "tests/Framework/Infrastructure/CrestCreates.Authorization.AotHost/CrestCreates.Authorization.AotHost.csproj");
            var publish = await TestServiceControl.RunProcessAsync("dotnet",
                ["publish", project, "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
                    "-p:CrestCreatesPublishMode=aot", "--disable-build-servers", "-o", output],
                TimeSpan.FromMinutes(15), new Dictionary<string, string?> { ["MSBUILDDISABLENODEREUSE"] = "1" });
            publish.ExitCode.Should().Be(0, publish.Output);

            // The closure carries pre-existing Caching/Redis IL2026/IL3050 warnings (Ticket fixture
            // precedent); the AOT claim is scoped to warnings originating from the fixture's own
            // source files. A regression in the host still trips this assertion.
            var fixtureDirectory = Path.Combine(
                root, "tests/Framework/Infrastructure/CrestCreates.Authorization.AotHost");
            publish.Output.Split('\n')
                .Where(line => IsFixtureSourcedIlWarning(line, fixtureDirectory))
                .Should().BeEmpty("the authorization fixture host must stay trim- and AOT-warning free");

            var executable = Path.Combine(output, "CrestCreates.Authorization.AotHost");
            File.SetUnixFileMode(executable, File.GetUnixFileMode(executable)
                | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

            var execution = await TestServiceControl.RunProcessAsync(
                executable, [], TimeSpan.FromMinutes(3));
            execution.ExitCode.Should().Be(0, execution.Output);
            string[] successSentinels =
            [
                "CRESTCREATES_AUTHORIZATION_TENANT_OK",
                "CRESTCREATES_AUTHORIZATION_OWNER_OK",
                "CRESTCREATES_AUTHORIZATION_ACL_OK",
                "CRESTCREATES_AUTHORIZATION_POLICY_ALLOW_OK",
                "CRESTCREATES_AUTHORIZATION_POLICY_DENY_OK",
                "CRESTCREATES_AUTHORIZATION_POLICY_MISSING_OK",
                "CRESTCREATES_AUTHORIZATION_POLICY_ERROR_OK",
                "CRESTCREATES_AUTHORIZATION_DENY_PRIORITY_OK",
                "CRESTCREATES_AUTHORIZATION_BATCH_OK",
                "CRESTCREATES_AUTHORIZATION_SUPERADMIN_BYPASS_OK",
                "CRESTCREATES_AUTHORIZATION_BASELINE_FAIL_CLOSED_OK",
                "CRESTCREATES_AUTHORIZATION_NATIVE_OK",
            ];
            foreach (var sentinel in successSentinels)
            {
                execution.Output.Should().Contain(sentinel, execution.Output);
            }

            foreach (var control in new[]
                     {
                         "duplicate-policy", "policy-on-tenant-mode", "attribute-provider-on-owner-mode",
                     })
            {
                var controlExecution = await TestServiceControl.RunProcessAsync(
                    executable, ["negative", control], TimeSpan.FromMinutes(2));
                controlExecution.ExitCode.Should().Be(1, controlExecution.Output);
                controlExecution.Output.Split('\n', StringSplitOptions.TrimEntries)
                    .Should().ContainSingle(line =>
                        line == $"CRESTCREATES_AUTHORIZATION_NEGATIVE_CONTROL_CAUGHT {control}",
                        controlExecution.Output);
                foreach (var sentinel in successSentinels)
                {
                    controlExecution.Output.Should().NotContain(sentinel, controlExecution.Output);
                }
            }

            var unknown = await TestServiceControl.RunProcessAsync(
                executable, ["negative", "bogus"], TimeSpan.FromMinutes(2));
            unknown.ExitCode.Should().Be(2, unknown.Output);
            unknown.Output.Should().Contain("unknown negative control 'bogus'");
            unknown.Output.Should().NotContain("CRESTCREATES_AUTHORIZATION_");
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var cleanup = new List<Func<Task>>
        {
            () =>
            {
                if (Directory.Exists(output))
                    Directory.Delete(output, recursive: true);
                return Task.CompletedTask;
            },
        };
        await ExternalTestServices.CleanupAsync(cleanup, failure);
    }

    private static bool IsFixtureSourcedIlWarning(string line, string fixtureDirectory)
    {
        var marker = line.IndexOf(" warning IL2026", StringComparison.Ordinal);
        if (marker < 0)
            marker = line.IndexOf(" warning IL3050", StringComparison.Ordinal);
        if (marker < 0)
            marker = line.IndexOf(" warning IL2070", StringComparison.Ordinal);
        if (marker < 0)
            marker = line.IndexOf(" warning IL2072", StringComparison.Ordinal);
        if (marker < 0)
            marker = line.IndexOf(" warning IL2075", StringComparison.Ordinal);
        return marker > 0
            && line[..marker].Contains(fixtureDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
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
