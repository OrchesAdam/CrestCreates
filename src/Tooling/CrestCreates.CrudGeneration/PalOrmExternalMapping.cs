#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>One mapped property of an external mapping declaration.</summary>
public sealed record PalOrmExternalMappingColumn(string PropertyName, string ColumnName);

/// <summary>
/// #197 P4a S-A6: the external mapping declaration of one entity, as carried by the
/// <c>*.palorm-mapping.json</c> AdditionalFiles protocol (schemaVersion 1). Emitted only from
/// <see cref="EntityCompilationModel"/> facts; the JSON writer is deterministic so the file content
/// is part of the build fingerprint.
/// <para>
/// Frozen wire contract per materialization kind (the internal canonical model keeps its nullable
/// representation; the wire has an explicit-absence representation):
/// <c>ObjectInitializer</c> omits the <c>factory</c> key entirely (absent = object initializer);
/// <c>StaticFactory</c> emits a valid factory method name; <c>Invalid</c> declarations are never
/// emitted (the precompile fails closed with CCCREPO006). A present-but-null or empty
/// <c>factory</c> is invalid protocol — crest.6 rejects it (PALORM065) — so the writer must omit the
/// key instead of writing a null placeholder.
/// </para>
/// </summary>
public sealed record PalOrmExternalMappingDeclaration(
    string TypeMetadataName,
    string TableName,
    string KeyPropertyName,
    string? FactoryMethodName,
    bool TenantAware,
    bool SoftDelete,
    IReadOnlyList<PalOrmExternalMappingColumn> Columns)
{
    public const int SchemaVersion = 1;

    public string ToJson()
    {
        var builder = new StringBuilder();
        builder.Append("{\"schemaVersion\":").Append(SchemaVersion).Append(",\"entities\":[");
        AppendEntityJson(builder);
        builder.Append("]}");
        return builder.ToString();
    }

    /// <summary>Multiple declarations serialize into one protocol document, sorted by type.</summary>
    public static string ToJson(IReadOnlyList<PalOrmExternalMappingDeclaration> declarations)
    {
        if (declarations.Count == 1)
        {
            return declarations[0].ToJson();
        }

        var ordered = declarations.OrderBy(item => item.TypeMetadataName, StringComparer.Ordinal).ToArray();
        var builder = new StringBuilder();
        builder.Append("{\"schemaVersion\":").Append(SchemaVersion).Append(",\"entities\":[");
        for (var i = 0; i < ordered.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            ordered[i].AppendEntityJson(builder);
        }

        builder.Append("]}");
        return builder.ToString();
    }

    private void AppendEntityJson(StringBuilder builder)
    {
        builder.Append("{\"type\":");
        AppendJsonString(builder, TypeMetadataName);
        builder.Append(",\"table\":");
        AppendJsonString(builder, TableName);
        builder.Append(",\"key\":");
        AppendJsonString(builder, KeyPropertyName);
        // crest.6 rejects a present-but-null factory, so the object-initializer strategy omits the
        // key entirely; the fork treats an absent factory as the object-initializer materialization.
        if (FactoryMethodName is not null)
        {
            builder.Append(",\"factory\":");
            AppendJsonString(builder, FactoryMethodName);
        }

        builder.Append(",\"tenantAware\":").Append(TenantAware ? "true" : "false");
        builder.Append(",\"softDelete\":").Append(SoftDelete ? "true" : "false");
        builder.Append(",\"columns\":[");
        for (var i = 0; i < Columns.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append("{\"property\":");
            AppendJsonString(builder, Columns[i].PropertyName);
            builder.Append(",\"column\":");
            AppendJsonString(builder, Columns[i].ColumnName);
            builder.Append('}');
        }

        builder.Append("]}");
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (char.IsControl(character))
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}

/// <summary>
/// #197 P4a S-A6: the one validation authority between <see cref="EntityCompilationModel"/> and the
/// external PalORM mapping declaration. It mirrors the fork-side contract (crest.6 F01–F04) from the
/// same model facts the analyzer reads, so a declaration that passes here is the declaration the
/// generator will accept — and every violation is a deterministic CCCREPO006 instead of a silent
/// partial mapping.
/// </summary>
public static class PalOrmExternalMappingContract
{
    public const string KeyPropertyName = EntityIdentityModel.DefaultIdMemberName;

    public static (PalOrmExternalMappingDeclaration? Declaration, IReadOnlyList<CrudGenerationDiagnostic> Issues)
        CreateDeclaration(
            EntityCompilationModel entity,
            string tableName,
            CrudSourceLocation location,
            bool entityInCurrentCompilation = false)
    {
        var issues = new List<CrudGenerationDiagnostic>();
        var display = entity.EntityDisplay;

        if (string.IsNullOrWhiteSpace(tableName) || tableName.Any(char.IsControl))
        {
            issues.Add(Error($"Entity '{display}' maps to an invalid table name '{tableName}'.", location));
            return (null, issues);
        }

        if (entity.ImplementsSoftDelete)
        {
            // The protocol soft-delete shape is a single nullable deleted_at timestamp; Crest's
            // ISoftDelete carries IsDeleted plus DeletionTime, so a half-mapped flag would drift.
            issues.Add(Error(
                $"Entity '{display}' implements ISoftDelete, which the external mapping protocol "
                + "cannot express from the Crest soft-delete pair.",
                location));
        }

        var columns = new List<PalOrmExternalMappingColumn>();
        var fieldsByColumn = new Dictionary<string, EntityFieldModel>(StringComparer.Ordinal);
        foreach (var field in entity.Fields)
        {
            if (!IsMappedColumn(field))
            {
                continue;
            }

            if (field.Kind == CrudFieldKind.Unsupported)
            {
                issues.Add(Error(
                    $"Property '{field.Name}' of '{display}' has type '{field.TypeDisplay}', which the "
                    + "external PalORM mapping cannot store.",
                    location));
                continue;
            }

            var columnName = string.IsNullOrWhiteSpace(field.PalOrmColumnName)
                ? ToSnakeCase(field.Name)
                : field.PalOrmColumnName!;
            if (columnName.Any(char.IsControl))
            {
                issues.Add(Error(
                    $"Property '{field.Name}' of '{display}' maps to an invalid column name.",
                    location));
                continue;
            }

            if (fieldsByColumn.TryGetValue(columnName, out var existing))
            {
                issues.Add(Error(
                    $"Properties '{existing.Name}' and '{field.Name}' of '{display}' both map to "
                    + $"column '{columnName}'; the mapping has one column per property.",
                    location));
                continue;
            }

            fieldsByColumn.Add(columnName, field);
            columns.Add(new PalOrmExternalMappingColumn(field.Name, columnName));
        }

        if (columns.Count == 0)
        {
            issues.Add(Error($"Entity '{display}' exposes no storable mapped column.", location));
            return (null, issues);
        }

        var keyField = entity.Fields.FirstOrDefault(field =>
            string.Equals(field.Name, KeyPropertyName, StringComparison.Ordinal)
            && IsMappedColumn(field));
        if (keyField is null)
        {
            issues.Add(Error(
                $"Entity '{display}' has no mapped '{KeyPropertyName}' property; the external mapping "
                + "needs the entity identity as its primary key.",
                location));
        }
        else if (keyField.IsNullable)
        {
            issues.Add(Error(
                $"The identity property '{KeyPropertyName}' of '{display}' must not be nullable.",
                location));
        }

        if (string.IsNullOrEmpty(entity.Identity.ResolvedIdTypeDisplay))
        {
            issues.Add(Error($"Entity '{display}' has no resolvable identity type.", location));
        }

        if (entity.ImplementsMustHaveTenant)
        {
            if (!fieldsByColumn.TryGetValue("tenant_id", out var tenantField))
            {
                issues.Add(Error(
                    $"Entity '{display}' implements IMustHaveTenant but its mapping has no 'tenant_id' "
                    + "column.",
                    location));
            }
            else
            {
                if (!string.Equals(tenantField.Name, "TenantId", StringComparison.Ordinal))
                {
                    issues.Add(Error(
                        $"The 'tenant_id' column of '{display}' must map the TenantId property, not "
                        + $"'{tenantField.Name}'.",
                        location));
                }

                if (tenantField.IsNullable)
                {
                    issues.Add(Error(
                        $"The TenantId property of '{display}' must not be nullable.",
                        location));
                }
            }
        }

        ValidateMaterialization(entity, columns, entityInCurrentCompilation, location, issues);

        if (issues.Count > 0)
        {
            return (null, issues);
        }

        var declaration = new PalOrmExternalMappingDeclaration(
            TypeMetadataName: BuildMetadataName(entity),
            TableName: tableName,
            KeyPropertyName: KeyPropertyName,
            FactoryMethodName: entity.Materialization.Kind == EntityMaterializationKind.StaticFactory
                ? entity.Materialization.FactoryMethodName
                : null,
            TenantAware: entity.ImplementsMustHaveTenant,
            SoftDelete: false,
            Columns: columns);
        return (declaration, issues);
    }

    /// <summary>
    /// The mapped column set: public read surface, no indexer, not <c>[PalORM.NotMapped]</c> and not a
    /// navigation. Serialization members (DomainEvents) never reach this model.
    /// </summary>
    public static bool IsMappedColumn(EntityFieldModel field) =>
        field.HasPublicGetter
        && !field.IsIndexer
        && !field.IsPalOrmNotMapped
        && !field.IsNavigation;

    private static void ValidateMaterialization(
        EntityCompilationModel entity,
        IReadOnlyList<PalOrmExternalMappingColumn> columns,
        bool entityInCurrentCompilation,
        CrudSourceLocation location,
        List<CrudGenerationDiagnostic> issues)
    {
        var materialization = entity.Materialization;
        var display = entity.EntityDisplay;

        if (materialization.Kind == EntityMaterializationKind.Invalid)
        {
            issues.Add(Error(
                $"Entity '{display}' has an invalid [EntityMaterializer] declaration: "
                + (materialization.InvalidDetail ?? "the annotation set is unusable") + ".",
                location));
            return;
        }

        if (materialization.Kind == EntityMaterializationKind.ObjectInitializer)
        {
            if (!materialization.HasPublicParameterlessConstructor)
            {
                issues.Add(Error(
                    $"Entity '{display}' has no public parameterless constructor and no "
                    + "[EntityMaterializer] static factory; persistence cannot materialize it.",
                    location));
                return;
            }

            foreach (var column in columns)
            {
                var field = entity.Fields.First(candidate =>
                    string.Equals(candidate.Name, column.PropertyName, StringComparison.Ordinal));
                var settable = field.HasPublicSetter
                    || (entityInCurrentCompilation && field.HasInternalSetter);
                if (!settable)
                {
                    issues.Add(Error(
                        $"Property '{field.Name}' of '{display}' has no reachable setter; declare an "
                        + "[EntityMaterializer] static factory instead of object-initializer materialization.",
                        location));
                }
            }

            return;
        }

        var parameters = materialization.FactoryParameters;
        var factoryName = materialization.FactoryMethodName ?? "<factory>";
        if (parameters.Count != columns.Count)
        {
            issues.Add(Error(
                $"The [EntityMaterializer] factory '{factoryName}' of '{display}' must accept every "
                + $"mapped property exactly once (parameters: {parameters.Count}, mapped columns: "
                + $"{columns.Count}).",
                location));
            return;
        }

        var byPropertyName = columns.ToDictionary(
            column => column.PropertyName,
            column => column,
            StringComparer.Ordinal);
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            var matches = columns
                .Where(column => string.Equals(
                    column.PropertyName, parameter.Name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length == 0)
            {
                issues.Add(Error(
                    $"The [EntityMaterializer] parameter '{parameter.Name}' of '{display}' has no "
                    + "matching mapped property.",
                    location));
                continue;
            }

            if (matches.Length > 1)
            {
                issues.Add(Error(
                    $"The [EntityMaterializer] parameter '{parameter.Name}' of '{display}' matches "
                    + "multiple mapped properties case-insensitively and is ambiguous.",
                    location));
                continue;
            }

            var column = matches[0];
            if (!consumed.Add(column.PropertyName))
            {
                issues.Add(Error(
                    $"The [EntityMaterializer] factory '{factoryName}' of '{display}' consumes column "
                    + $"'{column.ColumnName}' more than once.",
                    location));
                continue;
            }

            var field = entity.Fields.First(candidate =>
                string.Equals(candidate.Name, byPropertyName[column.PropertyName].PropertyName, StringComparison.Ordinal));
            if (!string.Equals(
                    parameter.TypeQualifiedDisplay, field.TypeQualifiedDisplay, StringComparison.Ordinal)
                || parameter.IsNullable != field.IsNullable)
            {
                issues.Add(Error(
                    $"The [EntityMaterializer] parameter '{parameter.Name}' type "
                    + $"'{parameter.TypeQualifiedDisplay}' does not match the mapped property "
                    + $"'{field.Name}' type '{field.TypeDisplay}' (CLR type and nullability must "
                    + "match exactly).",
                    location));
            }
        }

        if (consumed.Count != columns.Count && issues.Count == 0)
        {
            issues.Add(Error(
                $"The [EntityMaterializer] factory '{factoryName}' of '{display}' must consume every "
                + "mapped property exactly once.",
                location));
        }
    }

    /// <summary>
    /// <c>ClrNamespace.Type</c>; nested types are rejected by the declaration transport, so the
    /// metadata name is the namespace-qualified name. Generic entities cannot be resolved by
    /// <c>GetTypeByMetadataName</c> without type arguments and are rejected upstream.
    /// </summary>
    private static string BuildMetadataName(EntityCompilationModel entity) =>
        string.IsNullOrEmpty(entity.EntityNamespace)
            ? entity.EntityClassName
            : entity.EntityNamespace + "." + entity.EntityClassName;

    /// <summary>
    /// The deterministic column convention: <c>Id</c> → <c>id</c>, <c>TenantId</c> → <c>tenant_id</c>.
    /// Authored <c>[PalORM.Column]</c> names override it when present.
    /// </summary>
    public static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (char.IsUpper(character))
            {
                if (index > 0)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static CrudGenerationDiagnostic Error(string message, CrudSourceLocation location) =>
        new(CrudDiagnosticIds.ExternalMappingInvalid, message, location);
}
