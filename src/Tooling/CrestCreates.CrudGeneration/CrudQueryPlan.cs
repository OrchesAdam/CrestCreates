#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static CrestCreates.Tooling.CrudGeneration.CrudArtifactWriter;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// S-A5: the neutral query-plan skeleton every provider emitter reads from. The accepted
/// field/operator matrix, the stable default ordering, the bounded value readers and the
/// plan-rejection authority live here exactly once; the EfCore and PalORM emitters only choose how
/// a planned operation is expressed on their query medium. A provider can therefore never widen or
/// narrow what a consumer may ask for — it can only translate the same plan differently, and the
/// two providers reject the same requests with the same codes and messages.
/// </summary>
internal static class CrudQueryPlan
{
    /// <summary>One filterable field: the declared name plus the frozen field metadata.</summary>
    internal readonly record struct FieldCase(string Name, CrudFieldModel Field);

    /// <summary>The operator families a field kind supports, emitted in this order.</summary>
    internal enum OperatorFamily
    {
        Equality,
        Comparison,
        StringMatch,
        In,
    }

    private static readonly string[] EqualityOperators = ["Equals", "NotEquals"];

    private static readonly string[] ComparisonOperators =
        ["GreaterThan", "GreaterThanOrEqual", "LessThan", "LessThanOrEqual"];

    private static readonly string[] StringMatchOperators = ["Contains", "StartsWith", "EndsWith"];

    private static readonly string[] SetOperators = ["In", "NotIn"];

    private static readonly OperatorFamily[] ScalarFamilies =
        [OperatorFamily.Equality, OperatorFamily.Comparison, OperatorFamily.In];

    /// <summary>The descriptor guard inside the apply-loop (16 spaces: method, loop, guard body).</summary>
    private const string GuardIndent = NestedIndent + Indent + Indent;

    /// <summary>The filterable fields in declaration order, unsupported kinds and duplicates removed.</summary>
    internal static IReadOnlyList<FieldCase> FilterCases(CrudGenerationModel model)
    {
        var cases = new List<FieldCase>();
        foreach (var name in model.FilterableFields)
        {
            var field = model.ReadFields.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, name, StringComparison.Ordinal));
            if (field is null || field.Kind == CrudFieldKind.Unsupported || cases.Exists(item =>
                    string.Equals(item.Name, name, StringComparison.Ordinal)))
            {
                continue;
            }

            cases.Add(new FieldCase(name, field));
        }

        return cases;
    }

    /// <summary>The sortable field names in declaration order, unsupported kinds and duplicates removed.</summary>
    internal static IReadOnlyList<string> SortCaseNames(CrudGenerationModel model)
    {
        var cases = new List<string>();
        foreach (var name in model.SortableFields)
        {
            var field = model.ReadFields.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, name, StringComparison.Ordinal));
            if (field is null || field.Kind == CrudFieldKind.Unsupported
                || cases.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            cases.Add(name);
        }

        return cases;
    }

    /// <summary>
    /// The operator families a kind supports: strings compare and match text, booleans only compare
    /// for equality, identifiers and enums add set membership, every other bounded scalar supports
    /// ordering comparisons. Any other kind is a model defect and fails closed instead of emitting.
    /// </summary>
    internal static IReadOnlyList<OperatorFamily> OperatorFamilies(CrudFieldModel field) => field.Kind switch
    {
        CrudFieldKind.String =>
            [OperatorFamily.Equality, OperatorFamily.StringMatch, OperatorFamily.In],
        CrudFieldKind.Bool => [OperatorFamily.Equality],
        CrudFieldKind.Guid or CrudFieldKind.Enum => [OperatorFamily.Equality, OperatorFamily.In],
        CrudFieldKind.Int32 or CrudFieldKind.Int64 or CrudFieldKind.Decimal or CrudFieldKind.Double
            or CrudFieldKind.DateTime => ScalarFamilies,
        _ => throw new InvalidOperationException(
            "Field '" + field.Name + "' has no supported operator matrix (kind " + field.Kind + ")."),
    };

    internal static string[] OperatorNames(OperatorFamily family) => family switch
    {
        OperatorFamily.Equality => EqualityOperators,
        OperatorFamily.Comparison => ComparisonOperators,
        OperatorFamily.StringMatch => StringMatchOperators,
        OperatorFamily.In => SetOperators,
        _ => throw new InvalidOperationException("Unknown operator family '" + family + "'."),
    };

    /// <summary>
    /// §8: the stable default ordering — CreationTime descending with an Id descending tiebreak when
    /// the entity has CreationTime, otherwise Id descending.
    /// </summary>
    internal static string DefaultOrdering(CrudGenerationModel model) =>
        model.EntityHasCreationTime
            ? "query.OrderByDescending(entity => entity.CreationTime).ThenByDescending(entity => entity.Id)"
            : "query.OrderByDescending(entity => entity.Id)";

    /// <summary>The bounded FilterValueReader call for a field's frozen static kind.</summary>
    internal static string FilterValueReaderCall(CrudFieldModel field) => field.Kind switch
    {
        CrudFieldKind.String => "FilterValueReader.ReadString",
        CrudFieldKind.Bool => "FilterValueReader.ReadBool",
        CrudFieldKind.Int32 => "FilterValueReader.ReadInt32",
        CrudFieldKind.Int64 => "FilterValueReader.ReadInt64",
        CrudFieldKind.Decimal => "FilterValueReader.ReadDecimal",
        CrudFieldKind.Double => "FilterValueReader.ReadDouble",
        CrudFieldKind.Guid => "FilterValueReader.ReadGuid",
        CrudFieldKind.DateTime => "FilterValueReader.ReadDateTime",
        CrudFieldKind.Enum => "FilterValueReader.ReadEnum<" + field.EnumTypeDisplay + ">",
        _ => throw new InvalidOperationException(
            "Field '" + field.Name + "' has no typed filter reader (kind " + field.Kind + ")."),
    };

    /// <summary>The element type of the same-kind array a supported In/NotIn field reads.</summary>
    internal static string FilterArrayElementType(CrudFieldModel field) => field.Kind switch
    {
        CrudFieldKind.String => "string",
        CrudFieldKind.Int32 => "int",
        CrudFieldKind.Int64 => "long",
        CrudFieldKind.Decimal => "decimal",
        CrudFieldKind.Double => "double",
        CrudFieldKind.Guid => "global::System.Guid",
        CrudFieldKind.DateTime => "global::System.DateTime",
        CrudFieldKind.Enum => field.EnumTypeDisplay!,
        _ => throw new InvalidOperationException(
            "Field '" + field.Name + "' has no supported array reader (kind " + field.Kind + ")."),
    };

    /// <summary>One bounded scalar operation: read the value, then let the provider translate it.</summary>
    internal static void EmitScalarOperatorCase(
        StringBuilder builder,
        CrudFieldModel field,
        string operatorName,
        string terminalStatement)
    {
        Line(builder, TripleIndent + "case FilterOperator." + operatorName + ":");
        Line(builder, TripleIndent + "{");
        Line(builder, QuadIndent + "var value = " + FilterValueReaderCall(field) + "(filter.Value, filter.Field);");
        Line(builder, QuadIndent + terminalStatement);
        Line(builder, TripleIndent + "}");
    }

    /// <summary>One same-kind set operation: read the bounded array, then let the provider translate it.</summary>
    internal static void EmitArrayOperatorCase(
        StringBuilder builder,
        CrudFieldModel field,
        string operatorName,
        string terminalStatement)
    {
        Line(builder, TripleIndent + "case FilterOperator." + operatorName + ":");
        Line(builder, TripleIndent + "{");
        Line(builder, QuadIndent + "var values = FilterValueReader.ReadArray<" + FilterArrayElementType(field)
            + ">(filter.Value, filter.Field, " + FilterValueReaderCall(field) + ");");
        Line(builder, QuadIndent + terminalStatement);
        Line(builder, TripleIndent + "}");
    }

    /// <summary>The ApplyFilters loop with the null-descriptor rejection every provider must keep.</summary>
    internal static void EmitApplyFiltersMethod(
        StringBuilder builder,
        string queryType,
        string entityName,
        string summary)
    {
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "/// <summary>" + summary + "</summary>");
        Line(builder, NestedIndent + "private static " + queryType + " ApplyFilters(" + queryType
            + " query, List<FilterDescriptor>? filters)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    if (filters is null || filters.Count == 0)");
        Line(builder, NestedIndent + "    {");
        Line(builder, NestedIndent + "        return query;");
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    foreach (var filter in filters)");
        Line(builder, NestedIndent + "    {");
        EmitNullFilterDescriptorGuard(builder, entityName);
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "        query = ApplyFilter(query, filter);");
        Line(builder, NestedIndent + "    }");
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "    return query;");
        Line(builder, NestedIndent + "}");
    }

    /// <summary>The ApplyFilter dispatcher: every declared field name to its typed method, else reject.</summary>
    internal static void EmitApplyFilterDispatcher(
        StringBuilder builder,
        string queryType,
        IReadOnlyList<FieldCase> cases,
        string entityName)
    {
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "private static " + queryType + " ApplyFilter(" + queryType
            + " query, FilterDescriptor filter)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    switch (filter.Field)");
        Line(builder, NestedIndent + "    {");
        foreach (var item in cases)
        {
            Line(builder, TripleIndent + "case \"" + Escape(item.Name) + "\":");
            Line(builder, TripleIndent + "    return ApplyFilter_" + item.Name + "(query, filter);");
        }

        EmitUnknownFilterFieldDefault(builder, entityName);
        Line(builder, NestedIndent + "    }");
        Line(builder, NestedIndent + "}");
    }

    /// <summary>One field method header: the operator switch stays provider-owned, the frame is shared.</summary>
    internal static void EmitFilterFieldHeader(StringBuilder builder, string queryType, CrudFieldModel field)
    {
        Line(builder, string.Empty);
        Line(builder, NestedIndent + "private static " + queryType + " ApplyFilter_" + field.Name + "(" + queryType
            + " query, FilterDescriptor filter)");
        Line(builder, NestedIndent + "{");
        Line(builder, NestedIndent + "    switch (filter.Operator)");
        Line(builder, NestedIndent + "    {");
    }

    /// <summary>The unsupported-operator rejection every field method must end with.</summary>
    internal static void EmitFilterFieldFooter(StringBuilder builder, string entityName)
    {
        EmitUnsupportedFilterOperatorDefault(builder, entityName);
        Line(builder, NestedIndent + "    }");
        Line(builder, NestedIndent + "}");
    }

    /// <summary>The stable default ordering return, shared so both providers order identically.</summary>
    internal static void EmitDefaultOrderingReturn(StringBuilder builder, CrudGenerationModel model) =>
        Line(builder, NestedIndent + "        return " + DefaultOrdering(model) + ";");

    internal static void EmitNullFilterDescriptorGuard(StringBuilder builder, string entityName)
    {
        Line(builder, GuardIndent + "if (filter is null)");
        Line(builder, GuardIndent + "{");
        Line(builder, GuardIndent + "    throw new QueryPlanException(");
        Line(builder, GuardIndent + "        \"Crest.Crud.InvalidFilterField\",");
        Line(builder, GuardIndent + "        \"Filter descriptors of " + entityName + " must not be null.\");");
        Line(builder, GuardIndent + "}");
    }

    internal static void EmitNullSortDescriptorGuard(StringBuilder builder, string entityName)
    {
        Line(builder, GuardIndent + "if (sort is null)");
        Line(builder, GuardIndent + "{");
        Line(builder, GuardIndent + "    throw new QueryPlanException(");
        Line(builder, GuardIndent + "        \"Crest.Crud.InvalidSortField\",");
        Line(builder, GuardIndent + "        \"Sort descriptors of " + entityName + " must not be null.\");");
        Line(builder, GuardIndent + "}");
    }

    internal static void EmitUnknownFilterFieldDefault(StringBuilder builder, string entityName)
    {
        Line(builder, TripleIndent + "default:");
        Line(builder, TripleIndent + "    throw new QueryPlanException(");
        Line(builder, TripleIndent + "        \"Crest.Crud.InvalidFilterField\",");
        Line(builder, TripleIndent + "        \"Filter field '\" + filter.Field + \"' is not filterable on "
            + entityName + " by the generated query adapter.\");");
    }

    internal static void EmitUnsupportedFilterOperatorDefault(StringBuilder builder, string entityName)
    {
        Line(builder, TripleIndent + "default:");
        Line(builder, TripleIndent + "    throw new QueryPlanException(");
        Line(builder, TripleIndent + "        \"Crest.Crud.UnsupportedFilterOperator\",");
        Line(builder, TripleIndent + "        \"Filter operator '\" + filter.Operator + \"' is not supported for field '\" + "
            + "filter.Field + \"' of " + entityName + ".\");");
    }

    internal static void EmitUnknownSortDefault(StringBuilder builder, string entityName)
    {
        Line(builder, TripleIndent + "default:");
        Line(builder, TripleIndent + "    throw new QueryPlanException(");
        Line(builder, TripleIndent + "        \"Crest.Crud.InvalidSortField\",");
        Line(builder, TripleIndent + "        \"Sort field '\" + sort.Field + \"' with direction '\" + sort.Direction + \"' is not supported by the generated "
            + entityName + " query adapter.\");");
    }
}
