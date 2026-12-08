using System.Collections.Generic;
using System.Linq;
using CrestCreates.CodeGenerator.EntityGenerator;
using CrestCreates.CodeGenerator.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.EntityGenerator;

/// <summary>
/// #197 P4a S-A3: every persistence artifact has exactly one emitter. The host only dispatches and
/// writes; these tests freeze the artifact → emitter mapping and prove no two emitters claim the same
/// hint name for one entity.
/// </summary>
public class ArtifactOwnershipTests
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
        }
        """;

    private const string MappedEntity = """
        namespace TestNamespace
        {
            [PalORM.Table("products")]
            public class Product
            {
                [PalORM.Key]
                public int Id { get; set; }

                public string Name { get; set; } = string.Empty;
            }
        }
        """;

    private const string UnmappedEntity = """
        namespace TestNamespace
        {
            public class Product
            {
                public int Id { get; set; }

                public string Name { get; set; } = string.Empty;
            }
        }
        """;

    private static INamedTypeSymbol GetEntity(string source)
    {
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "ArtifactOwnershipTests",
            [source],
            additionalSources: [PalOrmStubs]);
        var entity = compilation.GetTypeByMetadataName("TestNamespace.Product");
        entity.Should().NotBeNull("the test entity must compile");
        return entity!;
    }

    private static IReadOnlyList<GeneratedArtifact> EmitProvider(string ormProvider, INamedTypeSymbol entity) =>
        ormProvider switch
        {
            "EfCore" => EfCorePersistenceEmitter.EmitRepository(entity)
                .Concat(EfCorePersistenceEmitter.EmitMapping(entity))
                .ToList(),
            "PalOrm" => PalOrmPersistenceEmitter.EmitRepository(entity)
                .Concat(PalOrmPersistenceEmitter.EmitMapping(entity))
                .ToList(),
            "SqlSugar" => LegacyMappingEmitter.EmitSqlSugarRepository(entity)
                .Concat(LegacyMappingEmitter.EmitSugarMapping(entity))
                .ToList(),
            "FreeSql" => LegacyMappingEmitter.EmitFreeSqlRepository(entity)
                .Concat(LegacyMappingEmitter.EmitFreeSqlMapping(entity))
                .ToList(),
            _ => throw new Xunit.Sdk.XunitException($"No emitter is registered for '{ormProvider}'."),
        };

    [Fact]
    public void Ownership_table_names_one_owner_and_a_unique_hint_set_per_provider()
    {
        PersistenceArtifactOwnershipTable.Entries.Select(entry => entry.OrmProvider)
            .Should().OnlyHaveUniqueItems("each provider configuration has exactly one ownership entry");

        foreach (var entry in PersistenceArtifactOwnershipTable.Entries)
        {
            entry.Owner.Should().NotBeNullOrWhiteSpace();
            entry.Owner.Should().NotBe(PersistenceArtifactOwnershipTable.HostOwner);
            entry.RepositoryHintPatterns.Concat(entry.MappingHintPatterns).Should().OnlyHaveUniqueItems();
        }

        var allHints = PersistenceArtifactOwnershipTable.Entries
            .SelectMany(entry => entry.FormatHintNames("Product"))
            .ToList();
        allHints.Should().OnlyHaveUniqueItems(
            "a hint name is the artifact identity, so two ownership entries cannot claim the same file");
    }

    [Fact]
    public void Each_provider_emits_exactly_the_hints_the_table_assigns()
    {
        var entity = GetEntity(MappedEntity);

        foreach (var entry in PersistenceArtifactOwnershipTable.Entries)
        {
            EmitProvider(entry.OrmProvider, entity).Select(artifact => artifact.HintName)
                .Should().Equal(
                    entry.FormatHintNames("Product"),
                    $"'{entry.Owner}' owns the {entry.OrmProvider} artifacts");
        }
    }

    [Fact]
    public void No_persistence_artifact_has_two_producers()
    {
        var entity = GetEntity(MappedEntity);

        var artifacts = PersistenceArtifactOwnershipTable.Entries
            .SelectMany(entry => EmitProvider(entry.OrmProvider, entity))
            .ToList();

        artifacts.Select(artifact => artifact.HintName).Should().OnlyHaveUniqueItems(
            "one entity produces one artifact per hint name regardless of provider");
        artifacts.Should().OnlyContain(artifact => artifact.Source.Length > 0);
    }

    [Fact]
    public void Host_owned_artifacts_are_not_claimed_by_the_persistence_emitters()
    {
        var entity = GetEntity(MappedEntity);
        var hostOwned = new[]
        {
            "ProductRepositoryBase.g.cs",
            "IProductRepository.g.cs",
            "ProductDto.g.cs",
            "CreateProductDto.g.cs",
            "UpdateProductDto.g.cs",
        };

        var emitted = PersistenceArtifactOwnershipTable.Entries
            .SelectMany(entry => EmitProvider(entry.OrmProvider, entity).Select(artifact => artifact.HintName))
            .ToList();

        emitted.Should().NotIntersectWith(hostOwned);
        PersistenceArtifactOwnershipTable.Entries
            .SelectMany(entry => entry.FormatHintNames("Product"))
            .Should().NotIntersectWith(hostOwned);
    }

    [Fact]
    public void PalOrm_mapping_emits_nothing_without_a_direct_table_annotation()
    {
        var entity = GetEntity(UnmappedEntity);

        PalOrmPersistenceEmitter.EmitMapping(entity).Should().BeEmpty(
            "the mapping description is conditioned on an authored direct [Table]");
        PalOrmPersistenceEmitter.EmitRepository(entity).Select(artifact => artifact.HintName)
            .Should().Equal("ProductPalOrmRepository.g.cs");
    }
}
