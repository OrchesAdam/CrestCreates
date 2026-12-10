using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// #197 P4 S5: the typed query adapter and the service implementation fork on the configured query
/// provider. The EF artifacts keep a checked-in byte baseline (<c>CREST_UPDATE_CRUD_GOLDEN=1</c>
/// regenerates it); the PalORM artifacts are asserted line-exact: the value-first typed seam (no
/// IQueryable, no expression translation), the same plan rejections, the same default ordering and
/// paging bounds, and the service that never applies the data-permission filter a second time.
/// </summary>
public class CrudTypedQueryAdapterPalOrmTests
{
    private const string PalOrmStubs = """
        namespace PalORM
        {
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class TableAttribute : System.Attribute
            {
                public TableAttribute(string name) { Name = name; }
                public string Name { get; }
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class KeyAttribute : System.Attribute
            {
                public bool AutoIncrement { get; init; } = true;
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class ColumnAttribute : System.Attribute
            {
                public ColumnAttribute(string name) { Name = name; }
                public string Name { get; }
                public StoreAs StoreAs { get; init; }
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class NotMappedAttribute : System.Attribute { }

            public enum StoreAs { Default, AsInt32, AsInt64, AsString }
        }
        """;

    /// <summary>
    /// The EF byte baseline declaration: tenant, concurrency stamp and every supported field kind,
    /// so every conditional service branch (stamp delete, tenant audit) and the whole adapter matrix
    /// are frozen in the goldens.
    /// </summary>
    private const string GoldenDeclarationSource = """
        using System;
        using CrestCreates.Domain.Shared.Attributes;
        using CrestCreates.Domain.Shared.Entities.Auditing;

        namespace Shop.Domain.Entities
        {
            public enum ProductStatus
            {
                Draft = 0,
                Active = 1,
                Retired = 2,
            }

            [Entity(CrudExposure = CrudExposure.Full)]
            public class Product : IMustHaveTenant, IHasConcurrencyStamp
            {
                public Guid Id { get; set; }
                public DateTime CreationTime { get; set; }
                public string TenantId { get; set; } = string.Empty;
                public string ConcurrencyStamp { get; set; } = string.Empty;
                public string Name { get; set; } = string.Empty;
                public string? Description { get; set; }
                public decimal Price { get; set; }
                public decimal? Discount { get; set; }
                public int Stock { get; set; }
                public long Views { get; set; }
                public double Weight { get; set; }
                public bool IsActive { get; set; }
                public Guid? OwnerId { get; set; }
                public ProductStatus Status { get; set; }
                public ProductStatus? LastStatus { get; set; }
                public byte[] Thumbnail { get; set; } = Array.Empty<byte>();
            }
        }

        namespace Shop.Application.Products
        {
            [GenerateCrudService(typeof(Shop.Domain.Entities.Product), RoutePrefix = "/api/products")]
            public partial class ProductAppService
            {
            }
        }
        """;

    /// <summary>
    /// The PalORM declaration: an authored mapping (table/key/columns) over the same kinds. The
    /// nullable value-type members prove the emitted selectors keep the bare member access inside a
    /// cast, so the seam's static column resolution still sees the mapped property.
    /// </summary>
    private const string PalOrmDeclarationSource = """
        using System;
        using CrestCreates.Domain.Shared.Attributes;
        using CrestCreates.Domain.Shared.Entities.Auditing;

        namespace Shop.Domain.Entities
        {
            public enum ProductStatus
            {
                Draft = 0,
                Active = 1,
                Retired = 2,
            }

            [PalORM.Table("products")]
            [Entity(OrmProvider = "PalOrm", CrudExposure = CrudExposure.Full)]
            public class Product : IMustHaveTenant, IHasConcurrencyStamp
            {
                [PalORM.Key(AutoIncrement = false)]
                [PalORM.Column("id")]
                public Guid Id { get; set; }

                [PalORM.Column("creation_time")]
                public DateTime CreationTime { get; set; }

                [PalORM.Column("tenant_id")]
                public string TenantId { get; set; } = string.Empty;

                [PalORM.Column("concurrency_stamp")]
                public string ConcurrencyStamp { get; set; } = string.Empty;

                [PalORM.Column("name")]
                public string Name { get; set; } = string.Empty;

                [PalORM.Column("description")]
                public string? Description { get; set; }

                [PalORM.Column("price")]
                public decimal Price { get; set; }

                [PalORM.Column("discount")]
                public decimal? Discount { get; set; }

                [PalORM.Column("stock")]
                public int Stock { get; set; }

                [PalORM.Column("views")]
                public long Views { get; set; }

                [PalORM.Column("weight")]
                public double Weight { get; set; }

                [PalORM.Column("is_active")]
                public bool IsActive { get; set; }

                [PalORM.Column("owner_id")]
                public Guid? OwnerId { get; set; }

                [PalORM.Column("status")]
                public ProductStatus Status { get; set; }

                [PalORM.Column("last_status")]
                public ProductStatus? LastStatus { get; set; }
            }
        }

        namespace Shop.Application.Products
        {
            [GenerateCrudService(typeof(Shop.Domain.Entities.Product), RoutePrefix = "/api/products")]
            public partial class ProductAppService
            {
            }
        }
        """;

    private static readonly string[] DeclaredReferenceNames =
    [
        "System.Runtime",
        "netstandard",
        "System.Collections",
        "System.Collections.Concurrent",
        "System.Linq",
        "System.Linq.Expressions",
        "System.Linq.Queryable",
        "System.Threading.Tasks",
        "System.ComponentModel",
        "System.ComponentModel.Annotations",
        "System.Text.Json",
        "System.Text.Encodings.Web",
        "CrestCreates.Domain",
        "CrestCreates.Authorization.Abstractions",
        "CrestCreates.Application.Contracts",
        "CrestCreates.Core.Abstractions",
        "CrestCreates.DynamicApi",
        "CrestCreates.DynamicApi.Abstractions",
        "CrestCreates.Capability.Abstractions",
        "CrestCreates.Metadata.Abstractions",
        "CrestCreates.Schema.Abstractions",
        "CrestCreates.Validation",
        "CrestCreates.Aop",
        "CrestCreates.Aop.Abstractions",
        "Microsoft.AspNetCore.Http",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.AspNetCore.Mvc.Core",
        "Rougamo",
    ];

    private static IReadOnlyList<MetadataReference> ClosureReferences()
    {
        var referencePaths = new List<string> { typeof(object).Assembly.Location };
        referencePaths.Add(typeof(GenerateCrudServiceAttribute).Assembly.Location);
        foreach (var referenceName in DeclaredReferenceNames)
        {
            try
            {
                referencePaths.Add(System.Reflection.Assembly.Load(referenceName).Location);
            }
            catch (Exception)
            {
                // Optional reference unavailable in this harness: only the present closure is promised.
            }
        }

        referencePaths.AddRange(CrudConsumerFrameworkClosure.SharedFrameworkAssemblies());
        return referencePaths
            .Distinct()
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    private static readonly IReadOnlyList<MetadataReference> References = ClosureReferences();

    private static CrudGenerationModel BuildModel(
        string source,
        string provider = CrudQueryProviders.EfCore,
        string? stubs = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>
        {
            CSharpSyntaxTree.ParseText(source, parseOptions, "Declaration.cs"),
        };
        if (stubs is not null)
        {
            trees.Insert(0, CSharpSyntaxTree.ParseText(stubs, parseOptions, "PalOrmStubs.cs"));
        }

        var compilation = CSharpCompilation.Create(
            "Shop.Application",
            trees,
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        var result = CrudGenerationModelBuilder.Build(compilation, "Shop.Application", provider);
        result.Diagnostics.Should().BeEmpty(
            "the fixture declarations must build a clean model: "
            + string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        return result.Models.Should().ContainSingle().Subject;
    }

    private static string EmitArtifact(CrudGenerationModel model, string hintName) =>
        CrudArtifactEmitter.Emit(model).Single(artifact => artifact.HintName == hintName).Source;

    private static void AssertPrecededByUnitOfWorkFrame(string source, string methodSignatureFragment)
    {
        var index = source.IndexOf(methodSignatureFragment, StringComparison.Ordinal);
        index.Should().BeGreaterThan(-1, $"'{methodSignatureFragment}' must be emitted");
        var declarationStart = source.LastIndexOf('\n', index) + 1;
        var attributeEnd = declarationStart - 1;
        var attributeStart = attributeEnd > 0 ? source.LastIndexOf('\n', attributeEnd - 1) + 1 : 0;
        source[attributeStart..attributeEnd].Trim().Should().Be("[UnitOfWorkMo]",
            $"the PalORM read '{methodSignatureFragment}' must open its own unit-of-work frame");
    }

    [Fact]
    public void EfCore_emitter_output_must_match_the_checked_in_byte_baselines()
    {
        var model = BuildModel(GoldenDeclarationSource);
        model.QueryProvider.Should().Be("EfCore", "the unchanged default path stays the golden baseline");

        var artifacts = CrudArtifactEmitter.Emit(model);
        AssertGolden(
            "ProductAppService.efcore.golden.txt",
            artifacts.Single(artifact => artifact.HintName == "ProductAppService.g.cs").Source);
        AssertGolden(
            "ProductTypedQueryAdapter.efcore.golden.txt",
            artifacts.Single(artifact => artifact.HintName == "ProductTypedQueryAdapter.g.cs").Source);
    }

    [Fact]
    public void PalOrm_adapter_must_emit_the_value_first_async_typed_surface()
    {
        var model = BuildModel(PalOrmDeclarationSource, CrudQueryProviders.PalOrm, PalOrmStubs);
        model.QueryProvider.Should().Be("PalOrm");

        var adapter = EmitArtifact(model, "ProductTypedQueryAdapter.g.cs");

        // The async, value-first execution shape over the public typed seam.
        adapter.Should().Contain("using CrestCreates.Data.PalORM.Query;");
        adapter.Should().Contain(
            "public static async Task<PagedResultDto<global::Shop.Application.Products.Contracts.ProductDto>> ExecuteAsync(");
        adapter.Should().Contain("    IPalOrmTypedQuery<global::Shop.Domain.Entities.Product> query,");
        adapter.Should().Contain("    CancellationToken cancellationToken = default)");
        adapter.Should().Contain("query = ApplyFilters(query, input.Filters);");
        adapter.Should().Contain("var ordered = ApplySorts(query, input.Sorts);");
        adapter.Should().Contain("var totalCount = await ordered.CountAsync(cancellationToken);");
        adapter.Should().Contain(
            "var entities = await ordered.Skip(input.GetSkipCount()).Take(input.PageSize).ToListAsync(cancellationToken);");
        adapter.Should().Contain(
            "return new PagedResultDto<global::Shop.Application.Products.Contracts.ProductDto>("
            + "dtos, totalCount, input.PageIndex, input.PageSize);");

        // Same stable default ordering as the EF variant.
        adapter.Should().Contain(
            "return query.OrderByDescending(entity => entity.CreationTime).ThenByDescending(entity => entity.Id);");

        // The operator matrix is emitted as seam calls; values never enter an expression tree.
        string[] requiredCalls =
        [
            "return query.WhereValue(entity => entity.Name, PalOrmFilterOperator.Equals, value);",
            "return query.WhereValue(entity => entity.Name, PalOrmFilterOperator.NotEquals, value);",
            "return query.WhereValue(entity => entity.Name, PalOrmFilterOperator.Contains, value);",
            "return query.WhereValue(entity => entity.Name, PalOrmFilterOperator.StartsWith, value);",
            "return query.WhereValue(entity => entity.Name, PalOrmFilterOperator.EndsWith, value);",
            "return query.WhereValue(entity => entity.Stock, PalOrmFilterOperator.GreaterThan, value);",
            "return query.WhereValue(entity => entity.Price, PalOrmFilterOperator.LessThanOrEqual, value);",
            "return query.WhereValue(entity => entity.Status, PalOrmFilterOperator.Equals, value);",
            "return query.WhereValue(entity => entity.IsActive, PalOrmFilterOperator.NotEquals, value);",
            "return query.WhereValue(entity => (global::System.Guid)entity.OwnerId, PalOrmFilterOperator.Equals, value);",
            "return query.WhereValue(entity => (global::Shop.Domain.Entities.ProductStatus)entity.LastStatus, "
            + "PalOrmFilterOperator.NotEquals, value);",
            "return query.WhereValues(entity => entity.Name, PalOrmFilterOperator.In, values);",
            "return query.WhereValues(entity => (global::System.Guid)entity.OwnerId, PalOrmFilterOperator.NotIn, values);",
            "return query.WhereNull(entity => entity.Description, true);",
            "return query.WhereNull(entity => entity.Description, false);",
            "return query.WhereNull(entity => (global::Shop.Domain.Entities.ProductStatus)entity.LastStatus, true);",
        ];
        foreach (var call in requiredCalls)
        {
            adapter.Should().Contain(call, "the PalORM matrix must route every operator through the typed seam");
        }

        // Sorts are static member selectors over the builder, never re-entering LINQ.
        adapter.Should().Contain("case \"Price\" when sort.Direction == SortDirection.Descending:");
        adapter.Should().Contain("return query.OrderBy(entity => entity.Name);");
        adapter.Should().Contain("return query.OrderByDescending(entity => entity.Price);");

        // The plan rejections keep the exact codes and the QueryPlanException type.
        adapter.Should().Contain("\"Crest.Crud.InvalidFilterField\"");
        adapter.Should().Contain("\"Crest.Crud.UnsupportedFilterOperator\"");
        adapter.Should().Contain("\"Crest.Crud.InvalidSortField\"");
        adapter.Should().Contain("throw new QueryPlanException(");

        // The PalORM variant is the seam, full stop: no IQueryable and no reflective executor.
        adapter.Should().NotContain("IQueryable<");
        adapter.Should().NotContain("QueryExecutor");
    }

    [Fact]
    public void PalOrm_service_must_read_through_the_typed_seam_and_skip_the_duplicate_data_permission_filter()
    {
        var model = BuildModel(PalOrmDeclarationSource, CrudQueryProviders.PalOrm, PalOrmStubs);

        var service = EmitArtifact(model, "ProductAppService.g.cs");

        service.Should().Contain("using CrestCreates.Data.PalORM.Query;");

        // The fail-closed typed query entry point.
        service.Should().Contain(
            "private IPalOrmTypedQuery<global::Shop.Domain.Entities.Product> CreateTypedQuery()");
        service.Should().Contain(
            "if (Repository is IPalOrmQuerySource<global::Shop.Domain.Entities.Product> source)");
        service.Should().Contain("return source.CreateTypedQuery();");
        service.Should().Contain(
            "The PalORM CRUD service requires a repository implementing IPalOrmQuerySource<Product>;");

        // GetById: a value-first id predicate over the enforced query, no closure predicate.
        service.Should().Contain(
            "var entity = await query.WhereValue(item => item.Id, PalOrmFilterOperator.Equals, id)"
            + ".FirstOrDefaultAsync(cancellationToken);");
        service.Should().Contain("await ValidateDataOwnershipAsync(entity);");

        // GetList: the enforced predicates live in the typed query; the adapter executes async.
        service.Should().Contain("var query = CreateTypedQuery();");
        service.Should().Contain("query = await ConfigureListQueryAsync(query, input, cancellationToken);");
        service.Should().Contain(
            "return await global::Shop.Application.Products.ProductTypedQueryAdapter"
            + ".ExecuteAsync(query, input, cancellationToken);");

        // The extension hook is parameterized over the typed query.
        service.Should().Contain(
            "protected virtual Task<IPalOrmTypedQuery<global::Shop.Domain.Entities.Product>> ConfigureListQueryAsync(");
        service.Should().Contain("Task.FromResult(query);");

        // The EF-shaped read surface must not appear on the PalORM path: no raw IQueryable access
        // and no second data-permission application (the repository already enforced it).
        service.Should().NotContain("Repository.GetQueryable()");
        service.Should().NotContain("query = await ApplyDataPermissionFilterAsync(query);");
        service.Should().Contain("ApplyDataPermissionFilterAsync",
            "the protected helper stays emitted as extension surface even though the fork never calls it");

        // The typed seam resolves through the repository's active session: both reads must own
        // their [UnitOfWorkMo] frame so an un-scoped GET never depends on the host opening one.
        AssertPrecededByUnitOfWorkFrame(service, "GetByIdAsync(");
        AssertPrecededByUnitOfWorkFrame(service, "GetListAsync(");

        // The write path, audit stamps, ownership checks and the UoW frame are untouched.
        service.Should().Contain("[UnitOfWorkMo]");
        service.Should().Contain("await Repository.InsertAsync(entity, cancellationToken);");
        service.Should().Contain("await Repository.UpdateAsync(entity, cancellationToken);");
        service.Should().Contain("await Repository.DeleteAsync(id, expectedStamp!, cancellationToken);");
    }

    /// <summary>
    /// Byte baseline of one artifact: compared verbatim (line endings normalized) against the
    /// checked-in golden. Set <c>CREST_UPDATE_CRUD_GOLDEN=1</c> to regenerate the goldens; any other
    /// change to the EF emission — intended or not — fails here until the golden is updated
    /// deliberately.
    /// </summary>
    private static void AssertGolden(string fileName, string actual)
    {
        var path = Path.Combine(BaselinesDirectory(), fileName);
        if (Environment.GetEnvironmentVariable("CREST_UPDATE_CRUD_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
        }

        File.Exists(path).Should().BeTrue(
            $"the checked-in golden '{fileName}' must exist under tests/Tooling/CrestCreates.CodeGenerator.Tests/"
            + "CrudServiceGenerator/Baselines; regenerate it with CREST_UPDATE_CRUD_GOLDEN=1 only for an "
            + "intended EF emission change");
        var expected = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        actual.Replace("\r\n", "\n", StringComparison.Ordinal).Should().Be(
            expected,
            "the EF emitter output is a byte baseline: the provider fork must not touch the EfCore path");
    }

    private static string BaselinesDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CrestCreates.slnx")))
            {
                return Path.Combine(
                    directory.FullName,
                    "tests", "Tooling", "CrestCreates.CodeGenerator.Tests", "CrudServiceGenerator", "Baselines");
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
