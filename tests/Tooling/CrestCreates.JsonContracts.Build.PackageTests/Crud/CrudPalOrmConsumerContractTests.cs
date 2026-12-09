using CrestCreates.JsonContracts.Build.PackageTests.Infrastructure;
using FluentAssertions;

namespace CrestCreates.JsonContracts.Build.PackageTests.Crud;

/// <summary>
/// #197 P4 S8: the G4 "real declaration -> diagnostics -> generation" chain is exercised through an
/// ordinary MSBuild consumer that lives outside the repository. The Repository variant mirrors the
/// in-repo Feature wiring; the Package variant receives the toolchain and the analyzer from the
/// local feed while the CrestCreates framework projects stay repository references (the test proves
/// the packaged toolchain, not framework distribution).
/// </summary>
public sealed class CrudPalOrmConsumerContractTests(JsonContractBuildFixture fixture) : JsonContractContractTestBase(fixture)
{
    private const string NuGetOrgSource = "https://api.nuget.org/v3/index.json";

    private static readonly string[] s_frameworkProjects =
    [
        "src/Framework/Ddd/CrestCreates.Domain.Shared",
        "src/Framework/Ddd/CrestCreates.Domain",
        "src/Framework/Ddd/CrestCreates.Application.Contracts",
        "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions",
        "src/Framework/Infrastructure/CrestCreates.DataFilter",
        "src/Framework/Infrastructure/CrestCreates.Aop",
        "src/Framework/Infrastructure/CrestCreates.Validation",
        "src/Framework/Api/CrestCreates.DynamicApi",
        "src/Core/CrestCreates.Core.Abstractions",
        "src/Persistence/CrestCreates.Data.PalORM",
        "src/Metadata/CrestCreates.Metadata",
    ];

    private static readonly string[] s_widgetSources =
    [
        """
        using System;
        using CrestCreates.Domain.Shared.Attributes;
        using CrestCreates.Domain.Shared.Entities;
        using CrestCreates.Domain.Shared.Entities.Auditing;
        using PalORM;

        namespace CrudConsumer;

        public abstract class Entity<TId> : IEntity<TId>, IEntityIdSetter<TId>
            where TId : IEquatable<TId>
        {
            [Key(AutoIncrement = false)]
            [Column("id")]
            public TId Id { get; set; } = default!;

            void IEntityIdSetter<TId>.SetId(TId id) => Id = id;
        }

        [Table("crud_consumer_widget")]
        [Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]
        public class Widget : Entity<Guid>, IMustHaveTenant, IHasConcurrencyStamp
        {
            [Column("tenant_id")]
            public string TenantId { get; set; } = string.Empty;

            [Column("name")]
            public string Name { get; set; } = string.Empty;

            [Column("price")]
            public decimal Price { get; set; }

            [Column("concurrency_stamp")]
            public string ConcurrencyStamp { get; set; } = string.Empty;
        }
        """,
        """
        using CrestCreates.Domain.Shared.Attributes;

        namespace CrudConsumer;

        [GenerateCrudService(typeof(Widget), RoutePrefix = "/api/crud-consumer-widgets")]
        public partial class WidgetAppService
        {
        }
        """,
    ];

    private static readonly string[] s_mappinglessSources =
    [
        s_widgetSources[0].Replace("[Table(\"crud_consumer_widget\")]\n", "", StringComparison.Ordinal),
    ];

    // The provider switch flips the project-level selection *and* the entity's explicit pin (the
    // dual-source consistency check rejects a global provider that contradicts the entity
    // declaration). The pin starts at EfCore and SetQueryProvider rewrites both the project file and
    // Source0.cs so each direction stays internally consistent.
    private static readonly string[] s_switchSources =
    [
        s_widgetSources[0].Replace(
            "[Entity(OrmProvider = \"PalOrm\", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]\n",
            "[Entity(OrmProvider = \"EfCore\", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]\n",
            StringComparison.Ordinal),
        s_widgetSources[1],
    ];

    private ConsumerSpec CreateSpec(
        string transport,
        string[] sources,
        string queryProvider = "PalOrm",
        string[]? extraPackageReferences = null,
        string[]? analyzerProjectReferences = null)
    {
        var extraReferences = extraPackageReferences ?? Array.Empty<string>();
        return new(
            Transport: transport,
            SourceFiles: sources,
            ProjectReferences: s_frameworkProjects,
            AnalyzerProjectReferences: analyzerProjectReferences ?? Array.Empty<string>(),
            PackageReferences:
            [
                $"CrestCreates.PalORM.Core@{Fixture.PalOrmVersion}",
                $"CrestCreates.PalORM.SourceGen@{Fixture.PalOrmVersion}",
                .. extraReferences,
            ],
            FrameworkReferences: ["Microsoft.AspNetCore.App"],
            ExtraProperties:
            [
                $"CrestCreatesCrudQueryProvider={queryProvider}",
                "EmitCompilerGeneratedFiles=true",
            ],
            ExtraPackageSources: [Fixture.PalOrmFeedDirectory, NuGetOrgSource],
            IncludeCoreAbstractionsPackage: false,
            IsolatedPackageCache: false);
    }

    private async Task<ProjectLayout> CreateConsumerAsync(ConsumerSpec spec)
        => spec.Transport == "Package"
            ? await CreatePackageConsumerAsync(spec)
            : await CreateRepositoryConsumerAsync(spec);

    [Fact]
    public async Task Repository_transport_materializes_the_palorm_surface_and_closes_json_roots()
    {
        var spec = CreateSpec(
            "Repository",
            s_widgetSources,
            analyzerProjectReferences: ["src/Tooling/CrestCreates.CodeGenerator"]);
        var project = await CreateConsumerAsync(spec);

        var result = await BuildAsync(project);

        result.ExitCode.Should().Be(0, result.StandardError + result.StandardOutput);
        (result.StandardOutput + result.StandardError).Should().NotContain("CS8629",
            "the generated PalORM adapter must suppress its own nullable-value flow warning");

        var bundle = ReadCrudFile(project, "CrestCreates.Crud.g.cs");
        bundle.Should().Contain("IPalOrmTypedQuery<");
        bundle.Should().Contain("PalOrmFilterOperator.Equals");
        ReadCrudFile(project, "CrestCreates.Crud.inputs.json").Should().Contain("\"queryProvider\":\"PalOrm\"");

        var outputs = ReadCrudFile(project, "CrestCreates.Crud.outputs.json");
        outputs.Should().Contain("CrudConsumer.WidgetAppService");
        outputs.Should().Contain("CrudConsumer.Contracts.WidgetDto");

        // Compile order: the JSON stage collects @(Compile) after the CRUD bundle is materialized,
        // so the generated context must carry the precompiled DTO roots in the same CoreCompile.
        ReadGeneratedSource(project).Should()
            .Contain("JsonSerializable(typeof(global::CrudConsumer.Contracts.WidgetDto))");

        FindGeneratedArtifact(Path.Combine(project.ProjectDirectory, "obj", "Debug", "net11.0"), "WidgetPalOrmRepository.g.cs")
            .Should().NotBeNull("the entity generator must materialize the PalORM repository branch");
    }

    [Fact]
    public async Task Package_transport_consumer_gets_the_packed_toolchain_and_analyzer()
    {
        var spec = CreateSpec(
            "Package",
            s_widgetSources,
            extraPackageReferences: [$"CrestCreates.CodeGenerator@{Fixture.ToolchainPackageVersion}"]);
        var project = await CreateConsumerAsync(spec);

        var result = await BuildAsync(project);

        result.ExitCode.Should().Be(0, result.StandardError + result.StandardOutput);
        (result.StandardOutput + result.StandardError).Should().NotContain("CS8629",
            "the generated PalORM adapter must suppress its own nullable-value flow warning");

        // Restore must bind the run-local pack, never a stale copy from the machine cache: the
        // fixture version is unique per run, so these ids can only come from this fixture's feed.
        var assets = File.ReadAllText(Path.Combine(project.ProjectDirectory, "obj", "project.assets.json"));
        assets.Should().Contain($"CrestCreates.CodeGenerator/{Fixture.ToolchainPackageVersion}");
        assets.Should().Contain($"CrestCreates.JsonContracts.Build/{Fixture.ToolchainPackageVersion}");

        var bundle = ReadCrudFile(project, "CrestCreates.Crud.g.cs");
        bundle.Should().Contain("WhereValue(");
        bundle.Should().Contain("PalOrmFilterOperator");
        ReadGeneratedSource(project).Should()
            .Contain("JsonSerializable(typeof(global::CrudConsumer.Contracts.WidgetDto))");

        FindGeneratedArtifact(Path.Combine(project.ProjectDirectory, "obj", "Debug", "net11.0"), "WidgetPalOrmRepository.g.cs")
            .Should().NotBeNull("the packed analyzer must generate the PalORM repository branch");
    }

    [Fact]
    public async Task Unknown_query_provider_fails_with_CCCRUD009()
    {
        var spec = CreateSpec("Repository", s_widgetSources, queryProvider: "Bogus");
        var project = await CreateConsumerAsync(spec);

        var result = await BuildAsync(project);

        result.ExitCode.Should().NotBe(0);
        (result.StandardOutput + result.StandardError).Should().Contain("CCCRUD009");
    }

    [Fact]
    public async Task Missing_table_mapping_fails_with_CCCREPO003()
    {
        var spec = CreateSpec(
            "Repository",
            s_mappinglessSources,
            analyzerProjectReferences: ["src/Tooling/CrestCreates.CodeGenerator"]);
        var project = await CreateConsumerAsync(spec);

        var result = await BuildAsync(project);

        result.ExitCode.Should().NotBe(0);
        (result.StandardOutput + result.StandardError).Should().Contain("CCCREPO003");
    }

    [Fact]
    public async Task Provider_switch_rebuilds_the_bundle_in_both_directions()
    {
        var spec = CreateSpec(
            "Repository",
            s_switchSources,
            queryProvider: "EfCore",
            analyzerProjectReferences: ["src/Tooling/CrestCreates.CodeGenerator"]);
        var project = await CreateConsumerAsync(spec);

        var efBuild = await BuildAsync(project);
        efBuild.ExitCode.Should().Be(0, efBuild.StandardError + efBuild.StandardOutput);

        var efBundle = ReadCrudFile(project, "CrestCreates.Crud.g.cs");
        efBundle.Should().Contain("IQueryable<global::CrudConsumer.Widget> ApplyFilters(");
        efBundle.Should().NotContain("PalOrmFilterOperator");
        ReadCrudFile(project, "CrestCreates.Crud.inputs.json").Should().Contain("\"queryProvider\":\"EfCore\"");

        SetQueryProvider(project, "PalOrm");
        var palOrmBuild = await BuildAsync(project);
        palOrmBuild.ExitCode.Should().Be(0, palOrmBuild.StandardError + palOrmBuild.StandardOutput);

        var palOrmBundle = ReadCrudFile(project, "CrestCreates.Crud.g.cs");
        palOrmBundle.Should().Contain("PalOrmFilterOperator");
        palOrmBundle.Should().NotBe(efBundle);
        ReadCrudFile(project, "CrestCreates.Crud.inputs.json").Should().Contain("\"queryProvider\":\"PalOrm\"");

        SetQueryProvider(project, "EfCore");
        var backBuild = await BuildAsync(project);
        backBuild.ExitCode.Should().Be(0, backBuild.StandardError + backBuild.StandardOutput);

        ReadCrudFile(project, "CrestCreates.Crud.g.cs").Should().Be(efBundle,
            "provider selection must be part of the incremental fingerprint, not build order");
    }

    private static string ReadCrudFile(ProjectLayout project, string fileName)
    {
        var path = Path.Combine(project.ProjectDirectory, "obj", "Debug", "net11.0", fileName);
        return File.Exists(path) ? File.ReadAllText(path) : throw new FileNotFoundException($"CRUD artifact not found: {path}");
    }

    private static string? FindGeneratedArtifact(string directory, string fileName)
    {
        if (!Directory.Exists(directory))
            return null;
        return Directory.GetFiles(directory, fileName, SearchOption.AllDirectories).FirstOrDefault();
    }

    private static void SetQueryProvider(ProjectLayout project, string provider)
    {
        var current = File.ReadAllText(project.ProjectFile);
        var updated = current.Contains("<CrestCreatesCrudQueryProvider>PalOrm</CrestCreatesCrudQueryProvider>", StringComparison.Ordinal)
            ? current.Replace("<CrestCreatesCrudQueryProvider>PalOrm</CrestCreatesCrudQueryProvider>", $"<CrestCreatesCrudQueryProvider>{provider}</CrestCreatesCrudQueryProvider>", StringComparison.Ordinal)
            : current.Replace("<CrestCreatesCrudQueryProvider>EfCore</CrestCreatesCrudQueryProvider>", $"<CrestCreatesCrudQueryProvider>{provider}</CrestCreatesCrudQueryProvider>", StringComparison.Ordinal);
        File.WriteAllText(project.ProjectFile, updated);

        // The entity pin follows the project selection so the dual-source consistency check stays
        // strict instead of being relaxed for defaulted providers.
        var entityPath = Path.Combine(project.ProjectDirectory, "Source0.cs");
        var entity = File.ReadAllText(entityPath);
        var (from, to) = provider == "PalOrm"
            ? ("OrmProvider = \"EfCore\"", "OrmProvider = \"PalOrm\"")
            : ("OrmProvider = \"PalOrm\"", "OrmProvider = \"EfCore\"");
        File.WriteAllText(entityPath, entity.Replace(from, to, StringComparison.Ordinal));
    }
}
