#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using static CrestCreates.Tooling.CrudGeneration.CrudArtifactWriter;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4 D4: the PalORM translation of the neutral <see cref="CrudQueryPlan"/>. Field names still
/// resolve through static switches, but the values go through the value-first typed seam
/// (<c>WhereValue/WhereValues/WhereNull</c>) instead of LINQ lambdas: no scalar is captured in an
/// expression tree, the PalORM builder turns each call into a parameterized SQL fragment. Nullable
/// value-type members are selected through a cast so the seam's static column resolution keeps
/// seeing the bare mapped property while the element type stays non-nullable. SQL three-valued
/// logic applies, so nullable NotEquals/NotIn skip NULL rows — the bounded-translator semantics;
/// EF's C# null compensation is registered as a provider boundary, not silently emulated.
/// </summary>
internal static class PalOrmTypedQueryAdapterEmitter
{
    private static readonly IReadOnlyList<string> PalOrmTypedQueryAdapterUsings =
    [
        "using System;",
        "using System.Collections.Generic;",
        "using System.Threading;",
        "using System.Threading.Tasks;",
        "using CrestCreates.Application.Contracts.DTOs.Common;",
        "using CrestCreates.Application.Contracts.Query;",
        "using CrestCreates.Data.PalORM.Query;",
        "using CrestCreates.DbContextProvider.Abstract;",
    ];

    internal static CrudArtifact Emit(CrudGenerationModel model)
    {
        var entity = model.EntityQualifiedDisplay;
        var entityName = model.EntityClassName;
        var adapter = model.TypedQueryAdapterName;
        var listRequest = Qualified(model.ListRequestFullName);
        var readDto = Qualified(model.ReadDtoFullName);
        var mappings = Qualified(model.MappingsNamespace + "." + model.MappingClassName);

        var builder = StartDocument(model);
        Line(builder, "#pragma warning disable CS8629");
        OpenNamespace(builder, model.ImplementationNamespace, PalOrmTypedQueryAdapterUsings);

        Line(builder, Indent + "/// <summary>");
        Line(builder, Indent + "/// §8/#197 P4: the compile-time typed query adapter of the generated " + entityName
            + " CRUD search over the PalORM bounded seam.");
        Line(builder, Indent + "/// Field names resolve through static switches, filter values are read with FilterValueReader per");
        Line(builder, Indent + "/// the field's static CLR kind and enter the query as PalORM parameters — never as expression-tree");
        Line(builder, Indent + "/// closures. Unknown or non-supported fields, operators or sort directions are rejected with");
        Line(builder, Indent + "/// QueryPlanException before the query executes.");
        Line(builder, Indent + "/// </summary>");
        Line(builder, Indent + "internal static class " + adapter);
        Line(builder, Indent + "{");

        EmitAdapterExecute(builder, entity, listRequest, readDto, mappings);
        EmitAdapterFilters(builder, model, entity, entityName);
        EmitAdapterSorts(builder, model, entity, entityName);

        Line(builder, Indent + "}");
        CloseNamespace(builder);
        Line(builder, "#pragma warning restore CS8629");
        return Artifact(adapter + ".g.cs", builder);
    }

    private static void EmitAdapterExecute(
        StringBuilder builder,
        string entity,
        string listRequest,
        string readDto,
        string mappings)
    {
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "/// <summary>Executes one bounded search: filters, stable ordering, paging and the generated projection.</summary>");
        Line(builder, NestedIndent + "public static async Task<PagedResultDto<" + readDto + ">> ExecuteAsync(");
        Line(builder, NestedIndent + "    IPalOrmTypedQuery<" + entity + "> query,");
        Line(builder, NestedIndent + "    " + listRequest + " input,");
        Line(builder, NestedIndent + "    CancellationToken cancellationToken = default)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    ArgumentNullException.ThrowIfNull(query);");
        Line(builder, NestedIndent + "    ArgumentNullException.ThrowIfNull(input);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    query = ApplyFilters(query, input.Filters);");
        Line(builder, NestedIndent + "    var ordered = ApplySorts(query, input.Sorts);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    var totalCount = await ordered.CountAsync(cancellationToken);");
        Line(builder, NestedIndent + "    var entities = await ordered.Skip(input.GetSkipCount()).Take(input.PageSize).ToListAsync(cancellationToken);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    var dtos = new List<" + readDto + ">(entities.Count);");
        Line(builder, NestedIndent + "    foreach (var entity in entities)");
        Line(builder, NestedIndent + "    {");
        Line(builder, NestedIndent + "        dtos.Add(" + mappings + ".ToTarget(entity));");
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    return new PagedResultDto<" + readDto
            + ">(dtos, totalCount, input.PageIndex, input.PageSize);");
        Line(builder, NestedIndent + "}");
    }

    private static void EmitAdapterFilters(
        StringBuilder builder,
        CrudGenerationModel model,
        string entity,
        string entityName)
    {
        var queryType = "IPalOrmTypedQuery<" + entity + ">";
        var cases = CrudQueryPlan.FilterCases(model);

        CrudQueryPlan.EmitApplyFiltersMethod(
            builder,
            queryType,
            entityName,
            "Applies every request filter through the PalORM typed seam; a field without a supported typed reader is rejected, never ignored.");
        CrudQueryPlan.EmitApplyFilterDispatcher(builder, queryType, cases, entityName);

        foreach (var item in cases)
        {
            EmitAdapterFilterField(builder, queryType, entityName, item.Field);
        }
    }

    private static void EmitAdapterFilterField(
        StringBuilder builder,
        string queryType,
        string entityName,
        CrudFieldModel field)
    {
        var selector = PalOrmSelector(field);

        CrudQueryPlan.EmitFilterFieldHeader(builder, queryType, field);

        foreach (var family in CrudQueryPlan.OperatorFamilies(field))
        {
            foreach (var operatorName in CrudQueryPlan.OperatorNames(family))
            {
                if (family == CrudQueryPlan.OperatorFamily.In)
                {
                    CrudQueryPlan.EmitArrayOperatorCase(
                        builder,
                        field,
                        operatorName,
                        "return query.WhereValues(" + selector + ", PalOrmFilterOperator." + operatorName + ", values);");
                    continue;
                }

                CrudQueryPlan.EmitScalarOperatorCase(
                    builder,
                    field,
                    operatorName,
                    "return query.WhereValue(" + selector + ", PalOrmFilterOperator." + operatorName + ", value);");
            }
        }

        if (field.IsNullable)
        {
            Line(builder, TripleIndent + "case FilterOperator.IsNull:");
            Line(builder, TripleIndent + "    return query.WhereNull(" + selector + ", true);");
            Line(builder, TripleIndent + "case FilterOperator.IsNotNull:");
            Line(builder, TripleIndent + "    return query.WhereNull(" + selector + ", false);");
        }

        CrudQueryPlan.EmitFilterFieldFooter(builder, entityName);
    }

    private static void EmitAdapterSorts(
        StringBuilder builder,
        CrudGenerationModel model,
        string entity,
        string entityName)
    {
        var cases = CrudQueryPlan.SortCaseNames(model);

        Line(builder, string.Empty);
        Line(builder, NestedIndent + "/// <summary>Applies the requested sorts, or the stable default ordering when none were requested.</summary>");
        Line(builder, NestedIndent + "private static IQueryableBuilder<" + entity + "> ApplySorts("
            + "IQueryableBuilder<" + entity + "> query, List<SortDescriptor>? sorts)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    if (sorts is null || sorts.Count == 0)");
        Line(builder, NestedIndent + "    {");
        CrudQueryPlan.EmitDefaultOrderingReturn(builder, model);
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    foreach (var sort in sorts)");
        Line(builder, NestedIndent + "    {");
        CrudQueryPlan.EmitNullSortDescriptorGuard(builder, entityName);
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "        query = ApplySort(query, sort);");
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    return query;");
        Line(builder, NestedIndent + "}");

        Line(builder, string.Empty);
        Line(builder, NestedIndent + "private static IQueryableBuilder<" + entity + "> ApplySort("
            + "IQueryableBuilder<" + entity + "> query, SortDescriptor sort)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    switch (sort.Field)");
        Line(builder, NestedIndent + "    {");
        foreach (var name in cases)
        {
            Line(builder, TripleIndent + "case \"" + Escape(name) + "\" when sort.Direction == SortDirection.Ascending:");
            Line(builder, TripleIndent + "    return query.OrderBy(entity => entity." + name + ");");
            Line(builder, TripleIndent + "case \"" + Escape(name) + "\" when sort.Direction == SortDirection.Descending:");
            Line(builder, TripleIndent + "    return query.OrderByDescending(entity => entity." + name + ");");
        }

        CrudQueryPlan.EmitUnknownSortDefault(builder, entityName);
        Line(builder, NestedIndent + "    }");
        Line(builder, NestedIndent + "}");
    }

    private static string PalOrmSelector(CrudFieldModel field) =>
        field.IsNullable && field.Kind != CrudFieldKind.String
            ? "entity => (" + PalOrmNonNullableType(field) + ")entity." + field.Name
            : "entity => entity." + field.Name;

    private static string PalOrmNonNullableType(CrudFieldModel field) => field.Kind switch
    {
        CrudFieldKind.Int32 => "int",
        CrudFieldKind.Int64 => "long",
        CrudFieldKind.Decimal => "decimal",
        CrudFieldKind.Double => "double",
        CrudFieldKind.Bool => "bool",
        CrudFieldKind.Guid => "global::System.Guid",
        CrudFieldKind.DateTime => "global::System.DateTime",
        CrudFieldKind.Enum => field.EnumTypeDisplay!,
        _ => throw new InvalidOperationException(
            "Field '" + field.Name + "' has no non-nullable value form (kind " + field.Kind + ")."),
    };
}
