#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CrestCreates.CodeGenerator.EntityGenerator;

/// <summary>
/// #197 P4a S-A3: the artifact ownership contract. Every persistence artifact has exactly one emitter;
/// <see cref="EntitySourceGenerator"/> only dispatches and writes, it never composes persistence code.
/// </summary>
internal sealed class PersistenceArtifactOwnership
{
    public PersistenceArtifactOwnership(
        string ormProvider,
        string owner,
        string[] repositoryHintPatterns,
        string[] mappingHintPatterns)
    {
        OrmProvider = ormProvider;
        Owner = owner;
        RepositoryHintPatterns = repositoryHintPatterns;
        MappingHintPatterns = mappingHintPatterns;
    }

    public string OrmProvider { get; }

    public string Owner { get; }

    public IReadOnlyList<string> RepositoryHintPatterns { get; }

    public IReadOnlyList<string> MappingHintPatterns { get; }

    public IEnumerable<string> FormatHintNames(string entityName) =>
        RepositoryHintPatterns.Concat(MappingHintPatterns)
            .Select(pattern => pattern.Replace("{Entity}", entityName));
}

internal static class PersistenceArtifactOwnershipTable
{
    /// <summary>Artifacts the host keeps: repository base/interface and the non-persistence artifacts.</summary>
    internal const string HostOwner = "EntitySourceGenerator";

    internal static readonly IReadOnlyList<PersistenceArtifactOwnership> Entries =
        new PersistenceArtifactOwnership[]
        {
            new(
                "EfCore",
                EfCorePersistenceEmitter.Owner,
                new[] { "EfCore{Entity}Repository.g.cs" },
                new[] { "{Entity}Mapping.g.cs" }),
            new(
                "PalOrm",
                PalOrmPersistenceEmitter.Owner,
                new[] { "{Entity}PalOrmRepository.g.cs" },
                new[] { "{Entity}PalOrmMapping.g.cs" }),
            new(
                "SqlSugar",
                LegacyMappingEmitter.Owner,
                new[] { "SqlSugar{Entity}Repository.g.cs" },
                new[] { "{Entity}SugarMapping.g.cs" }),
            new(
                "FreeSql",
                LegacyMappingEmitter.Owner,
                new[] { "FreeSql{Entity}Repository.g.cs" },
                new[] { "{Entity}FreeSqlMapping.g.cs" }),
        };

    internal static PersistenceArtifactOwnership For(string ormProvider) =>
        Entries.Single(entry => string.Equals(entry.OrmProvider, ormProvider, StringComparison.Ordinal));
}
