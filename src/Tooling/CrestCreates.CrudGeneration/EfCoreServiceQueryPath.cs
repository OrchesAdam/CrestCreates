#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using static CrestCreates.Tooling.CrudGeneration.CrudArtifactWriter;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// The EfCore read path: reads go through the repository's <c>IQueryable</c> and apply the
/// data-permission filter before the typed adapter plans filters, sorts and paging.
/// </summary>
internal sealed class EfCoreServiceQueryPath : CrudServiceQueryPath
{
    internal static readonly EfCoreServiceQueryPath Instance = new();

    private EfCoreServiceQueryPath()
    {
    }

    internal override IReadOnlyList<string> AdditionalUsings => Array.Empty<string>();

    internal override bool ReadsRequireUnitOfWork => false;

    internal override string GetByIdSummarySuffix => " through the data-permission filtered query.</summary>";

    internal override void EmitReadSupport(StringBuilder builder, CrudGenerationModel model)
    {
    }

    internal override void EmitGetByIdQuery(StringBuilder builder, CrudGenerationModel model)
    {
        Line(builder, NestedIndent + "    var query = Repository.GetQueryable();");
        Line(builder, NestedIndent + "    query = await ApplyDataPermissionFilterAsync(query);");
        Line(builder, NestedIndent + "    var entity = query.FirstOrDefault(x => x.Id.Equals(id));");
    }

    internal override void EmitGetListQuery(
        StringBuilder builder,
        CrudGenerationModel model,
        string queryAdapter)
    {
        Line(builder, NestedIndent + "    var query = Repository.GetQueryable();");
        Line(builder, NestedIndent + "    query = await ApplyDataPermissionFilterAsync(query);");
        Line(builder, NestedIndent + "    query = await ConfigureListQueryAsync(query, input, cancellationToken);");
        Line(builder, string.Empty);
        // §8: the generated typed query adapter owns filter/sort planning, the stable default order and
        // the paging bounds; the reflective QueryExecutor<T> is never part of the formal CRUD search.
        Line(builder, NestedIndent + "    return " + queryAdapter + ".Execute(query, input);");
    }

    internal override void EmitConfigureListQueryHook(
        StringBuilder builder,
        CrudGenerationModel model,
        string entity,
        string listRequest)
    {
        Line(builder, NestedIndent + "protected virtual Task<IQueryable<" + entity + ">> ConfigureListQueryAsync("
            + "IQueryable<" + entity + "> query, " + listRequest + " input, CancellationToken cancellationToken = default) "
            + "=> Task.FromResult(query);");
    }
}
