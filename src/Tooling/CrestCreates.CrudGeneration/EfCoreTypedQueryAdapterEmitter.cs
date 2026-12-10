#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using static CrestCreates.Tooling.CrudGeneration.CrudArtifactWriter;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// §8: the EfCore translation of the neutral <see cref="CrudQueryPlan"/>. Filters and sorts resolve
/// through static switches over the field name to strongly-typed lambdas; filter values are read with
/// <c>FilterValueReader</c> per the field's frozen static kind; paging uses the existing
/// <c>PagedRequestDto</c> bounds. Unknown or non-supported fields, unsupported operators and invalid
/// sort directions are rejected with <c>QueryPlanException</c> before the query executes — no
/// reflection, no dynamic LINQ and no unfiltered fallback.
/// </summary>
internal static class EfCoreTypedQueryAdapterEmitter
{
    private static readonly IReadOnlyList<string> TypedQueryAdapterUsings =
    [
        "using System;",
        "using System.Collections.Generic;",
        "using System.Linq;",
        "using CrestCreates.Application.Contracts.DTOs.Common;",
        "using CrestCreates.Application.Contracts.Query;",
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
        OpenNamespace(builder, model.ImplementationNamespace, TypedQueryAdapterUsings);

        Line(builder, Indent + "/// <summary>");
        Line(builder, Indent + "/// §8: the compile-time typed query adapter of the generated " + entityName
            + " CRUD search.");
        Line(builder, Indent + "/// Field names resolve through static switches to strongly-typed lambdas, filter values are");
        Line(builder, Indent + "/// read with FilterValueReader per the field's static CLR kind, and unknown or non-supported");
        Line(builder, Indent + "/// fields, operators or sort directions are rejected with QueryPlanException before the query");
        Line(builder, Indent + "/// executes. No reflection and no dynamic LINQ participate in this path.");
        Line(builder, Indent + "/// </summary>");
        Line(builder, Indent + "internal static class " + adapter);
        Line(builder, Indent + "{");

        EmitAdapterExecute(builder, entity, listRequest, readDto, mappings);
        EmitAdapterFilters(builder, model, entity, entityName);
        EmitAdapterSorts(builder, model, entity, entityName);

        Line(builder, Indent + "}");
        CloseNamespace(builder);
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
        Line(builder, NestedIndent + "public static PagedResultDto<" + readDto + "> Execute(");
        Line(builder, NestedIndent + "    IQueryable<" + entity + "> query,");
        Line(builder, NestedIndent + "    " + listRequest + " input)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    ArgumentNullException.ThrowIfNull(query);");
        Line(builder, NestedIndent + "    ArgumentNullException.ThrowIfNull(input);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    query = ApplyFilters(query, input.Filters);");
        Line(builder, NestedIndent + "    query = ApplySorts(query, input.Sorts);");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    var totalCount = query.Count();");
        Line(builder, NestedIndent + "    var entities = query.Skip(input.GetSkipCount()).Take(input.PageSize).ToList();");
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
        var queryType = "IQueryable<" + entity + ">";
        var cases = CrudQueryPlan.FilterCases(model);

        CrudQueryPlan.EmitApplyFiltersMethod(
            builder,
            queryType,
            entityName,
            "Applies every request filter; a field without a supported typed reader is rejected, never ignored.");
        CrudQueryPlan.EmitApplyFilterDispatcher(builder, queryType, cases, entityName);

        foreach (var item in cases)
        {
            EmitAdapterFilterField(builder, queryType, entity, entityName, item.Field);
        }
    }

    private static void EmitAdapterFilterField(
        StringBuilder builder,
        string queryType,
        string entity,
        string entityName,
        CrudFieldModel field)
    {
        var member = "entity." + field.Name;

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
                        "return query.Where(entity => " + InExpression(field, member, operatorName) + ");");
                    continue;
                }

                var expression = family switch
                {
                    CrudQueryPlan.OperatorFamily.Equality => EqualityExpression(field, member, operatorName),
                    CrudQueryPlan.OperatorFamily.Comparison => ComparisonExpression(field, member, operatorName),
                    CrudQueryPlan.OperatorFamily.StringMatch => StringMatchExpression(field, member, operatorName),
                    _ => throw new InvalidOperationException(
                        "Field '" + field.Name + "' emitted an unexpected operator family '" + family + "'."),
                };
                CrudQueryPlan.EmitScalarOperatorCase(
                    builder,
                    field,
                    operatorName,
                    "return query.Where(entity => " + expression + ");");
            }
        }

        if (field.IsNullable)
        {
            EmitNullCases(builder, field, member);
        }

        CrudQueryPlan.EmitFilterFieldFooter(builder, entityName);
    }

    /// <summary>
    /// Equals/NotEquals for every supported kind; the reader call fixes the value's static type.
    /// <see cref="decimal"/> filters are emitted operator-free on purpose: the runtime resolves
    /// user-defined operators for <c>==</c> inside expression trees by reflection, and that resolution
    /// deterministically fails under NativeAOT (S4 native gate probe: only decimal-eq/gt fail while
    /// member Equals/CompareTo construct fine). The semantics are identical.
    /// </summary>
    private static string EqualityExpression(CrudFieldModel field, string member, string operatorName)
    {
        if (field.Kind != CrudFieldKind.Decimal)
        {
            return member + (operatorName == "Equals" ? " == " : " != ") + "value";
        }

        var target = field.IsNullable ? member + ".Value" : member;
        return field.IsNullable
            ? operatorName == "Equals"
                ? member + ".HasValue && " + target + ".Equals(value)"
                : "!" + member + ".HasValue || !" + target + ".Equals(value)"
            : (operatorName == "Equals" ? string.Empty : "!") + target + ".Equals(value)";
    }

    private static string ComparisonExpression(CrudFieldModel field, string member, string operatorName)
    {
        var comparison = operatorName switch
        {
            "GreaterThan" => ">",
            "GreaterThanOrEqual" => ">=",
            "LessThan" => "<",
            "LessThanOrEqual" => "<=",
            _ => throw new InvalidOperationException("Unexpected comparison operator '" + operatorName + "'."),
        };

        if (field.Kind != CrudFieldKind.Decimal)
        {
            return member + " " + comparison + " value";
        }

        var target = field.IsNullable ? member + ".Value" : member;
        var compare = target + ".CompareTo(value) " + comparison + " 0";
        return field.IsNullable ? member + ".HasValue && " + compare : compare;
    }

    private static string StringMatchExpression(CrudFieldModel field, string member, string method) =>
        (field.IsNullable ? member + " != null && " : string.Empty) + member + "." + method + "(value)";

    /// <summary>
    /// In/NotIn read a same-kind scalar array with the field's own reader. Nullable fields keep an
    /// explicit null branch: a null member is never "in" a set, and "not in" keeps the null rows.
    /// </summary>
    private static string InExpression(CrudFieldModel field, string member, string operatorName)
    {
        var positive = operatorName == "In";
        if (!field.IsNullable)
        {
            return (positive ? string.Empty : "!") + "values.Contains(" + member + ")";
        }

        if (field.Kind == CrudFieldKind.String)
        {
            return positive
                ? member + " != null && values.Contains(" + member + ")"
                : member + " == null || !values.Contains(" + member + ")";
        }

        return positive
            ? member + ".HasValue && values.Contains(" + member + ".Value)"
            : "!" + member + ".HasValue || !values.Contains(" + member + ".Value)";
    }

    private static void EmitNullCases(StringBuilder builder, CrudFieldModel field, string member)
    {
        // Nullable decimal uses the HasValue form as well: the S4 native probe showed decimal's
        // user-defined operators cannot be resolved inside AOT expression trees, and `== null` on a
        // nullable decimal takes the same operator resolution path.
        if (field.Kind == CrudFieldKind.Decimal)
        {
            Line(builder, TripleIndent + "case FilterOperator.IsNull:");
            Line(builder, TripleIndent + "    return query.Where(entity => !" + member + ".HasValue);");
            Line(builder, TripleIndent + "case FilterOperator.IsNotNull:");
            Line(builder, TripleIndent + "    return query.Where(entity => " + member + ".HasValue);");
            return;
        }

        Line(builder, TripleIndent + "case FilterOperator.IsNull:");
        Line(builder, TripleIndent + "    return query.Where(entity => " + member + " == null);");
        Line(builder, TripleIndent + "case FilterOperator.IsNotNull:");
        Line(builder, TripleIndent + "    return query.Where(entity => " + member + " != null);");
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
        Line(builder, NestedIndent + "private static IQueryable<" + entity + "> ApplySorts("
            + "IQueryable<" + entity + "> query, List<SortDescriptor>? sorts)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    if (sorts is null || sorts.Count == 0)");
        Line(builder, NestedIndent + "    {");
        CrudQueryPlan.EmitDefaultOrderingReturn(builder, model);
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    IOrderedQueryable<" + entity + ">? ordered = null;");
        Line(builder, NestedIndent + "    foreach (var sort in sorts)");
        Line(builder, NestedIndent + "    {");
        CrudQueryPlan.EmitNullSortDescriptorGuard(builder, entityName);
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "        ordered = ApplySort(query, ordered, sort);");
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    return ordered ?? query;");
        Line(builder, NestedIndent + "}");

        Line(builder, string.Empty);
        Line(builder, NestedIndent + "private static IOrderedQueryable<" + entity + "> ApplySort(");
        Line(builder, NestedIndent + "    IQueryable<" + entity + "> source,");
        Line(builder, NestedIndent + "    IOrderedQueryable<" + entity + ">? ordered,");
        Line(builder, NestedIndent + "    SortDescriptor sort)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    switch (sort.Field)");
        Line(builder, NestedIndent + "    {");
        foreach (var name in cases)
        {
            Line(builder, TripleIndent + "case \"" + Escape(name) + "\" when sort.Direction == SortDirection.Ascending:");
            Line(builder, TripleIndent + "    return ordered is null");
            Line(builder, TripleIndent + "        ? source.OrderBy(entity => entity." + name + ")");
            Line(builder, TripleIndent + "        : ordered.ThenBy(entity => entity." + name + ");");
            Line(builder, TripleIndent + "case \"" + Escape(name) + "\" when sort.Direction == SortDirection.Descending:");
            Line(builder, TripleIndent + "    return ordered is null");
            Line(builder, TripleIndent + "        ? source.OrderByDescending(entity => entity." + name + ")");
            Line(builder, TripleIndent + "        : ordered.ThenByDescending(entity => entity." + name + ");");
        }

        CrudQueryPlan.EmitUnknownSortDefault(builder, entityName);
        Line(builder, NestedIndent + "    }");
        Line(builder, NestedIndent + "}");
    }
}
