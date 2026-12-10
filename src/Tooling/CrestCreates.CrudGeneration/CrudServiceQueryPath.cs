#nullable enable
using System.Collections.Generic;
using System.Text;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// S-A5: the provider boundary of the generated CRUD service. Everything the two providers share —
/// permissions, audit stamps, ownership checks, the write path, the extension-hook surface — stays in
/// the neutral <see cref="CrudServiceImplementationEmitter"/>; an implementation of this type only
/// decides how the read path acquires its query and where the enforced predicates come from. The
/// factory is the one place the service emitter forks on the configured provider.
/// </summary>
internal abstract class CrudServiceQueryPath
{
    internal static CrudServiceQueryPath For(CrudGenerationModel model) =>
        model.QueryProvider == CrudQueryProviders.PalOrm
            ? PalOrmServiceQueryPath.Instance
            : EfCoreServiceQueryPath.Instance;

    /// <summary>The provider-specific imports appended to the neutral service imports.</summary>
    internal abstract IReadOnlyList<string> AdditionalUsings { get; }

    /// <summary>Whether a read must open its own unit-of-work frame to resolve the typed query.</summary>
    internal abstract bool ReadsRequireUnitOfWork { get; }

    /// <summary>The GetById summary suffix naming the enforced read path.</summary>
    internal abstract string GetByIdSummarySuffix { get; }

    /// <summary>Provider support helpers emitted once per service (nothing for EfCore).</summary>
    internal abstract void EmitReadSupport(StringBuilder builder, CrudGenerationModel model);

    /// <summary>The query-acquisition lines of GetByIdAsync, before the not-found guard.</summary>
    internal abstract void EmitGetByIdQuery(StringBuilder builder, CrudGenerationModel model);

    /// <summary>The query-acquisition lines of GetListAsync, including the provider's adapter call.</summary>
    internal abstract void EmitGetListQuery(StringBuilder builder, CrudGenerationModel model, string queryAdapter);

    /// <summary>The ConfigureListQueryAsync extension hook parameterized over the provider query.</summary>
    internal abstract void EmitConfigureListQueryHook(
        StringBuilder builder,
        CrudGenerationModel model,
        string entity,
        string listRequest);
}
