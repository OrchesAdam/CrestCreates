using System.Xml.Linq;

namespace CrestCreates.JsonContracts.Build.PackageTests.Infrastructure;

public sealed class JsonContractBuildFixture : IAsyncLifetime
{
    /// <summary>
    /// The toolchain/analyzer packages are packed from the working tree on every fixture run, so the
    /// version must be unique per run: a fixed 1.0.0 would let NuGet resolve a stale copy from the
    /// machine cache and silently decouple the consumer tests from the source under test.
    /// </summary>
    public string ToolchainPackageVersion { get; private set; } = string.Empty;

    /// <summary>Single source of the vendored PalORM fork version (Directory.Packages.props).</summary>
    public string PalOrmVersion { get; private set; } = string.Empty;

    public string RepositoryRoot { get; private set; } = string.Empty;
    public string FixtureRoot { get; private set; } = string.Empty;
    public string FeedDirectory { get; private set; } = string.Empty;
    public string PackagesDirectory { get; private set; } = string.Empty;
    public string ProjectsDirectory { get; private set; } = string.Empty;
    public string PublishDirectory { get; private set; } = string.Empty;
    public string LogsDirectory { get; private set; } = string.Empty;
    public string TaskAssemblyPath { get; private set; } = string.Empty;
    public string ToolAssemblyPath { get; private set; } = string.Empty;
    public string BuildPropsPath { get; private set; } = string.Empty;
    public string BuildTargetsPath { get; private set; } = string.Empty;
    public string RepositoryPropsPath { get; private set; } = string.Empty;
    public string RepositoryTargetsPath { get; private set; } = string.Empty;
    public string CommonPropsPath { get; private set; } = string.Empty;
    public string CommonTargetsPath { get; private set; } = string.Empty;
    public string CoreAbstractionsPath { get; private set; } = string.Empty;
    public string PackagePath { get; private set; } = string.Empty;
    public string CoreAbstractionsPackagePath { get; private set; } = string.Empty;
    public string CodeGeneratorPackagePath { get; private set; } = string.Empty;
    public string PalOrmFeedDirectory { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        RepositoryRoot = FindRepositoryRoot();
        ToolchainPackageVersion = $"1.0.0-p4-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        PalOrmVersion = ReadCentralPackageVersion("CrestCreates.PalORM.Core");
        var palOrmSourceGenVersion = ReadCentralPackageVersion("CrestCreates.PalORM.SourceGen");
        if (!string.Equals(palOrmSourceGenVersion, PalOrmVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Directory.Packages.props pins CrestCreates.PalORM.Core {PalOrmVersion} and "
                + $"CrestCreates.PalORM.SourceGen {palOrmSourceGenVersion}; the fixture consumes them "
                + "as one pair and refuses a split pin.");
        }
        FixtureRoot = Path.Combine(Path.GetTempPath(), $"JsonContract_{Guid.NewGuid():N}");
        FeedDirectory = Path.Combine(FixtureRoot, "feed");
        PackagesDirectory = Path.Combine(FixtureRoot, "packages");
        ProjectsDirectory = Path.Combine(FixtureRoot, "projects");
        PublishDirectory = Path.Combine(FixtureRoot, "publish");
        LogsDirectory = Path.Combine(FixtureRoot, "logs");

        foreach (var dir in new[] { FeedDirectory, PackagesDirectory, ProjectsDirectory, PublishDirectory, LogsDirectory })
            Directory.CreateDirectory(dir);

        var coreAbstractionsProject = Path.Combine(RepositoryRoot, "src", "Core", "CrestCreates.Core.Abstractions");
        await BuildProjectAsync(coreAbstractionsProject, "Debug");
        await BuildProjectAsync(coreAbstractionsProject, "Release");

        CoreAbstractionsPath = Path.Combine(coreAbstractionsProject, "bin", "Debug", "net11.0", "CrestCreates.Core.Abstractions.dll");

        var toolProjectDir = Path.Combine(RepositoryRoot, "src", "Tooling", "CrestCreates.JsonContracts.BuildTasks.Core");
        await BuildProjectAsync(toolProjectDir, "Debug");
        await BuildProjectAsync(toolProjectDir, "Release");

        ToolAssemblyPath = Path.Combine(toolProjectDir, "bin", "Debug", "net11.0", "CrestCreates.JsonContracts.Tool.dll");

        var taskProjectDir = Path.Combine(RepositoryRoot, "src", "Tooling", "CrestCreates.JsonContracts.BuildTasks");
        await BuildProjectAsync(taskProjectDir, "Debug");
        await BuildProjectAsync(taskProjectDir, "Release");

        TaskAssemblyPath = Path.Combine(taskProjectDir, "bin", "Debug", "net11.0", "CrestCreates.JsonContracts.BuildTasks.dll");
        if (!File.Exists(TaskAssemblyPath))
            throw new InvalidOperationException($"Task assembly not found at {TaskAssemblyPath}");

        var buildDir = Path.Combine(taskProjectDir, "build");
        BuildPropsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.props");        BuildTargetsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.targets");
        RepositoryPropsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.props");
        RepositoryTargetsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Repository.targets");
        CommonPropsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Common.props");
        CommonTargetsPath = Path.Combine(buildDir, "CrestCreates.JsonContracts.Build.Common.targets");

        PalOrmFeedDirectory = Path.Combine(RepositoryRoot, "third_party", "palorm-feed");
    }

    public async Task PackAsync()
    {
        if (File.Exists(CoreAbstractionsPackagePath) && File.Exists(PackagePath) && File.Exists(CodeGeneratorPackagePath)) return;

        if (!File.Exists(CoreAbstractionsPackagePath))
        {
            var coreAbstractionsProject = Path.Combine(RepositoryRoot, "src", "Core", "CrestCreates.Core.Abstractions");
            var corePack = await DotNetProcess.RunAsync(
                coreAbstractionsProject,
                $"pack --configuration Debug --no-build --disable-build-servers -p:PackageVersion=1.0.0 -p:SuppressDependenciesWhenPacking=true -o \"{FeedDirectory}\"",
                timeout: TimeSpan.FromMinutes(3));
            if (corePack.ExitCode != 0)
                throw new InvalidOperationException($"Failed to pack Core.Abstractions: {corePack.StandardError}{corePack.StandardOutput}");

            CoreAbstractionsPackagePath = Path.Combine(FeedDirectory, "CrestCreates.Core.Abstractions.1.0.0.nupkg");
            if (!File.Exists(CoreAbstractionsPackagePath))
                throw new InvalidOperationException($"Core.Abstractions package not found at {CoreAbstractionsPackagePath}");
        }

        if (!File.Exists(PackagePath))
        {
            var taskProjectDir = Path.Combine(RepositoryRoot, "src", "Tooling", "CrestCreates.JsonContracts.BuildTasks");
            var result = await DotNetProcess.RunAsync(
                taskProjectDir,
                $"pack --configuration Debug --disable-build-servers -p:PackageVersion={ToolchainPackageVersion} -o \"{FeedDirectory}\"",
                timeout: TimeSpan.FromMinutes(3));
            if (result.ExitCode != 0)
                throw new InvalidOperationException($"Failed to pack: {result.StandardError}");

            var nupkg = Path.Combine(
                FeedDirectory, $"CrestCreates.JsonContracts.Build.{ToolchainPackageVersion}.nupkg");
            if (!File.Exists(nupkg))
                throw new InvalidOperationException($"Package not found at {nupkg}");

            PackagePath = nupkg;
        }

        if (!File.Exists(CodeGeneratorPackagePath))
        {
            var codeGeneratorProject = Path.Combine(RepositoryRoot, "src", "Tooling", "CrestCreates.CodeGenerator");
            var result = await DotNetProcess.RunAsync(
                codeGeneratorProject,
                $"pack --configuration Debug --disable-build-servers -p:PackageVersion={ToolchainPackageVersion} -p:SuppressDependenciesWhenPacking=true -o \"{FeedDirectory}\"",
                timeout: TimeSpan.FromMinutes(3));
            if (result.ExitCode != 0)
                throw new InvalidOperationException($"Failed to pack CodeGenerator: {result.StandardError}{result.StandardOutput}");

            CodeGeneratorPackagePath = Path.Combine(
                FeedDirectory, $"CrestCreates.CodeGenerator.{ToolchainPackageVersion}.nupkg");
            if (!File.Exists(CodeGeneratorPackagePath))
                throw new InvalidOperationException($"CodeGenerator package not found at {CodeGeneratorPackagePath}");
        }
    }

    public Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(FixtureRoot))
                Directory.Delete(FixtureRoot, true);
        }
        catch
        {
        }

        DeleteRunLocalGlobalPackages();
        return Task.CompletedTask;
    }

    /// <summary>
    /// The per-run unique version forces a cache miss, but NuGet still installs the packed toolchain
    /// into the machine-wide global packages folder; leaving one ~44MB build package per run there
    /// would grow a developer machine without bound. Only this run's exact versions are removed.
    /// </summary>
    private void DeleteRunLocalGlobalPackages()
    {
        if (ToolchainPackageVersion.Length == 0)
        {
            return;
        }

        var root = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        }

        foreach (var packageId in new[] { "crestcreates.jsoncontracts.build", "crestcreates.codegenerator" })
        {
            var versionedDirectory = Path.Combine(
                root, packageId, ToolchainPackageVersion.ToLowerInvariant());
            try
            {
                if (Directory.Exists(versionedDirectory))
                    Directory.Delete(versionedDirectory, true);
            }
            catch
            {
            }
        }
    }

    private static async Task BuildProjectAsync(string projectDir, string configuration)
    {
        var result = await DotNetProcess.RunAsync(projectDir, $"build --configuration {configuration} --disable-build-servers", timeout: TimeSpan.FromMinutes(2));
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Failed to build {projectDir} ({configuration}): {result.StandardError}");
    }

    private string ReadCentralPackageVersion(string packageId)
    {
        var document = XDocument.Load(Path.Combine(RepositoryRoot, "Directory.Packages.props"));
        return document.Descendants("PackageVersion")
                   .FirstOrDefault(element => (string?)element.Attribute("Include") == packageId)
                   ?.Attribute("Version")?.Value
               ?? throw new InvalidOperationException(
                   $"Directory.Packages.props has no PackageVersion for '{packageId}'.");
    }

    private static string FindRepositoryRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "CrestCreates.slnx")) || File.Exists(Path.Combine(dir, "global.json")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Cannot find repository root.");
    }
}
