using System.Linq;
using CrestCreates.Tooling.CrudGeneration;
using Microsoft.CodeAnalysis;

namespace CrestCreates.CodeGenerator.RepositoryGenerator
{
    /// <summary>
    /// Frozen #130 diagnostics for generated repository requests that are outside the verified EF
    /// execution path, plus the #197-P4 PalORM shape gates. These are errors, not silent empty
    /// output or an EF fallback.
    /// </summary>
    internal static class RepositoryGeneratorDiagnostics
    {
        private static readonly DiagnosticDescriptor NonEfProvider = new(
            RepositoryGeneratorDiagnosticCodes.NonEfProviderNotSupported,
            "Generated repository provider is not supported",
            "Generated repositories are only supported for EF Core. The requested provider '{0}' on '{1}' must use the verified explicit asynchronous repository entry point.",
            "CodeGeneration",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor UnknownProvider = new(
            RepositoryGeneratorDiagnosticCodes.UnknownProvider,
            "Unknown ORM provider",
            "The ORM provider '{0}' requested by '{1}' is unknown. Generated repositories do not fall back to EF Core.",
            "CodeGeneration",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor PalOrmMappingMissing = new(
            RepositoryGeneratorDiagnosticCodes.PalOrmMappingMissing,
            "PalORM entity mapping is missing",
            "The PalORM repository requested by '{0}' requires the authored PalORM [Table] annotation on the entity: {1}",
            "CodeGeneration",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor PalOrmKeyInvalid = new(
            RepositoryGeneratorDiagnosticCodes.PalOrmKeyInvalid,
            "PalORM entity key is invalid",
            "The PalORM repository requested by '{0}' requires exactly one writable [Key] property: {1}",
            "CodeGeneration",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor PalOrmTenantShapeInvalid = new(
            RepositoryGeneratorDiagnosticCodes.PalOrmTenantShapeInvalid,
            "PalORM entity tenant column is invalid",
            "The PalORM repository requested by '{0}' is tenant-aware, so TenantId must be a mapped non-nullable column: {1}",
            "CodeGeneration",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static Diagnostic? Create(INamedTypeSymbol entityClass, string ormProvider)
        {
            var location = entityClass.Locations.FirstOrDefault() ?? Location.None;
            if (string.Equals(ormProvider, "EfCore", System.StringComparison.Ordinal))
            {
                return null;
            }

            if (string.Equals(ormProvider, "PalOrm", System.StringComparison.Ordinal))
            {
                return ValidatePalOrm(entityClass, location);
            }

            if (string.Equals(ormProvider, "FreeSql", System.StringComparison.Ordinal) ||
                string.Equals(ormProvider, "SqlSugar", System.StringComparison.Ordinal))
            {
                return Diagnostic.Create(NonEfProvider, location, ormProvider, entityClass.Name);
            }

            return Diagnostic.Create(UnknownProvider, location, ormProvider, entityClass.Name);
        }

        private static Diagnostic? ValidatePalOrm(INamedTypeSymbol entityClass, Location location)
        {
            var entity = EntityModelReader.Read(entityClass);

            if (entity.PalOrm?.HasDirectTableAnnotation != true)
            {
                return Diagnostic.Create(
                    PalOrmMappingMissing, location, entityClass.Name,
                    "no PalORM [Table] annotation was found (or the PalORM annotation types are unavailable)");
            }

            // The repository generator materializes only public get/set mapped columns; the model owns
            // the attribute facts while this gate keeps its frozen public-writable predicate.
            var mapped = entity.Fields
                .Where(field => !field.IsIndexer
                    && field.HasPublicGetter
                    && field.HasPublicSetter
                    && !field.IsPalOrmNotMapped)
                .ToArray();
            var keys = mapped.Where(field => field.IsPalOrmKey).ToArray();
            if (keys.Length != 1)
            {
                return Diagnostic.Create(
                    PalOrmKeyInvalid, location, entityClass.Name,
                    $"expected exactly one [Key] property, found {keys.Length}");
            }

            var key = keys[0];
            if (!key.HasAnySetter || key.IsInitOnlySetter)
            {
                return Diagnostic.Create(
                    PalOrmKeyInvalid, location, entityClass.Name,
                    $"key property '{key.Name}' must have a writable setter");
            }

            if (entityClass.AllInterfaces.Any(candidate => candidate.Name == "IMustHaveTenant"))
            {
                var tenantId = mapped.FirstOrDefault(field => field.Name == "TenantId");
                if (tenantId is null)
                {
                    return Diagnostic.Create(
                        PalOrmTenantShapeInvalid, location, entityClass.Name,
                        "TenantId is missing, not writable, or marked [NotMapped]");
                }

                if (tenantId.IsNullable)
                {
                    return Diagnostic.Create(
                        PalOrmTenantShapeInvalid, location, entityClass.Name,
                        "TenantId must not be nullable");
                }
            }

            return null;
        }
    }
}
