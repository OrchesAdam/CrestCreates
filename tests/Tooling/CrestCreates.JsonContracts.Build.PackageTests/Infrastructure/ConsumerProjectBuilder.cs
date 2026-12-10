using System.Security.Cryptography;
using System.Text;

namespace CrestCreates.JsonContracts.Build.PackageTests.Infrastructure;

public static class ConsumerProjectBuilder
{
    public static async Task<string> CreateProjectAsync(
        string projectsDirectory,
        ConsumerSpec spec,
        string repositoryRoot,
        string? feedDirectory = null,
        string? packageVersion = null)
    {
        var projectId = Guid.NewGuid().ToString("N")[..8];
        var projectDir = Path.Combine(projectsDirectory, projectId);
        Directory.CreateDirectory(projectDir);

        var csproj = new StringBuilder();
        csproj.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        csproj.AppendLine("  <PropertyGroup>");
        if (spec.TargetFramework.Contains(';', StringComparison.Ordinal))
            csproj.AppendLine($"    <TargetFrameworks>{spec.TargetFramework}</TargetFrameworks>");
        else
            csproj.AppendLine($"    <TargetFramework>{spec.TargetFramework}</TargetFramework>");
        csproj.AppendLine($"    <ImplicitUsings>{spec.ImplicitUsings}</ImplicitUsings>");
        csproj.AppendLine($"    <Nullable>{spec.Nullable}</Nullable>");
        csproj.AppendLine($"    <LangVersion>{spec.LangVersion}</LangVersion>");
        csproj.AppendLine($"    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>");
        if (spec.ManifestAccessibility != "Internal")
            csproj.AppendLine($"    <CrestCreatesJsonContractManifestAccessibility>{spec.ManifestAccessibility}</CrestCreatesJsonContractManifestAccessibility>");
        if (spec.GeneratedFile is not null)
            csproj.AppendLine($"    <CrestCreatesJsonContractGeneratedFile>{spec.GeneratedFile}</CrestCreatesJsonContractGeneratedFile>");
        if (spec.InputManifest is not null)
            csproj.AppendLine($"    <CrestCreatesJsonContractInputManifest>{spec.InputManifest}</CrestCreatesJsonContractInputManifest>");
        if (spec.GenerationStamp is not null)
            csproj.AppendLine($"    <CrestCreatesJsonContractGenerationStamp>{spec.GenerationStamp}</CrestCreatesJsonContractGenerationStamp>");
        if (spec.TemporaryDirectory is not null)
            csproj.AppendLine($"    <CrestCreatesJsonContractTemporaryDirectory>{spec.TemporaryDirectory}</CrestCreatesJsonContractTemporaryDirectory>");
        foreach (var property in spec.ExtraProperties ?? [])
        {
            var separator = property.IndexOf('=');
            if (separator <= 0)
                throw new ArgumentException($"Extra property '{property}' must be Name=Value.");
            csproj.AppendLine($"    <{property[..separator]}>{property[(separator + 1)..]}</{property[..separator]}>");
        }
        csproj.AppendLine("  </PropertyGroup>");

        csproj.AppendLine("  <ItemGroup>");
        for (int i = 0; i < spec.SourceFiles.Length; i++)
            csproj.AppendLine($"    <Compile Include=\"Source{i}.cs\" />");
        csproj.AppendLine("  </ItemGroup>");

        if (spec.ProjectReferences is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var reference in spec.ProjectReferences)
                csproj.AppendLine($"    <ProjectReference Include=\"{ResolveProjectPath(repositoryRoot, reference)}\" />");
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.AnalyzerProjectReferences is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var reference in spec.AnalyzerProjectReferences)
                csproj.AppendLine($"    <ProjectReference Include=\"{ResolveProjectPath(repositoryRoot, reference)}\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />");
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.FrameworkReferences is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var reference in spec.FrameworkReferences)
                csproj.AppendLine($"    <FrameworkReference Include=\"{reference}\" />");
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.PackageReferences is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var reference in spec.PackageReferences)
            {
                var separator = reference.IndexOf('@');
                var id = separator < 0 ? reference : reference[..separator];
                var version = separator < 0 ? null : reference[(separator + 1)..];
                var versionAttribute = version is null ? "" : $" Version=\"{version}\"";
                csproj.AppendLine($"    <PackageReference Include=\"{id}\"{versionAttribute} PrivateAssets=\"all\" />");
            }
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.RuntimePackageReferences is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var reference in spec.RuntimePackageReferences)
            {
                var separator = reference.IndexOf('@');
                var id = separator < 0 ? reference : reference[..separator];
                var version = separator < 0 ? null : reference[(separator + 1)..];
                var versionAttribute = version is null ? "" : $" Version=\"{version}\"";
                csproj.AppendLine($"    <PackageReference Include=\"{id}\"{versionAttribute} />");
            }
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.ExtraItems is { Length: > 0 })
        {
            csproj.AppendLine("  <ItemGroup>");
            foreach (var item in spec.ExtraItems)
                csproj.AppendLine($"    {item}");
            csproj.AppendLine("  </ItemGroup>");
        }

        if (spec.Transport == "Package" && feedDirectory != null)
        {
            csproj.AppendLine("  <ItemGroup>");
            if (spec.IncludeCoreAbstractionsPackage)
                csproj.AppendLine("    <PackageReference Include=\"CrestCreates.Core.Abstractions\" Version=\"1.0.0\" />");
            csproj.AppendLine($"    <PackageReference Include=\"CrestCreates.JsonContracts.Build\" Version=\"{packageVersion ?? "1.0.0"}\" PrivateAssets=\"all\" />");
            csproj.AppendLine("  </ItemGroup>");
        }

        var extraSources = spec.ExtraPackageSources ?? [];
        if ((spec.Transport == "Package" && feedDirectory != null) || extraSources.Length > 0)
        {
            var nugetConfig = new StringBuilder();
            nugetConfig.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            nugetConfig.AppendLine("<configuration>");
            if (spec.IsolatedPackageCache)
            {
                nugetConfig.AppendLine("  <config>");
                nugetConfig.AppendLine($"    <add key=\"globalPackagesFolder\" value=\"{Path.Combine(Path.GetDirectoryName(feedDirectory ?? projectsDirectory)!, "packages")}\" />");
                nugetConfig.AppendLine("  </config>");
            }
            nugetConfig.AppendLine("  <packageSources>");
            nugetConfig.AppendLine("    <clear />");
            if (spec.Transport == "Package" && feedDirectory != null)
                nugetConfig.AppendLine($"    <add key=\"local-feed\" value=\"{feedDirectory}\" />");
            for (int i = 0; i < extraSources.Length; i++)
                nugetConfig.AppendLine($"    <add key=\"extra-{i}\" value=\"{extraSources[i]}\" />");
            nugetConfig.AppendLine("  </packageSources>");
            nugetConfig.AppendLine("</configuration>");
            await File.WriteAllTextAsync(Path.Combine(projectDir, "NuGet.Config"), nugetConfig.ToString());
        }

        if (spec.Transport == "Repository")
        {
            var taskProjectDir = Path.Combine(repositoryRoot, "src", "Tooling", "CrestCreates.JsonContracts.BuildTasks");
            var buildDir = Path.Combine(taskProjectDir, "build");

            csproj.AppendLine($"  <Import Project=\"{Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.props")}\" />");

            if (spec.EarlierTarget != null)
                csproj.AppendLine($"  <Import Project=\"{spec.EarlierTarget}\" />");

            if (spec.DuplicateImport)
                csproj.AppendLine($"  <Import Project=\"{Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.props")}\" />");

            csproj.AppendLine($"  <Import Project=\"{Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.targets")}\" />");

            if (spec.DuplicateImport)
                csproj.AppendLine($"  <Import Project=\"{Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.targets")}\" />");
        }

        csproj.AppendLine("</Project>");

        var csprojPath = Path.Combine(projectDir, $"{projectId}.csproj");
        await File.WriteAllTextAsync(csprojPath, csproj.ToString());

        foreach (var (fileName, content) in spec.SourceFiles.Select((f, i) => ($"Source{i}.cs", f)))
        {
            await File.WriteAllTextAsync(Path.Combine(projectDir, fileName), content);
        }

        return projectDir;
    }

    public static string ComputeSha256(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string ResolveProjectPath(string repositoryRoot, string reference)
    {
        var full = Path.Combine(repositoryRoot, reference);
        return full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.Combine(full, Path.GetFileName(full) + ".csproj");
    }
}
