using System;
using System.Linq;
using CrestCreates.CodeGenerator.Tests.TestHelpers;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.EntityGenerator;

/// <summary>
/// #197 P4a S-A1: the shared <see cref="EntityCompilationModel"/> is the one interpretation of entity
/// persistence attributes. These tests pin the facts both consumers depend on — inherited identity,
/// field roles, DomainEvents exclusion — and prove the validator emits the PalORM contract diagnostics
/// from the model alone.
/// </summary>
public class EntityCompilationModelTests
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

    private static INamedTypeSymbol GetEntity(
        string source,
        string typeName,
        string[]? additionalSources = null)
    {
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "ModelTests",
            [source],
            additionalSources: additionalSources);
        var entity = compilation.GetTypeByMetadataName("TestNamespace." + typeName);
        entity.Should().NotBeNull("the test entity must compile");
        return entity!;
    }

    private static EntityFieldModel Field(EntityCompilationModel model, string name) =>
        model.Fields.Single(field => field.Name == name);

    [Fact]
    public void Inherited_framework_base_identity_is_read_through_the_chain()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                public class Entity<TId> where TId : IEquatable<TId>
                {
                    public TId Id { get; set; } = default!;
                }

                public class AggregateRoot<TId> : Entity<TId> where TId : IEquatable<TId>
                {
                }

                public class BaseProduct : AggregateRoot<long>
                {
                }

                public class Product : BaseProduct
                {
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.Identity.FrameworkBaseIdDisplay.Should().Be("long",
            "the identity comes from the nearest framework base type argument, not from the Id member");
        model.InheritanceChain[0].Should().Be("TestNamespace.Product");
        model.InheritanceChain.Should().Contain("TestNamespace.AggregateRoot<long>");
    }

    [Fact]
    public void Identity_prefers_IEntity_over_the_Id_member()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                public class Order : CrestCreates.Domain.Shared.Entities.IEntity<Guid>
                {
                    Guid CrestCreates.Domain.Shared.Entities.IEntity<Guid>.Id => Guid.Empty;

                    public string Id { get; set; } = string.Empty;
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Order"));

        model.Identity.ImplementsEntityInterface.Should().BeTrue();
        model.Identity.EntityInterfaceIdDisplay.Should().Be("System.Guid");
        model.Identity.ResolvedIdTypeDisplay.Should().Be("global::System.Guid",
            "the wire identity comes from IEntity<TId>, never from an unrelated same-named member");
        model.Identity.IdPropertyTypeDisplay.Should().Be("string");
        model.Identity.WireKind.Should().Be(CrudIdWireKind.Guid);
        model.Identity.FrameworkBaseIdDisplay.Should().BeNull();
    }

    [Fact]
    public void Field_roles_classify_wire_create_update_and_palorm_members()
    {
        const string source = """
            using System;
            using System.Collections.Generic;

            namespace TestNamespace
            {
                public class Entity<TId> where TId : IEquatable<TId>
                {
                    public TId Id { get; set; } = default!;

                    public IReadOnlyCollection<object> DomainEvents { get; } = Array.Empty<object>();
                }

                public class Product : Entity<Guid>
                {
                    public string Name { get; set; } = string.Empty;

                    public DateTime CreationTime { get; set; }

                    public string ConcurrencyStamp { get; set; } = string.Empty;

                    public string TenantId { get; set; } = string.Empty;

                    private string Secret { get; set; } = string.Empty;
                }
            }
            """;

        var model = EntityModelReader.Read(GetEntity(source, "Product"));

        model.Fields.Select(field => field.Name).Should().NotContain("DomainEvents",
            "the platform domain-event collection is never a persistence member");

        Field(model, "Name").Roles.Should().Be(
            EntityFieldRoles.WireRead | EntityFieldRoles.CreateBody | EntityFieldRoles.UpdateBody
            | EntityFieldRoles.Queryable | EntityFieldRoles.PalOrmMapped);
        Field(model, "Name").IsRequiredString.Should().BeTrue();
        Field(model, "Name").Kind.Should().Be(CrudFieldKind.String);

        Field(model, "Id").Roles.Should().Be(
            EntityFieldRoles.WireRead | EntityFieldRoles.Queryable | EntityFieldRoles.PalOrmMapped,
            "identity is readable but never writable through create/update bodies");

        Field(model, "CreationTime").Roles.Should().Be(
            EntityFieldRoles.WireRead | EntityFieldRoles.Queryable | EntityFieldRoles.PalOrmMapped,
            "audit creation fields stay server-owned");

        Field(model, "ConcurrencyStamp").Roles.Should().Be(
            EntityFieldRoles.WireRead | EntityFieldRoles.Queryable | EntityFieldRoles.PalOrmMapped
            | EntityFieldRoles.UpdateBody,
            "update keeps the concurrency stamp on the contract");

        Field(model, "TenantId").Roles.Should().Be(
            EntityFieldRoles.WireRead | EntityFieldRoles.Queryable | EntityFieldRoles.PalOrmMapped,
            "the tenant column is host-owned on both bodies");

        Field(model, "Secret").IsPubliclyDeclared.Should().BeFalse();
        Field(model, "Secret").Roles.Should().Be(EntityFieldRoles.PalOrmMapped,
            "non-public members map to PalORM but never reach the wire surfaces");
    }

    [Fact]
    public void Validator_rejects_two_authored_keys_from_the_model_alone()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [PalORM.Table("products")]
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }

                    [PalORM.Key]
                    public string Code { get; set; } = string.Empty;

                    public string Name { get; set; } = string.Empty;
                }
            }
            """;

        var entity = EntityModelReader.Read(GetEntity(source, "Product", [PalOrmStubs]));
        var issues = PersistenceModelValidator.ValidatePalOrmContract(
            entity, [], [], new CrudSourceLocation("Declaration.cs", 1, 1));

        issues.Should().ContainSingle();
        issues[0].Id.Should().Be(CrudDiagnosticIds.QueryProviderUnsupported);
        issues[0].Message.Should().Be(
            "Entity 'TestNamespace.Product' must declare exactly one PalORM [Key] among its mapped "
            + "columns; found 2.");
    }

    [Fact]
    public void Validator_rejects_entity_and_palorm_table_name_drift_from_the_model_alone()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                [CrestCreates.Domain.Shared.Attributes.Entity(TableName = "product_rows")]
                [PalORM.Table("products")]
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }
                }
            }
            """;

        var entity = EntityModelReader.Read(GetEntity(source, "Product", [PalOrmStubs]));
        entity.PalOrm!.TableName.Should().Be("products");
        entity.CrestEntity.TableName.Should().Be("product_rows");

        var issues = PersistenceModelValidator.ValidatePalOrmContract(
            entity, [], [], new CrudSourceLocation("Declaration.cs", 1, 1));

        issues.Should().ContainSingle();
        issues[0].Id.Should().Be(CrudDiagnosticIds.QueryProviderUnsupported);
        issues[0].Message.Should().Be(
            "Entity 'TestNamespace.Product' declares [Entity(TableName = \"product_rows\")] but its "
            + "PalORM [Table] names 'products'; the mapping has one table authority.");
    }

    [Fact]
    public void Validator_rejects_a_mapping_without_the_authored_table_annotation()
    {
        const string source = """
            using System;

            namespace TestNamespace
            {
                public class Product
                {
                    [PalORM.Key]
                    public Guid Id { get; set; }
                }
            }
            """;

        var entity = EntityModelReader.Read(GetEntity(source, "Product", [PalOrmStubs]));

        var issues = PersistenceModelValidator.ValidatePalOrmContract(
            entity, ["Name"], [], new CrudSourceLocation("Declaration.cs", 1, 1));

        issues.Should().ContainSingle();
        issues[0].Message.Should().Be(
            "Entity 'TestNamespace.Product' has no authored PalORM [Table] annotation; the PalORM "
            + "CRUD adapter only maps authored annotation sets.");
    }
}
