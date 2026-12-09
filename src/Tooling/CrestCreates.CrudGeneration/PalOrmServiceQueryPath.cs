#nullable enable
using System.Collections.Generic;
using System.Text;
using static CrestCreates.Tooling.CrudGeneration.CrudArtifactWriter;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4 D5: the PalORM read path. Reads resolve a bounded typed query from the injected repository
/// — the repository already carries the enforced tenant/soft-delete/data-permission predicates, so
/// the service must not apply the data-permission filter a second time. A repository without the seam
/// is a wiring error and fails closed — never an EF fallback.
/// </summary>
internal sealed class PalOrmServiceQueryPath : CrudServiceQueryPath
{
    internal static readonly PalOrmServiceQueryPath Instance = new();

    private PalOrmServiceQueryPath()
    {
    }

    internal override IReadOnlyList<string> AdditionalUsings => ["using CrestCreates.Data.PalORM.Query;"];

    internal override bool ReadsRequireUnitOfWork => true;

    internal override string GetByIdSummarySuffix =>
        " through the PalORM typed query carrying the repository's enforced predicates.</summary>";

    internal override void EmitReadSupport(StringBuilder builder, CrudGenerationModel model)
    {
        var entity = model.EntityQualifiedDisplay;
        var entityName = model.EntityClassName;

        Line(builder, string.Empty);
        Line(builder, NestedIndent + "private IPalOrmTypedQuery<" + entity + "> CreateTypedQuery()");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    if (Repository is IPalOrmQuerySource<" + entity + "> source)");
        Line(builder, NestedIndent + "        return source.CreateTypedQuery();");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    throw new InvalidOperationException(");
        Line(builder, NestedIndent + "        \"The PalORM CRUD service requires a repository implementing IPalOrmQuerySource<"
            + entityName + ">; \"");
        Line(builder, NestedIndent + "        + \"the registered repository does not expose the PalORM typed query seam.\");");
        Line(builder, NestedIndent + "}");
    }

    internal override void EmitGetByIdQuery(StringBuilder builder, CrudGenerationModel model)
    {
        Line(builder, NestedIndent + "    var query = CreateTypedQuery();");
        Line(builder, NestedIndent + "    var entity = await query.WhereValue(item => item.Id, PalOrmFilterOperator.Equals, id)"
            + ".FirstOrDefaultAsync(cancellationToken);");
    }

    internal override void EmitGetListQuery(
        StringBuilder builder,
        CrudGenerationModel model,
        string queryAdapter)
    {
        Line(builder, NestedIndent + "    // The PalORM typed query already carries the repository's enforced tenant/soft-delete/");
        Line(builder, NestedIndent + "    // data-permission predicates; applying the data-permission filter again would double-apply.");
        Line(builder, NestedIndent + "    var query = CreateTypedQuery();");
        Line(builder, NestedIndent + "    query = await ConfigureListQueryAsync(query, input, cancellationToken);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    return await " + queryAdapter + ".ExecuteAsync(query, input, cancellationToken);");
    }

    internal override void EmitConfigureListQueryHook(
        StringBuilder builder,
        CrudGenerationModel model,
        string entity,
        string listRequest)
    {
        Line(builder, NestedIndent + "protected virtual Task<IPalOrmTypedQuery<" + entity + ">> ConfigureListQueryAsync("
            + "IPalOrmTypedQuery<" + entity + "> query, " + listRequest + " input, CancellationToken cancellationToken = default) "
            + "=> Task.FromResult(query);");
    }
}
