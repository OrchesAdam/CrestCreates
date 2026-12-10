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
    // Rendered with PrivateAssets="all": only build-time packages (analyzers, build tasks).
    string[] PackageReferences = default!,
    // Runtime "Id@Version" entries rendered without PrivateAssets. PrivateAssets="all" makes
    // ResolvePackageAssets emit CopyToPublishDirectory=false for the library, so the assembly is
    // dropped from ResolvedFileToPublish and NativeAOT's ILC input fails with
    // "Failed to load assembly 'PalORM.Core'" at publish time. Runtime packages must stay public.
    string[] RuntimePackageReferences = default!,
    string[] FrameworkReferences = default!,
    // "Name=Value" entries written into the consumer PropertyGroup (e.g. the CRUD provider).
    string[] ExtraProperties = default!,
    // Raw MSBuild item lines written into their own ItemGroup, e.g. the external PalORM mapping
    // selection '<CrestPalOrmMapping Include="Ns.Type" Table="table" />'.
    string[] ExtraItems = default!,
    // Additional package source values (feed directory or v3 URL), e.g. third_party/palorm-feed.
    string[] ExtraPackageSources = default!,
    bool IncludeCoreAbstractionsPackage = true,
    // CRUD consumers pull full transitive framework graphs; the isolated cache would re-download
    // them on every fixture. Staleness is instead excluded by the fixture's per-run unique
    // toolchain package version (ToolchainPackageVersion), which NuGet cannot resolve from cache.
    bool IsolatedPackageCache = true);
