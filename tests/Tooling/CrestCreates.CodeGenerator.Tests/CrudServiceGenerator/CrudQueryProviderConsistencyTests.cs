using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// #197 P4 S-A5 (SG-I06): the provider consistency suite. The same CRUD service declaration is built
/// once per provider and the two materialized surfaces must agree on everything that defines the wire
/// contract — the accepted field/operator matrix, the bounded readers, the stable default ordering,
/// the paging/projection pipeline and every plan rejection (code and message). Only the translation
/// of a planned operation onto the query medium may differ; a provider that widens, narrows or
/// silently reorders the plan fails here.
/// </summary>
public class CrudQueryProviderConsistencyTests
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
    /// The shared scenario: every supported field kind, a nullable wrapper per family, one
    /// unsupported kind, CreationTime for the stable default ordering, and tenant/concurrency so the
    /// shared write and audit branches are part of the parity check.
    /// </summary>
    private const string EfCoreDeclarationSource = """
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

    /// <summary>The same scenario on the PalORM path: identical members, only the provider differs.</summary>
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

                [PalORM.Column("thumbnail")]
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

    private static CrudGenerationModel BuildModel(string source, string provider, string? stubs = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(source, parseOptions, "Declaration.cs") };
        if (stubs is not null)
        {
            trees.Insert(0, CSharpSyntaxTree.ParseText(stubs, parseOptions, "PalOrmStubs.cs"));
        }

        var compilation = CSharpCompilation.Create(
            "Shop.Application",
            trees,
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var result = CrudGenerationModelBuilder.Build(compilation, "Shop.Application", provider);
        result.Diagnostics.Should().BeEmpty(
            "the consistency fixture must build a clean model on both providers: "
            + string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        return result.Models.Should().ContainSingle().Subject;
    }

    private static string EmitArtifact(CrudGenerationModel model, string hintName) =>
        CrudArtifactEmitter.Emit(model).Single(artifact => artifact.HintName == hintName).Source;

    private static (CrudGenerationModel Model, string Service, string Adapter) Build(string provider) =>
        provider == CrudQueryProviders.PalOrm
            ? BuildPalOrm()
            : BuildEfCore();

    private static (CrudGenerationModel, string, string) BuildEfCore()
    {
        var model = BuildModel(EfCoreDeclarationSource, CrudQueryProviders.EfCore);
        return (model, EmitArtifact(model, "ProductAppService.g.cs"), EmitArtifact(model, "ProductTypedQueryAdapter.g.cs"));
    }

    private static (CrudGenerationModel, string, string) BuildPalOrm()
    {
        var model = BuildModel(PalOrmDeclarationSource, CrudQueryProviders.PalOrm, PalOrmStubs);
        return (model, EmitArtifact(model, "ProductAppService.g.cs"), EmitArtifact(model, "ProductTypedQueryAdapter.g.cs"));
    }

    /// <summary>The operator case labels of one field method, in emitted order.</summary>
    private static IReadOnlyList<string> OperatorCases(string adapter, string fieldName)
    {
        var match = Regex.Match(adapter, @"private static [^\n]* ApplyFilter_" + Regex.Escape(fieldName) + @"\(");
        match.Success.Should().BeTrue($"the adapter must declare the typed method of '{fieldName}'");
        var start = match.Index;
        var next = adapter.IndexOf("\n        private static ", start + match.Length, StringComparison.Ordinal);
        var section = next < 0 ? adapter[start..] : adapter[start..next];
        return Regex.Matches(section, @"case FilterOperator\.(\w+):").Select(item => item.Groups[1].Value).ToArray();
    }

    [Fact]
    public void The_same_declaration_must_build_the_same_query_plan_for_both_providers()
    {
        var ef = Build(CrudQueryProviders.EfCore);
        var palOrm = Build(CrudQueryProviders.PalOrm);

        ef.Model.QueryProvider.Should().Be(CrudQueryProviders.EfCore);
        palOrm.Model.QueryProvider.Should().Be(CrudQueryProviders.PalOrm);

        ef.Model.QueryableFields.Should().Equal(palOrm.Model.QueryableFields,
            "both providers must expose the same queryable field set");
        ef.Model.FilterableFields.Should().Equal(palOrm.Model.FilterableFields);
        ef.Model.SortableFields.Should().Equal(palOrm.Model.SortableFields);
        ef.Model.EntityHasCreationTime.Should().Be(palOrm.Model.EntityHasCreationTime);
        ef.Model.EntityHasConcurrencyStamp.Should().Be(palOrm.Model.EntityHasConcurrencyStamp,
            "the concurrency branch must be identical on both providers");
        ef.Model.EntityHasTenantId.Should().Be(palOrm.Model.EntityHasTenantId,
            "the tenant branches must be identical on both providers");

        foreach (var efField in ef.Model.ReadFields)
        {
            var palOrmField = palOrm.Model.ReadFields.Single(field => field.Name == efField.Name);
            palOrmField.Kind.Should().Be(efField.Kind, $"field '{efField.Name}' keeps its frozen static kind");
            palOrmField.IsNullable.Should().Be(efField.IsNullable);
            palOrmField.EnumTypeDisplay.Should().Be(efField.EnumTypeDisplay);
        }
    }

    [Fact]
    public void Adapters_must_accept_the_same_field_and_operator_matrix()
    {
        var ef = Build(CrudQueryProviders.EfCore);
        var palOrm = Build(CrudQueryProviders.PalOrm);

        foreach (var field in ef.Model.FilterableFields)
        {
            if (field == "Thumbnail")
            {
                continue;
            }

            OperatorCases(palOrm.Adapter, field).Should().Equal(
                OperatorCases(ef.Adapter, field),
                $"field '{field}' must accept the same operators in the same order on both providers");
        }

        // The unsupported kind is filterable nowhere on either provider.
        ef.Adapter.Should().NotContain("ApplyFilter_Thumbnail");
        palOrm.Adapter.Should().NotContain("ApplyFilter_Thumbnail");
        ef.Adapter.Should().NotContain("case \"Thumbnail\"");
        palOrm.Adapter.Should().NotContain("case \"Thumbnail\"");

        // Same bounded readers and same-kind array element types.
        string[] readers =
        [
            "FilterValueReader.ReadString(filter.Value, filter.Field)",
            "FilterValueReader.ReadBool(filter.Value, filter.Field)",
            "FilterValueReader.ReadInt32(filter.Value, filter.Field)",
            "FilterValueReader.ReadInt64(filter.Value, filter.Field)",
            "FilterValueReader.ReadDecimal(filter.Value, filter.Field)",
            "FilterValueReader.ReadDouble(filter.Value, filter.Field)",
            "FilterValueReader.ReadGuid(filter.Value, filter.Field)",
            "FilterValueReader.ReadDateTime(filter.Value, filter.Field)",
            "FilterValueReader.ReadEnum<global::Shop.Domain.Entities.ProductStatus>(filter.Value, filter.Field)",
            "FilterValueReader.ReadArray<global::System.Guid>(filter.Value, filter.Field, FilterValueReader.ReadGuid)",
            "FilterValueReader.ReadArray<global::Shop.Domain.Entities.ProductStatus>(filter.Value, filter.Field, "
                + "FilterValueReader.ReadEnum<global::Shop.Domain.Entities.ProductStatus>)",
        ];
        foreach (var reader in readers)
        {
            ef.Adapter.Should().Contain(reader);
            palOrm.Adapter.Should().Contain(reader);
        }
    }

    [Fact]
    public void Adapters_must_reject_the_same_plans_with_the_same_codes_and_messages()
    {
        var ef = Build(CrudQueryProviders.EfCore);
        var palOrm = Build(CrudQueryProviders.PalOrm);

        string[] messages =
        [
            "\"Filter descriptors of Product must not be null.\"",
            "\"Filter field '\" + filter.Field + \"' is not filterable on Product by the generated query adapter.\"",
            "\"Filter operator '\" + filter.Operator + \"' is not supported for field '\" + filter.Field + \"' of Product.\"",
            "\"Sort descriptors of Product must not be null.\"",
            "\"Sort field '\" + sort.Field + \"' with direction '\" + sort.Direction + \"' is not supported by the "
                + "generated Product query adapter.\"",
        ];
        string[] codes =
        [
            "\"Crest.Crud.InvalidFilterField\"",
            "\"Crest.Crud.UnsupportedFilterOperator\"",
            "\"Crest.Crud.InvalidSortField\"",
        ];
        foreach (var adapter in new[] { ef.Adapter, palOrm.Adapter })
        {
            foreach (var message in messages)
            {
                adapter.Should().Contain(message, "plan rejections are the same authority on both providers");
            }

            foreach (var code in codes)
            {
                adapter.Should().Contain(code);
            }

            adapter.Should().Contain("throw new QueryPlanException(");
            adapter.Should().NotContain("QueryExecutor",
                "no provider may fall back to the reflective query executor");
        }
    }

    [Fact]
    public void Adapters_and_services_must_share_ordering_paging_projection_and_write_semantics()
    {
        var ef = Build(CrudQueryProviders.EfCore);
        var palOrm = Build(CrudQueryProviders.PalOrm);

        string[] adapterParity =
        [
            "return query.OrderByDescending(entity => entity.CreationTime).ThenByDescending(entity => entity.Id);",
            "Skip(input.GetSkipCount()).Take(input.PageSize)",
            "return new PagedResultDto<global::Shop.Application.Products.Contracts.ProductDto>("
                + "dtos, totalCount, input.PageIndex, input.PageSize);",
            "global::Shop.Application.Products.Mappings.ProductObjectMappings.ToTarget(entity)",
        ];
        foreach (var adapter in new[] { ef.Adapter, palOrm.Adapter })
        {
            foreach (var fragment in adapterParity)
            {
                adapter.Should().Contain(fragment, "the search pipeline is provider-independent");
            }

            adapter.Should().Contain("case \"Price\" when sort.Direction == SortDirection.Descending:");
            adapter.Should().Contain("case \"Name\" when sort.Direction == SortDirection.Ascending:");
        }

        // The write path, audit stamps, ownership and hooks are the neutral skeleton: both services
        // must carry the same statements.
        string[] serviceParity =
        [
            "[UnitOfWorkMo]",
            "await CheckPermissionAsync(",
            "await SetCreationAuditPropertiesAsync(entity);",
            "await SetModificationAuditPropertiesAsync(entity);",
            "await ValidateDataOwnershipAsync(entity);",
            "await Repository.InsertAsync(entity, cancellationToken);",
            "await Repository.UpdateAsync(entity, cancellationToken);",
            "if (string.IsNullOrWhiteSpace(expectedStamp))",
            "throw new CrestPreconditionRequiredException(\"Product\", id);",
            "await Repository.DeleteAsync(id, expectedStamp!, cancellationToken);",
            "audited.CreationTime = DateTime.UtcNow;",
            "audited.LastModificationTime = DateTime.UtcNow;",
            "protected virtual async Task<IQueryable<global::Shop.Domain.Entities.Product>>",
            "#region Extension Hooks",
        ];
        foreach (var service in new[] { ef.Service, palOrm.Service })
        {
            foreach (var fragment in serviceParity)
            {
                service.Should().Contain(fragment, "the write/audit/ownership surface is provider-independent");
            }
        }

        // The list-query hook is the one read-path extension point; it is parameterized over the
        // provider's query medium instead of re-forking the service body.
        ef.Service.Should().Contain(
            "protected virtual Task<IQueryable<global::Shop.Domain.Entities.Product>> ConfigureListQueryAsync(");
        palOrm.Service.Should().Contain(
            "protected virtual Task<IPalOrmTypedQuery<global::Shop.Domain.Entities.Product>> ConfigureListQueryAsync(");

        // Only the read translation differs; both services still route the search through the
        // generated typed adapter.
        ef.Service.Should().Contain(".Execute(query, input);");
        palOrm.Service.Should().Contain(".ExecuteAsync(query, input, cancellationToken);");
        ef.Service.Should().NotContain("PalOrmFilterOperator");
        palOrm.Service.Should().NotContain("Repository.GetQueryable()");
        palOrm.Service.Should().NotContain("query = await ApplyDataPermissionFilterAsync(query);");
    }
}
