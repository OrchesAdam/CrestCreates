namespace CrestCreates.JsonContracts.Build.PackageTests.Infrastructure;

public sealed record ConsumerSpec(
    string Transport,
    string[] SourceFiles,
    string TargetFramework = "net11.0",
    string ImplicitUsings = "enable",
    string Nullable = "enable",
    string LangVersion = "latest",
    string ManifestAccessibility = "Internal",
    string? EarlierTarget = null,
    bool HasTestSourceGenerator = false,
    bool DuplicateImport = false,
    string ExpectedOutputMarker = "",
    string? GeneratedFile = null,
    string? InputManifest = null,
    string? GenerationStamp = null,
    string? TemporaryDirectory = null,
    // #197 P4 S8: CRUD consumers reference the same repository projects an in-repo Feature
    // consumes; paths are repository-relative so the consumer project can live outside the
    // repository while the toolchain stays package-delivered.
    string[] ProjectReferences = default!,
    string[] AnalyzerProjectReferences = default!,
    // "Id@Version" entries, matching the local feed / vendored PalORM feed versions.
    string[] PackageReferences = default!,
    string[] FrameworkReferences = default!,
    // "Name=Value" entries written into the consumer PropertyGroup (e.g. the CRUD provider).
    string[] ExtraProperties = default!,
    // Additional package source values (feed directory or v3 URL), e.g. third_party/palorm-feed.
    string[] ExtraPackageSources = default!,
    bool IncludeCoreAbstractionsPackage = true,
    // CRUD consumers pull full transitive framework graphs; the isolated cache would re-download
    // them on every fixture. Staleness is instead excluded by the fixture's per-run unique
    // toolchain package version (ToolchainPackageVersion), which NuGet cannot resolve from cache.
    bool IsolatedPackageCache = true);
