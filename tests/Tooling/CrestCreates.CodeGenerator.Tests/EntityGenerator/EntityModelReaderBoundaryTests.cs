using System;
using System.Linq;
using CrestCreates.CodeGenerator.RepositoryGenerator;
using CrestCreates.CodeGenerator.Tests.TestHelpers;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.EntityGenerator;

/// <summary>
/// #197 P4a S-A2 review finding A2-04: freeze the predicate boundaries the model-based migration must
/// preserve — direct versus inherited <c>[Table]</c> existence, unusable table names, hidden inherited
/// keys, writable <c>DomainEvents</c> exclusion (the one accepted semantic change), init-only keys and
/// nullable (including generic nullable) tenant columns across the CRUD validator and the repository
/// generator.
/// </summary>
public class EntityModelReaderBoundaryTests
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
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class ColumnAttribute : System.Attribute
            {
                public ColumnAttribute(string name) { Name = name; }
                public string Name { get; }
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class NotMappedAttribute : System.Attribute
            {
            }
        }
        """;

    private const string TenantStubs = """
        namespace CrestCreates.Domain.Shared.Entities.Auditing
        {
            public interface IMustHaveTenant
            {
            }
        }
        """;

    private static readonly CrudSourceLocation Location = new("Declaration.cs", 1, 1);

    private static INamedTypeSymbol GetEntity(string source, string typeName)
    {
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "BoundaryTests",
            [source],
            additionalSources: [PalOrmStubs, TenantStubs]);
        var entity = compilation.GetTypeByMetadataName("TestNamespace." + typeName);
        entity.Should().NotBeNull("the test entity must compile");
        return entity!;
    }

    private static EntityFieldModel Field(EntityCompilationModel model, string name) =>
        model.Fields.Single(field => field.Name == name);

    [Fact]
    public void Base_chain_table_annotation_is_not_a_direct_annotation()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table("base_rows")]
                public class BaseEntity
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }
                }

                public class Product : BaseEntity
                {
                    public string Name { get; set; } = string.Empty;
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.PalOrm!.HasDirectTableAnnotation.Should().BeFalse();
        model.PalOrm.TableName.Should().Be("base_rows");
        model.PalOrm.DirectTableName.Should().BeNull();
        model.PalOrm.TableDeclaringTypeFullName.Should().Be("global::TestNamespace.BaseEntity");

        var diagnostic = RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm");
        diagnostic.Should().NotBeNull("the repository generator requires the annotation on the entity itself");
        diagnostic!.Id.Should().Be(RepositoryGeneratorDiagnosticCodes.PalOrmMappingMissing);
    }

    [Fact]
    public void Direct_table_annotation_with_an_unusable_name_keeps_existence_apart_from_the_name()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table(null)]
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.PalOrm!.HasDirectTableAnnotation.Should().BeTrue(
            "existence is a separate fact from a usable table name");
        model.PalOrm.DirectTableName.Should().BeNull();
        model.PalOrm.TableName.Should().BeNull();

        RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm")
            .Should().BeNull("the repository gate only requires the direct annotation, not a usable name");
    }

    [Fact]
    public void Hidden_inherited_key_is_deduplicated_from_the_derived_declaration()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                public class BaseEntity
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }
                }

                [PalORM.Table("products")]
                public class Product : BaseEntity
                {
                    public new Guid Id { get; set; }
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.Fields.Single(field => field.Name == "Id").IsPalOrmKey.Should().BeFalse(
            "entity-first deduplication keeps only the derived declaration, which carries no [Key]");
        model.Fields.Single(field => field.Name == "Id")
            .DeclaringTypeFullName.Should().Be("global::TestNamespace.Product");

        var diagnostic = RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm");
        diagnostic.Should().NotBeNull();
        diagnostic!.Id.Should().Be(RepositoryGeneratorDiagnosticCodes.PalOrmKeyInvalid);
        diagnostic.GetMessage().Should().Be(
            "The PalORM repository requested by 'Product' requires exactly one writable [Key] "
            + "property: expected exactly one [Key] property, found 0");
    }

    [Fact]
    public void Writable_domain_events_member_is_never_a_persistence_field()
    {
        const string source = """
            using System;
            using System.Collections.Generic;

            namespace TestNamespace
            {
                [PalORM.Table("products")]
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }

                    [PalORM.Key]
                    public List<string> DomainEvents { get; set; } = new();
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.Fields.Select(field => field.Name).Should().NotContain("DomainEvents");

        RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm")
            .Should().BeNull(
                "the old key-count predicate would have counted the writable domain-event collection; "
                + "the accepted semantic change excludes it from persistence fields entirely");
    }

    [Fact]
    public void Init_only_key_is_rejected_with_the_frozen_messages()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table("products")]
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; init; }
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));
        Field(model, "Id").IsInitOnlySetter.Should().BeTrue();

        var repositoryDiagnostic = RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm");
        repositoryDiagnostic.Should().NotBeNull();
        repositoryDiagnostic!.Id.Should().Be(RepositoryGeneratorDiagnosticCodes.PalOrmKeyInvalid);
        repositoryDiagnostic.GetMessage().Should().Be(
            "The PalORM repository requested by 'Product' requires exactly one writable [Key] "
            + "property: key property 'Id' must have a writable setter");

        var issues = PersistenceModelValidator.ValidatePalOrmContract(model, [], [], Location);
        issues.Should().ContainSingle();
        issues[0].Message.Should().Be(
            "The PalORM [Key] property 'Id' of 'TestNamespace.Product' must have a non-init public setter.");
    }

    [Fact]
    public void Nullable_tenant_column_is_rejected_with_the_frozen_messages()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table("products")]
                public class Product : CrestCreates.Domain.Shared.Entities.Auditing.IMustHaveTenant
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }

                    public string? TenantId { get; set; }
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));
        model.ImplementsMustHaveTenant.Should().BeTrue();
        Field(model, "TenantId").IsNullable.Should().BeTrue();

        var repositoryDiagnostic = RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product"), "PalOrm");
        repositoryDiagnostic.Should().NotBeNull();
        repositoryDiagnostic!.Id.Should().Be(RepositoryGeneratorDiagnosticCodes.PalOrmTenantShapeInvalid);
        repositoryDiagnostic.GetMessage().Should().Be(
            "The PalORM repository requested by 'Product' is tenant-aware, so TenantId must be a mapped "
            + "non-nullable column: TenantId must not be nullable");

        var issues = PersistenceModelValidator.ValidatePalOrmContract(model, [], [], Location);
        issues.Should().ContainSingle();
        issues[0].Message.Should().Be(
            "The PalORM TenantId column of 'TestNamespace.Product' must not be nullable.");
    }

    [Fact]
    public void Generic_nullable_tenant_column_keeps_the_frozen_nullable_predicate()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table("products")]
                public class Product<TTenant> : CrestCreates.Domain.Shared.Entities.Auditing.IMustHaveTenant
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }

                    public TTenant? TenantId { get; set; }
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product`1"));

        Field(model, "TenantId").IsNullable.Should().BeTrue(
            "an annotated type parameter accepts null; the pre-model predicate rejected it as an "
            + "unusable tenant column and must keep doing so");

        RepositoryGeneratorDiagnostics.Create(GetEntity(source, "Product`1"), "PalOrm")!.Id
            .Should().Be(RepositoryGeneratorDiagnosticCodes.PalOrmTenantShapeInvalid);

        PersistenceModelValidator.ValidatePalOrmContract(model, [], [], Location)
            .Should().ContainSingle()
            .Which.Message.Should().Contain("must not be nullable");
    }
}
