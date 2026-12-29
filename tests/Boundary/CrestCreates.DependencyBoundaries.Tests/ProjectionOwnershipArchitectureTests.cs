using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

/// <summary>
/// L11-07: HTTP projection anchors and generated glue belong to the HTTP host, never to a sample
/// Application layer. Application assemblies must stay independent of the legacy DynamicApi shape.
/// </summary>
public sealed class ProjectionOwnershipArchitectureTests
{
    private static readonly string[] SampleApplications =
    [
        "samples/EnterpriseManagement/EnterpriseManagement.Application",
        "samples/SaaSHelpdesk/SaaSHelpdesk.Application",
    ];

    private static readonly string[] SampleHosts =
    [
        "samples/EnterpriseManagement/EnterpriseManagement.Web",
        "samples/SaaSHelpdesk/SaaSHelpdesk.Web",
    ];

    [Fact]
    public void SampleApplications_DoNotReferenceDynamicApi()
    {
        var repoRoot = FindRepoRoot();
        var offenders = new List<string>();

        foreach (var application in SampleApplications)
        {
            var projectFile = Directory.EnumerateFiles(
                Path.Combine(repoRoot, application.Replace('/', Path.DirectorySeparatorChar)),
                "*.csproj",
                SearchOption.TopDirectoryOnly).Single();
            var text = File.ReadAllText(projectFile);
            if (text.Contains("CrestCreates.DynamicApi", StringComparison.Ordinal))
            {
                offenders.Add(ArchitecturePath.Relative(repoRoot, projectFile));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Sample Application projects must not reference CrestCreates.DynamicApi. Offenders: "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void SampleApplications_DoNotOwnHttpProjectionAnchors()
    {
        var repoRoot = FindRepoRoot();
        var offenders = new List<string>();

        foreach (var application in SampleApplications)
        {
            foreach (var file in EnumerateSources(repoRoot, application))
            {
                var text = File.ReadAllText(file);
                if (text.Contains("[CapabilityCompatibilityProjection", StringComparison.Ordinal))
                {
                    offenders.Add(ArchitecturePath.Relative(repoRoot, file));
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "HTTP projection anchors must live in the host or a feature assembly, not sample Applications. Offenders: "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void SampleHosts_OwnTheGeneratedHttpProjectionSurface()
    {
        var repoRoot = FindRepoRoot();
        foreach (var host in SampleHosts)
        {
            var hostDirectory = Path.Combine(repoRoot, host.Replace('/', Path.DirectorySeparatorChar));
            var anchors = EnumerateSources(repoRoot, host)
                .Where(file => File.ReadAllText(file).Contains(
                    "[CapabilityCompatibilityProjection", StringComparison.Ordinal))
                .ToList();
            Assert.True(anchors.Count > 0, $"Host '{host}' must own its HTTP projection anchors.");

            var projectFile = Directory.EnumerateFiles(hostDirectory, "*.csproj", SearchOption.TopDirectoryOnly).Single();
            var projectText = File.ReadAllText(projectFile);
            Assert.Contains("CrestCreates.JsonContracts.Build.Repository.props", projectText, StringComparison.Ordinal);
            Assert.Contains("CrestCreates.JsonContracts.Build.Repository.targets", projectText, StringComparison.Ordinal);
        }
    }

    private static IEnumerable<string> EnumerateSources(string repoRoot, string relativeDirectory)
    {
        var directory = Path.Combine(repoRoot, relativeDirectory.Replace('/', Path.DirectorySeparatorChar));
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var relative = ArchitecturePath.Relative(repoRoot, file);
            if (relative.Split('/').Any(segment => segment is "bin" or "obj"))
            {
                continue;
            }

            yield return file;
        }
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
