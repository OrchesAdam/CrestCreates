using System;
using System.Linq;
using CrestCreates.CodeGenerator.EntityGenerator;
using CrestCreates.CodeGenerator.RepositoryGenerator;
using CrestCreates.CodeGenerator.Tests.TestHelpers;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.RepositoryGenerator;

/// <summary>
/// #130 S1 compile-time entry baselines (G01-G04). The red cases expect the frozen diagnostics:
/// today both generators silently accept non-EF/unknown providers (the entity generator even emits
/// direct SDK CRUD). The EF positive control proves the harness reaches the same generation path
/// without an unrelated compile failure.
/// </summary>
public sealed class Issue130ProviderDiagnosticsBaselineTests
{
    private const string EntityBaseStub = """
using System;

namespace TestNamespace
{
    public class Entity<TId> where TId : IEquatable<TId>
    {
        public TId Id { get; set; }
    }
}
""";

    private static string EntityDeclaration(string provider)
        => $$"""
using System;
using CrestCreates.Domain.Shared.Attributes;

namespace TestNamespace
{
    [Entity(OrmProvider = "{{provider}}", GeneratePermissions = false)]
    public class Product : Entity<long>
    {
        public string Name { get; set; } = string.Empty;
    }
}
""";

    private const string PalOrmAttributeStubs = """
using System;

namespace PalORM
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class TableAttribute : Attribute
    {
        public TableAttribute(string name) { Name = name; }
        public string Name { get; }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class KeyAttribute : Attribute
    {
        public bool AutoIncrement { get; set; } = true;
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ColumnAttribute : Attribute
    {
        public ColumnAttribute(string name) { Name = name; }
        public string Name { get; }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class NotMappedAttribute : Attribute
    {
    }
}
""";

    private const string PalOrmEntityBaseStub = """
using System;

namespace TestNamespace
{
    public class Entity<TId> where TId : IEquatable<TId>
    {
        [PalORM.Key(AutoIncrement = false)]
        [PalORM.Column("id")]
        public TId Id { get; set; } = default!;
    }
}
""";

    private const string PalOrmEntityDeclaration = """
using System;
using CrestCreates.Domain.Shared.Attributes;
using PalORM;

namespace TestNamespace
{
    [Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false)]
    [Table("products")]
    public class Product : Entity<long>
    {
        [Column("name")]
        public string Name { get; set; } = string.Empty;
    }
}
""";

    [Fact]
    public void PalOrm_provider_generates_the_typed_repository_and_mapping_description()
    {
        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            PalOrmEntityDeclaration,
            new[] { PalOrmEntityBaseStub, PalOrmAttributeStubs });

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmMappingMissing);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmKeyInvalid);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmTenantShapeInvalid);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.NonEfProviderNotSupported);

        var repository = result.GetSourceByFileName("ProductPalOrmRepository.g.cs");
        Assert.True(repository != null, DescribeFiles(result));
        Assert.Contains(
            "class ProductRepository<TProvider> : PalOrmRepository<Product, long, TProvider>",
            repository!.SourceText,
            StringComparison.Ordinal);
        Assert.Contains("where TProvider : IDbProvider", repository.SourceText, StringComparison.Ordinal);
        Assert.Contains("namespace TestNamespace.PalOrm.Repositories", repository.SourceText, StringComparison.Ordinal);
        Assert.False(result.ContainsFile("IProductRepository.g.cs"), "the EF-shaped interface is skipped for PalOrm");

        var mapping = result.GetSourceByFileName("ProductPalOrmMapping.g.cs");
        Assert.True(mapping != null, DescribeFiles(result));
        Assert.Contains("public const string TableName = \"products\";", mapping!.SourceText, StringComparison.Ordinal);
        Assert.Contains("public const string KeyColumn = \"id\";", mapping.SourceText, StringComparison.Ordinal);
        Assert.Contains("[\"Name\"] = \"name\",", mapping.SourceText, StringComparison.Ordinal);
        Assert.Contains("[\"Id\"] = \"id\",", mapping.SourceText, StringComparison.Ordinal);
    }

    [Fact]
    public void PalOrm_provider_without_table_mapping_reports_palorm_mapping_missing()
    {
        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            PalOrmEntityDeclaration.Replace("    [Table(\"products\")]\n", string.Empty, StringComparison.Ordinal),
            new[] { PalOrmEntityBaseStub, PalOrmAttributeStubs });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmMappingMissing);
        Assert.True(diagnostic != null, DescribeFiles(result));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diagnostic!.Severity);
        Assert.Contains("Product", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.False(result.ContainsFile("ProductPalOrmRepository.g.cs"), DescribeFiles(result));
        Assert.False(result.ContainsFile("ProductPalOrmMapping.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void PalOrm_provider_without_key_reports_palorm_key_invalid()
    {
        const string source = """
using System;
using CrestCreates.Domain.Shared.Attributes;
using PalORM;

namespace TestNamespace
{
    [Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false)]
    [Table("keyless")]
    public class Keyless : Entity<long>
    {
        [Column("name")]
        public string Name { get; set; } = string.Empty;
    }
}
""";
        const string baseStub = """
using System;

namespace TestNamespace
{
    public class Entity<TId> where TId : IEquatable<TId>
    {
        public TId Id { get; set; } = default!;
    }
}
""";

        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            source,
            new[] { baseStub, PalOrmAttributeStubs });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmKeyInvalid);
        Assert.True(diagnostic != null, DescribeFiles(result));
        Assert.Contains("found 0", diagnostic!.GetMessage(), StringComparison.Ordinal);
        Assert.False(result.ContainsFile("KeylessPalOrmRepository.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void PalOrm_tenant_entity_with_nullable_tenant_id_reports_palorm_tenant_shape_invalid()
    {
        const string source = """
using System;
using CrestCreates.Domain.Shared.Attributes;
using PalORM;

namespace TestNamespace
{
    public interface IMustHaveTenant
    {
    }

    [Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false)]
    [Table("tenant_products")]
    public class TenantProduct : Entity<long>, IMustHaveTenant
    {
        [Column("tenant_id")]
        public Guid? TenantId { get; set; }

        [Column("name")]
        public string Name { get; set; } = string.Empty;
    }
}
""";

        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            source,
            new[] { PalOrmEntityBaseStub, PalOrmAttributeStubs });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.PalOrmTenantShapeInvalid);
        Assert.True(diagnostic != null, DescribeFiles(result));
        Assert.Contains("TenantId must not be nullable", diagnostic!.GetMessage(), StringComparison.Ordinal);
        Assert.False(result.ContainsFile("TenantProductPalOrmRepository.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void G03_EntitySourceGenerator_EfCore_positive_control_generates_without_provider_diagnostics()
    {
        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            EntityDeclaration("EfCore"),
            new[] { EntityBaseStub });

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.NonEfProviderNotSupported);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == RepositoryGeneratorDiagnosticCodes.UnknownProvider);
        Assert.True(result.ContainsFile("EfCoreProductRepository.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void G01_EntitySourceGenerator_FreeSql_repository_request_reports_non_ef_provider_error()
    {
        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            EntityDeclaration("FreeSql"),
            new[] { EntityBaseStub });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.NonEfProviderNotSupported);
        Assert.True(diagnostic != null, "Generated files: " + DescribeFiles(result));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diagnostic!.Severity);
        Assert.Contains("FreeSql", diagnostic.GetMessage(), System.StringComparison.Ordinal);
        Assert.False(result.ContainsFile("FreeSqlProductRepository.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void G02_EntitySourceGenerator_unknown_provider_reports_unknown_provider_error_instead_of_ef_default()
    {
        var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
            EntityDeclaration("Dapper"),
            new[] { EntityBaseStub });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.UnknownProvider);
        Assert.True(diagnostic != null, "Generated files: " + DescribeFiles(result));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diagnostic!.Severity);
        Assert.Contains("Dapper", diagnostic.GetMessage(), System.StringComparison.Ordinal);
        Assert.False(result.ContainsFile("EfCoreProductRepository.g.cs"), DescribeFiles(result));
    }

    [Fact]
    public void G01_RepositorySourceGenerator_FreeSql_request_reports_non_ef_provider_error()
    {
        const string source = """
using System;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Enums;

namespace TestNamespace
{
    [GenerateRepository(OrmProvider = OrmProvider.FreeSql)]
    public class FreeSqlThing : Entity<Guid>
    {
        public string Name { get; set; } = string.Empty;
    }
}
""";

        var result = SourceGeneratorTestHelper.RunGenerator<RepositorySourceGenerator>(
            source,
            new[] { EntityBaseStub });

        var diagnostic = result.Diagnostics.FirstOrDefault(
            d => d.Id == RepositoryGeneratorDiagnosticCodes.NonEfProviderNotSupported);
        Assert.NotNull(diagnostic);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diagnostic!.Severity);
        Assert.Contains("FreeSql", diagnostic.GetMessage(), System.StringComparison.Ordinal);
    }

    private static string DescribeFiles(SourceGeneratorResult result)
        => string.Join(", ", result.GeneratedSources.Select(source => source.FileName));
}
