using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

/// <summary>
/// #197 P2：PalORM adapter 的冻结边界。PORM-I01 = adapter 单向依赖 PalORM 冻结包，
/// 不反向、不与 ORM 兄弟项目成环；在 P3/P5 正式接线前，src 宿主不得引用本 adapter。
/// </summary>
public class PalOrmAdapterArchitectureTests
{
    private const string AdapterProjectRelativePath =
        "src/Persistence/CrestCreates.Data.PalORM/CrestCreates.Data.PalORM.csproj";

    private static readonly string[] AllowedProjectReferences =
    [
        "src/Persistence/CrestCreates.Data.Abstractions/CrestCreates.Data.Abstractions.csproj",
        "src/Framework/Ddd/CrestCreates.Domain/CrestCreates.Domain.csproj",
        // P3 起仓储读写路径需要只读上下文抽象（ICurrentTenant / ICurrentUser / DataScope），
        // 与 EF Data.EFCore 同口径；二者均为纯契约层，不是 ORM 兄弟或上层宿主。
        "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/CrestCreates.Authorization.Abstractions.csproj",
        "src/Framework/Infrastructure/CrestCreates.MultiTenancy.Abstract/CrestCreates.MultiTenancy.Abstract.csproj",
    ];

    [Fact]
    public void PORM_I01_Adapter_References_Only_DataAbstractions_Domain_And_Context_Abstractions()
    {
        var repoRoot = FindRepoRoot();
        var adapterPath = Path.Combine(repoRoot.FullName, AdapterProjectRelativePath);
        Assert.True(File.Exists(adapterPath), $"adapter project is missing: {AdapterProjectRelativePath}");

        var allowed = AllowedProjectReferences
            .Select(path => ArchitecturePath.Normalize(Path.GetFullPath(Path.Combine(repoRoot.FullName, path))))
            .ToArray();

        var unexpected = ReadProjectReferences(adapterPath)
            .Select(include => ArchitecturePath.TryResolve(Path.GetDirectoryName(adapterPath)!, include))
            .Where(resolved => resolved is not null)
            .Select(resolved => ArchitecturePath.Normalize(resolved!))
            .Where(resolved => !allowed.Contains(resolved, StringComparer.Ordinal))
            .Select(resolved => Path.GetRelativePath(repoRoot.FullName, resolved))
            .ToArray();

        Assert.True(
            unexpected.Length == 0,
            "PalORM adapter must reference only Data.Abstractions, Domain and the context abstraction projects;"
            + " ORM siblings and upper layers are forbidden:"
            + Environment.NewLine + string.Join(Environment.NewLine, unexpected));

        foreach (var include in ReadProjectReferences(adapterPath))
        {
            Assert.DoesNotContain("PalORM", include, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PORM_I01_Adapter_Consumes_PalORM_From_The_Frozen_Package_Only()
    {
        var repoRoot = FindRepoRoot();
        var adapterPath = Path.Combine(repoRoot.FullName, AdapterProjectRelativePath);
        var document = XDocument.Load(adapterPath);

        var packageReferences = document
            .Descendants("PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        Assert.Contains("CrestCreates.PalORM.Core", packageReferences);

        var central = File.ReadAllText(Path.Combine(repoRoot.FullName, "Directory.Packages.props"));
        var match = Regex.Match(
            central,
            @"PackageVersion\s+Include=""CrestCreates\.PalORM\.Core""\s+Version=""(?<version>[^""]+)""");

        Assert.True(match.Success, "Directory.Packages.props must centrally pin CrestCreates.PalORM.Core.");
        // 冻结包身份跟随 fork 的「上游基线 + crest 序号」方案演进（crest.4 = 7.1.0，crest.6 = 7.6.0）；
        // 本守卫只钉方案与来源（本地 feed + crest 后缀），具体版本由 feed README 记录。
        Assert.Matches(@"^\d+\.\d+\.\d+-crest\.\d+$", match.Groups["version"].Value);
    }

    [Fact]
    public void Adapter_Has_No_Src_Consumer_Outside_Persistence_Before_P3_P5_Wiring()
    {
        var repoRoot = FindRepoRoot();
        var adapterFullPath = ArchitecturePath.Normalize(
            Path.GetFullPath(Path.Combine(repoRoot.FullName, AdapterProjectRelativePath)));

        var violations = Directory
            .EnumerateFiles(Path.Combine(repoRoot.FullName, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(project => !project.Contains("/bin/", StringComparison.Ordinal)
                              && !project.Contains("/obj/", StringComparison.Ordinal))
            .SelectMany(project => ReadProjectReferences(project)
                .Select(include => ArchitecturePath.TryResolve(Path.GetDirectoryName(project)!, include))
                .Where(resolved => resolved is not null)
                .Where(resolved => string.Equals(
                    ArchitecturePath.Normalize(resolved!),
                    adapterFullPath,
                    StringComparison.Ordinal))
                .Select(_ => Path.GetRelativePath(repoRoot.FullName, project)))
            .Where(consumer => !consumer.Replace('\\', '/').StartsWith(
                "src/Persistence/",
                StringComparison.Ordinal))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "before P3/P5 host wiring, only src/Persistence may reference the PalORM adapter:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static IEnumerable<string> ReadProjectReferences(string projectPath)
    {
        var document = XDocument.Load(projectPath);
        return document
            .Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))!;
    }

    private static DirectoryInfo FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(current.FullName, "solutions")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Repository root could not be found.");
    }
}
