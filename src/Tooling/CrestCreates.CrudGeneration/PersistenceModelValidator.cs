#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4a S-A1: the one validation authority for entities consumed by persistence-backed CRUD
/// surfaces. It reads only <see cref="EntityCompilationModel"/> facts — never Roslyn symbols or
/// attribute data — so the analyzer and the build-time tool enforce the same contract from the same
/// interpretation (§5.3).
/// </summary>
public static class PersistenceModelValidator
{
    /// <summary>
    /// #197 P4 D7: the entity contract the PalORM typed query adapter depends on. The adapter emits
    /// typed fragments over the authored mapping, so the entity must carry [Table]/[Key] through the
    /// base chain, expose a storeable tenant column, keep filter/sort fields on mapped columns and use
    /// text-storable enums. Every violation is one CCCRUD009 diagnostic and no model is produced.
    /// </summary>
    public static IReadOnlyList<CrudGenerationDiagnostic> ValidatePalOrmContract(
        EntityCompilationModel entity,
        IReadOnlyList<string> filterableFields,
        IReadOnlyList<string> sortableFields,
        CrudSourceLocation location)
    {
        var issues = new List<CrudGenerationDiagnostic>();
        var display = entity.EntityDisplay;

        var tableName = entity.PalOrm?.TableName;
        if (entity.PalOrm is null || string.IsNullOrEmpty(tableName))
        {
            issues.Add(new CrudGenerationDiagnostic(
                CrudDiagnosticIds.QueryProviderUnsupported,
                $"Entity '{display}' has no authored PalORM [Table] annotation; the PalORM CRUD "
                + "adapter only maps authored annotation sets.",
                location));
            return issues;
        }

        // The contract authority is the authored mapped column set: public, readable, not an indexer
        // and not [NotMapped]. A setter is not required here — a missing one is reported below as its
        // own violation, not as a missing column.
        var mappedFields = entity.Fields
            .Where(field => field.IsPubliclyDeclared
                && !field.IsIndexer
                && field.HasGetter
                && !field.IsPalOrmNotMapped)
            .ToArray();

        var keys = mappedFields.Where(field => field.IsPalOrmKey).ToArray();
        if (keys.Length != 1)
        {
            issues.Add(new CrudGenerationDiagnostic(
                CrudDiagnosticIds.QueryProviderUnsupported,
                $"Entity '{display}' must declare exactly one PalORM [Key] among its mapped columns; "
                + $"found {keys.Length}.",
                location));
        }
        else if (!keys[0].HasAnySetter || keys[0].IsInitOnlySetter)
        {
            issues.Add(new CrudGenerationDiagnostic(
                CrudDiagnosticIds.QueryProviderUnsupported,
                $"The PalORM [Key] property '{keys[0].Name}' of '{display}' must have a non-init "
                + "public setter.",
                location));
        }

        if (entity.ImplementsMustHaveTenant)
        {
            var tenant = mappedFields.FirstOrDefault(field =>
                string.Equals(field.Name, "TenantId", StringComparison.Ordinal));
            if (tenant is null)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"Entity '{display}' implements IMustHaveTenant but has no mapped PalORM "
                    + "TenantId column.",
                    location));
            }
            else if (tenant.IsNullable)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"The PalORM TenantId column of '{display}' must not be nullable.",
                    location));
            }
        }

        var entityTableName = entity.CrestEntity.TableName;
        if (entityTableName is not null
            && !string.Equals(entityTableName, tableName, StringComparison.Ordinal))
        {
            issues.Add(new CrudGenerationDiagnostic(
                CrudDiagnosticIds.QueryProviderUnsupported,
                $"Entity '{display}' declares [Entity(TableName = \"{entityTableName}\")] but its "
                + $"PalORM [Table] names '{tableName}'; the mapping has one table authority.",
                location));
        }

        foreach (var fieldName in filterableFields.Concat(sortableFields).Distinct(StringComparer.Ordinal))
        {
            var field = mappedFields.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, fieldName, StringComparison.Ordinal));
            if (field is null)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"'{fieldName}' is not a mapped PalORM column of '{display}'; the typed query "
                    + "adapter cannot filter or sort on it.",
                    location));
                continue;
            }

            // The generated repository requires a non-init public setter for every mapped
            // filter/sort column; a get-only field would otherwise pass here and fail later at
            // column resolution.
            if (!field.HasAnySetter || field.IsInitOnlySetter)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"'{fieldName}' of '{display}' has no non-init public setter; PalORM "
                    + "materialization cannot map it.",
                    location));
                continue;
            }

            if (field.Kind != CrudFieldKind.Enum)
            {
                continue;
            }

            if (field.PalOrmStoreAsIncompatible)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"'{fieldName}' overrides PalORM enum storage; the generated CRUD contract "
                    + "filters and sorts enums as text.",
                    location));
            }

            if (field.EnumHasAliasedValues)
            {
                issues.Add(new CrudGenerationDiagnostic(
                    CrudDiagnosticIds.QueryProviderUnsupported,
                    $"'{fieldName}' uses enum '{field.EnumTypeName}' with aliased member values; PalORM "
                    + "text storage cannot round-trip aliases.",
                    location));
            }
        }

        return issues;
    }
}
