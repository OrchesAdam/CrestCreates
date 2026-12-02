using System.Text.RegularExpressions;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

/// <summary>
/// B1 guards for the vnext permission kernel (docs/superpowers/specs/2026-12-02-vnext-permission-kernel-design.md,
/// revision 5): kernel ports take typed identities, never raw strings, and kernel sources never rebuild the
/// retired case-insensitive identity semantics. Finite-pattern guards over authored sources, not a general
/// data-flow analyser; every assertion pairs with a sensitivity control so a green run cannot come from a
/// scanner that stopped observing anything.
/// </summary>
public class PermissionIdentityArchitectureTests
{
    private static readonly Regex StringParameterPattern =
        new(@"\bstring\??\s+[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    // Collection-shaped string identity slots (`string[] names`, `IReadOnlyCollection<string> names`)
    // bypass the scalar pattern, so they are a separate detection with its own sensitivity control.
    private static readonly Regex CollectionStringParameterPattern =
        new(@"(?:\bstring\s*\[\s*\]|(?:IReadOnlyList|IReadOnlyCollection|ICollection|IEnumerable|List|HashSet|ImmutableArray)\s*<\s*string\s*>)\s+[A-Za-z_][A-Za-z0-9_]*",
            RegexOptions.Compiled);

    private static readonly (string RelativePath, string Declaration)[] KernelPorts =
    [
        ("src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IPermissionChecker.cs",
            "interface IPermissionChecker"),
        ("src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IPermissionGrantManager.cs",
            "interface IPermissionGrantManager"),
        ("src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IPermissionGrantStore.cs",
            "interface IPermissionGrantStore"),
        ("src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/PermissionGrantInfo.cs",
            "class PermissionGrantInfo"),
        ("src/Framework/Ddd/CrestCreates.Domain/Repositories/Permission/IPermissionGrantRepository.cs",
            "interface IPermissionGrantRepository"),
    ];

    // The one sanctioned name-to-identity entrance: role names may appear as strings only here.
    private const string RoleResolverFile =
        "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IPermissionRoleResolver.cs";

    private static readonly (string Root, string Pattern)[] KernelSourceRoots =
    [
        ("src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions", "*.cs"),
        ("src/Framework/Infrastructure/CrestCreates.Authorization", "*.cs"),
        ("src/Framework/Ddd/CrestCreates.Domain.Shared/Permissions", "*.cs"),
        ("src/Framework/Ddd/CrestCreates.Domain/Permission", "*.cs"),
        ("src/Framework/Ddd/CrestCreates.Domain/Repositories/Permission", "*.cs"),
        ("src/Framework/Ddd/CrestCreates.Application/Permissions", "*.cs"),
        ("src/Persistence/CrestCreates.Data.EFCore/Repositories", "Permission*.cs"),
    ];

    private static readonly string[] ExpectedKernelFiles =
    [
        "/CrestCreates.Authorization/PermissionChecker.cs",
        "/CrestCreates.Authorization/PermissionGrantManager.cs",
        "/CrestCreates.Authorization/PermissionGrantStore.cs",
        "/CrestCreates.Authorization/RoleRepositoryPermissionRoleResolver.cs",
        "/CrestCreates.Application/Permissions/PermissionGrantAppService.cs",
        "/CrestCreates.Data.EFCore/Repositories/PermissionGrantRepository.cs",
        "/CrestCreates.Domain.Shared/Permissions/SubjectRef.cs",
        "/CrestCreates.Domain.Shared/Permissions/IdentityCanonicalizer.cs",
    ];

    [Fact]
    public void Kernel_Ports_Take_Typed_Identities_Not_String_Parameters()
    {
        var root = FindRepositoryRoot();

        foreach (var (relativePath, declaration) in KernelPorts)
        {
            var text = ReadScannedText(root, relativePath);
            Assert.Contains(declaration, text, StringComparison.Ordinal);

            var match = StringParameterPattern.Match(StripCommentLines(text));
            Assert.False(
                match.Success,
                $"kernel port '{relativePath}' accepts a raw string identity slot: '{match.Value.Trim()}'. " +
                "Ports take PermissionName/SubjectRef/SubjectId/RoleId/ProviderRoleKey/TenantId; only " +
                $"'{RoleResolverFile}' may take a role name string.");

            var collectionMatch = CollectionStringParameterPattern.Match(StripCommentLines(text));
            Assert.False(
                collectionMatch.Success,
                $"kernel port '{relativePath}' accepts a string-collection identity slot: '{collectionMatch.Value.Trim()}'. " +
                "Ports take typed identity collections (RoleId/ProviderRoleKey), never string collections.");
        }

        // Sensitivity control: the same detection must flag the retired shape when it is reintroduced.
        var checkerPath = Path.Combine(root, KernelPorts[0].RelativePath);
        var mutant = StripCommentLines(File.ReadAllText(checkerPath))
            .Replace(
                "Task<bool> IsGrantedAsync(PermissionName permissionName);",
                "Task<bool> IsGrantedAsync(string permissionName);",
                StringComparison.Ordinal);
        Assert.True(
            StringParameterPattern.IsMatch(mutant),
            "the string-parameter scan no longer detects a reintroduced string identity signature");

        var collectionMutant = StripCommentLines(File.ReadAllText(checkerPath))
            + "\nTask<bool> IsAnyGrantedAsync(IReadOnlyCollection<string> permissionNames);"
            + "\nTask<bool> IsAnyGrantedAsync(string[] permissionNames);";
        Assert.True(
            CollectionStringParameterPattern.IsMatch(collectionMutant),
            "the collection scan no longer detects a reintroduced string-collection identity signature");

        // The resolver entrance is the positive control for the same scan over a real file.
        Assert.Matches(StringParameterPattern, StripCommentLines(ReadScannedText(root, RoleResolverFile)));
    }

    [Fact]
    public void Kernel_Sources_Do_Not_Use_Case_Insensitive_Identity_Comparisons()
    {
        var root = FindRepositoryRoot();

        var sources = new List<(string RelativePath, string Text)>();
        foreach (var (relativeRoot, pattern) in KernelSourceRoots)
        {
            var directory = Path.Combine(root, relativeRoot);
            Assert.True(Directory.Exists(directory), $"kernel source root '{relativeRoot}' is missing");

            foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/", StringComparison.Ordinal) ||
                    relative.Contains("/obj/", StringComparison.Ordinal))
                {
                    continue;
                }

                sources.Add((relative, File.ReadAllText(file)));
            }
        }

        // Coverage floor: the guard must keep observing the kernel main chain, not a shrinking corner of it.
        Assert.True(
            sources.Count >= 40,
            $"the kernel identity scan observed only {sources.Count} sources; update the roots when the kernel moves");
        foreach (var expected in ExpectedKernelFiles)
        {
            Assert.Contains(sources, source => source.RelativePath.EndsWith(expected, StringComparison.Ordinal));
        }

        var violations = FindCaseInsensitiveIdentityComparisons(sources);
        Assert.True(
            violations.Count == 0,
            "kernel sources rebuild the retired case-insensitive identity semantics " +
            "(permission/role/tenant identity comparisons must be Ordinal; canonical spelling decides identity):" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));

        // Sensitivity control: the same scanner flags the retired pattern and ignores comment lines.
        Assert.Single(FindCaseInsensitiveIdentityComparisons(
        [
            ("Synthetic.cs", "return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);"),
        ]));
        Assert.Empty(FindCaseInsensitiveIdentityComparisons(
        [
            ("Synthetic.cs", "// historical note: OrdinalIgnoreCase was retired\nreturn string.Equals(a, b, StringComparison.Ordinal);"),
        ]));
    }

    private static List<string> FindCaseInsensitiveIdentityComparisons(
        IEnumerable<(string RelativePath, string Text)> sources)
    {
        return sources
            .Where(source => StripCommentLines(source.Text).Contains("OrdinalIgnoreCase", StringComparison.Ordinal))
            .Select(source => source.RelativePath)
            .ToList();
    }

    private static string ReadScannedText(string root, string relativePath)
    {
        var path = Path.Combine(root, relativePath);
        Assert.True(File.Exists(path), $"guarded kernel file '{relativePath}' is missing; update the guard when it moves");
        return File.ReadAllText(path);
    }

    private static string StripCommentLines(string text)
    {
        var kept = text
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal));
        return string.Join('\n', kept);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CrestCreates.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root.");
    }
}
