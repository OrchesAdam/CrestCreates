using System;
using System.Collections.Generic;
using System.Linq;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// #197 P4 S4: the CRUD model carries the configured query provider and, in PalORM mode, validates the
/// authored mapping contract the typed adapter depends on. Every violation is CCCRUD009 and no model is
/// produced — the builder never emits a half-valid PalORM surface.
/// </summary>
public class CrudQueryProviderModelTests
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

    private const string ServiceDeclaration = """
        namespace Shop.Application.Products
        {
            [CrestCreates.Domain.Shared.Attributes.GenerateCrudService(
                typeof(Shop.Domain.Entities.Product), RoutePrefix = "/api/products")]
            public partial class ProductAppService
            {
            }
        }
        """;

    /// <summary>
    /// A plain, fully valid PalORM mapping: [Table], one writable [Key], a tenant column. The entity
    /// grants explicit CRUD exposure (S-A4 dual authorization) and pins the PalORM provider so the
    /// contract tests reach the provider rules instead of stopping at the exposure or mismatch gate.
    /// </summary>
    private static string ValidEntity(
        string entityAttributes = "[CrestCreates.Domain.Shared.Attributes.Entity(OrmProvider = \"PalOrm\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]",
        string extraMembers = "") => $$"""
        using System;
        using CrestCreates.Domain.Shared.Entities.Auditing;

        namespace Shop.Domain.Entities
        {
            {{entityAttributes}}
            public class Product : IMustHaveTenant
            {
                [PalORM.Key(AutoIncrement = false)]
                [PalORM.Column("id")]
                public Guid Id { get; set; }

                [PalORM.Column("name")]
                public string Name { get; set; } = string.Empty;

                [PalORM.Column("tenant_id")]
                public string TenantId { get; set; } = string.Empty;
        {{extraMembers}}
            }
        }

        {{ServiceDeclaration}}
        """;

    private static readonly string[] DeclaredReferenceNames =
    [
        "System.Runtime",
        "netstandard",
        "System.Collections",
        "System.Collections.Concurrent",
        "System.Linq",
        "System.Linq.Expressions",
        "System.Threading.Tasks",
        "System.ComponentModel",
        "System.ComponentModel.Annotations",
        "System.Text.Json",
        "CrestCreates.Domain",
        "CrestCreates.Authorization.Abstractions",
        "CrestCreates.Application.Contracts",
        "CrestCreates.Core.Abstractions",
        "CrestCreates.DynamicApi",
        "CrestCreates.DynamicApi.Abstractions",
        "CrestCreates.Capability.Abstractions",
        "CrestCreates.Metadata.Abstractions",
        "CrestCreates.Validation",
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
                // Optional reference unavailable in this harness: the same closure rule as the
                // existing formal-declaration baselines.
            }
        }

        referencePaths.AddRange(CrudConsumerFrameworkClosure.SharedFrameworkAssemblies());
        return referencePaths
            .Distinct()
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    private static readonly IReadOnlyList<MetadataReference> References = ClosureReferences();

    private static CrudModelBuildResult Build(string source, string provider)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "Shop.Application",
            [
                CSharpSyntaxTree.ParseText(PalOrmStubs, parseOptions, "PalOrmStubs.cs"),
                CSharpSyntaxTree.ParseText(source, parseOptions, "Declaration.cs"),
            ],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        return CrudGenerationModelBuilder.Build(compilation, "Shop.Application", provider);
    }

    private static void AssertRejected(CrudModelBuildResult result, string messageFragment, string? because = null)
    {
        result.Models.Should().BeEmpty("a rejected PalORM contract must not produce a partial model");
        result.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Id == CrudDiagnosticIds.QueryProviderUnsupported
                          && diagnostic.Message.Contains(messageFragment, StringComparison.Ordinal),
            (because ?? "CCCRUD009 must name the violated contract") + "; got: "
            + string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
    }

    [Fact]
    public void EfCore_is_the_default_provider_and_is_recorded_on_the_model()
    {
        // No OrmProvider pin: the entity-repository default must be EfCore in an EF project.
        var efEntity = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");
        var result = Build(efEntity, CrudQueryProviders.EfCore);

        result.Diagnostics.Should().BeEmpty(
            string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        var model = result.Models.Should().ContainSingle().Subject;
        model.QueryProvider.Should().Be("EfCore", "the EF adapter is the untouched default path");

        var defaulted = CrudGenerationModelBuilder.Build(
            CSharpCompilation.Create(
                "Shop.Application",
                [CSharpSyntaxTree.ParseText(efEntity)],
                References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
            "Shop.Application");
        defaulted.Models.Should().ContainSingle().Which.QueryProvider.Should().Be("EfCore",
            "an absent provider argument must fall back to EfCore, never to PalORM");
    }

    [Fact]
    public void An_unknown_provider_fails_closed_with_CCCRUD009()
    {
        var result = Build(ValidEntity(), "Dapper");

        result.Models.Should().BeEmpty("an unknown provider must not fall back to a default adapter");
        result.Diagnostics.Should().ContainSingle();
        result.Diagnostics[0].Id.Should().Be(CrudDiagnosticIds.QueryProviderUnsupported);
        result.Diagnostics[0].Message.Should().Contain("Unsupported CRUD query provider 'Dapper'");
    }

    [Fact]
    public void A_valid_authored_mapping_builds_a_PalOrm_model()
    {
        var result = Build(ValidEntity(), CrudQueryProviders.PalOrm);

        result.Diagnostics.Should().BeEmpty(
            string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        var model = result.Models.Should().ContainSingle().Subject;
        model.QueryProvider.Should().Be("PalOrm");
        model.QueryableFields.Should().Contain("Name",
            "a plain [Column] field stays filterable/sortable in the PalORM adapter");
    }

    [Fact]
    public void PalOrm_requires_the_authored_table_annotation()
    {
        var result = Build(ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(OrmProvider = \"PalOrm\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        // no [Table]"), CrudQueryProviders.PalOrm);

        AssertRejected(result, "no authored PalORM [Table] annotation");
    }

    [Fact]
    public void PalOrm_requires_exactly_one_key()
    {
        var withoutKey = ValidEntity().Replace("[PalORM.Key(AutoIncrement = false)]", "// no [Key]");
        AssertRejected(
            Build(withoutKey, CrudQueryProviders.PalOrm),
            "exactly one PalORM [Key]");

        var twoKeys = ValidEntity(extraMembers: """
                [PalORM.Key(AutoIncrement = false)]
                [PalORM.Column("code")]
                public string Code { get; set; } = string.Empty;
        """);
        AssertRejected(
            Build(twoKeys, CrudQueryProviders.PalOrm),
            "found 2");
    }

    [Fact]
    public void PalOrm_rejects_an_init_only_key_setter()
    {
        var source = ValidEntity().Replace(
            "public Guid Id { get; set; }",
            "public Guid Id { get; init; }");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "must have a non-init public setter");
    }

    [Fact]
    public void PalOrm_requires_a_mapped_non_nullable_tenant_column()
    {
        var unmapped = ValidEntity().Replace(
            """[PalORM.Column("tenant_id")]""",
            "[PalORM.NotMapped]");
        AssertRejected(
            Build(unmapped, CrudQueryProviders.PalOrm),
            "no mapped PalORM TenantId column");

        var nullable = ValidEntity().Replace(
            "public string TenantId { get; set; }",
            "public string? TenantId { get; set; }");
        AssertRejected(
            Build(nullable, CrudQueryProviders.PalOrm),
            "must not be nullable");
    }

    [Fact]
    public void PalOrm_rejects_filter_or_sort_fields_that_are_not_mapped_columns()
    {
        var source = ValidEntity().Replace(
            """[PalORM.Column("name")]""",
            "[PalORM.NotMapped]");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "'Name' is not a mapped PalORM column");
    }

    [Fact]
    public void PalOrm_rejects_init_only_mapped_filter_fields()
    {
        var source = ValidEntity(extraMembers: """
                [PalORM.Column("code")]
                public string Code { get; init; } = "x";
        """);

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "has no non-init public setter",
            "the repository generator requires a writable mapped column");
    }

    [Fact]
    public void PalOrm_rejects_incompatible_enum_storage_overrides()
    {
        var source = ValidEntity(extraMembers: """
                [PalORM.Column("status", StoreAs = PalORM.StoreAs.AsInt32)]
                public ProductStatus Status { get; set; }
        """).Replace(
            "namespace Shop.Domain.Entities",
            "namespace Shop.Domain.Entities\n{\n    public enum ProductStatus { Draft, Active }\n}\n\nnamespace Shop.Domain.Entities");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "overrides PalORM enum storage");
    }

    [Fact]
    public void PalOrm_accepts_the_text_storage_override()
    {
        var source = ValidEntity(extraMembers: """
                [PalORM.Column("status", StoreAs = PalORM.StoreAs.AsString)]
                public ProductStatus Status { get; set; }
        """).Replace(
            "namespace Shop.Domain.Entities",
            "namespace Shop.Domain.Entities\n{\n    public enum ProductStatus { Draft, Active }\n}\n\nnamespace Shop.Domain.Entities");

        var result = Build(source, CrudQueryProviders.PalOrm);

        result.Diagnostics.Should().BeEmpty(
            "explicit text storage is the CRUD contract's own enum storage: "
            + string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        result.Models.Should().ContainSingle();
    }

    [Fact]
    public void PalOrm_rejects_aliased_enum_members_in_filter_or_sort_fields()
    {
        var source = ValidEntity(extraMembers: """
                [PalORM.Column("status")]
                public ProductStatus Status { get; set; }
        """).Replace(
            "namespace Shop.Domain.Entities",
            "namespace Shop.Domain.Entities\n{\n    public enum ProductStatus { Active = 1, Enabled = 1 }\n}\n\nnamespace Shop.Domain.Entities");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "aliased member values");
    }

    [Fact]
    public void Entity_OrmProvider_must_match_the_project_query_provider()
    {
        var efProjectWithPalOrmEntity = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(OrmProvider = \"PalOrm\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");
        AssertRejected(
            Build(efProjectWithPalOrmEntity, CrudQueryProviders.EfCore),
            "declares [Entity(OrmProvider = \"PalOrm\")] but the project CRUD query provider is 'EfCore'");

        var palOrmProjectWithEfEntity = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(OrmProvider = \"EfCore\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");
        AssertRejected(
            Build(palOrmProjectWithEfEntity, CrudQueryProviders.PalOrm),
            "declares [Entity(OrmProvider = \"EfCore\")] but the project CRUD query provider is 'PalOrm'");

        var palOrmProjectWithDefaultedEntity = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(GeneratePermissions = false, CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");
        AssertRejected(
            Build(palOrmProjectWithDefaultedEntity, CrudQueryProviders.PalOrm),
            "declares [Entity(OrmProvider = \"EfCore\")]",
            "an absent OrmProvider means the entity-repository default EfCore, not the project provider");
    }

    [Fact]
    public void Matching_entity_and_project_providers_build_the_model()
    {
        var source = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(OrmProvider = \"PalOrm\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");

        var result = Build(source, CrudQueryProviders.PalOrm);

        result.Diagnostics.Should().BeEmpty(
            string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        result.Models.Should().ContainSingle().Which.QueryProvider.Should().Be("PalOrm");
    }

    [Fact]
    public void PalOrm_rejects_table_name_drift_between_entity_and_mapping()
    {
        var source = ValidEntity(entityAttributes:
            "[CrestCreates.Domain.Shared.Attributes.Entity(TableName = \"product_rows\", OrmProvider = \"PalOrm\", CrudExposure = CrestCreates.Domain.Shared.Attributes.CrudExposure.Full)]\n        [PalORM.Table(\"products\")]");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "the mapping has one table authority");
    }

    [Fact]
    public void PalOrm_stub_attributes_outside_the_PalORM_namespace_do_not_satisfy_the_contract()
    {
        var source = ValidEntity()
            .Replace("namespace PalORM", "namespace NotPalORM")
            .Replace("PalORM.Table", "NotPalORM.Table")
            .Replace("PalORM.Key", "NotPalORM.Key")
            .Replace("PalORM.Column", "NotPalORM.Column");

        AssertRejected(
            Build(source, CrudQueryProviders.PalOrm),
            "no authored PalORM [Table] annotation");
    }
}
