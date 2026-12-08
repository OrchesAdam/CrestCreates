using System.Collections.Generic;
using System.Linq;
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
            if (FindPalOrmAttribute(entityClass, "Table") is null)
            {
                return Diagnostic.Create(
                    PalOrmMappingMissing, location, entityClass.Name,
                    "no PalORM [Table] annotation was found (or the PalORM annotation types are unavailable)");
            }

            List<IPropertySymbol> mapped = GetMappedProperties(entityClass);
            List<IPropertySymbol> keys = mapped.Where(property => HasPalOrmAttribute(property, "Key")).ToList();
            if (keys.Count != 1)
            {
                return Diagnostic.Create(
                    PalOrmKeyInvalid, location, entityClass.Name,
                    $"expected exactly one [Key] property, found {keys.Count}");
            }

            IPropertySymbol key = keys[0];
            if (key.SetMethod is null || key.SetMethod.IsInitOnly)
            {
                return Diagnostic.Create(
                    PalOrmKeyInvalid, location, entityClass.Name,
                    $"key property '{key.Name}' must have a writable setter");
            }

            if (entityClass.AllInterfaces.Any(candidate => candidate.Name == "IMustHaveTenant"))
            {
                IPropertySymbol? tenantId = mapped.FirstOrDefault(property => property.Name == "TenantId");
                if (tenantId is null)
                {
                    return Diagnostic.Create(
                        PalOrmTenantShapeInvalid, location, entityClass.Name,
                        "TenantId is missing, not writable, or marked [NotMapped]");
                }

                if (IsNullable(tenantId.Type))
                {
                    return Diagnostic.Create(
                        PalOrmTenantShapeInvalid, location, entityClass.Name,
                        "TenantId must not be nullable");
                }
            }

            return null;
        }

        private static bool IsNullable(ITypeSymbol type)
            => type.NullableAnnotation == NullableAnnotation.Annotated
                || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

        private static List<IPropertySymbol> GetMappedProperties(INamedTypeSymbol entityClass)
        {
            var properties = new List<IPropertySymbol>();
            var names = new HashSet<string>(System.StringComparer.Ordinal);
            for (INamedTypeSymbol? current = entityClass; current is not null; current = current.BaseType)
            {
                foreach (ISymbol member in current.GetMembers())
                {
                    if (member is not IPropertySymbol property || property.IsStatic || property.IsIndexer)
                    {
                        continue;
                    }

                    if (!names.Add(property.Name))
                    {
                        continue;
                    }

                    if (property.GetMethod is null
                        || property.GetMethod.DeclaredAccessibility != Accessibility.Public
                        || property.SetMethod is null
                        || property.SetMethod.DeclaredAccessibility != Accessibility.Public)
                    {
                        continue;
                    }

                    if (HasPalOrmAttribute(property, "NotMapped"))
                    {
                        continue;
                    }

                    properties.Add(property);
                }
            }

            return properties;
        }

        private static AttributeData? FindPalOrmAttribute(ISymbol symbol, string attributeName)
            => symbol.GetAttributes().FirstOrDefault(attribute => IsPalOrmAttribute(attribute, attributeName));

        private static bool HasPalOrmAttribute(ISymbol symbol, string attributeName)
            => FindPalOrmAttribute(symbol, attributeName) is not null;

        private static bool IsPalOrmAttribute(AttributeData attribute, string attributeName)
            => attribute.AttributeClass is { } attributeClass
                && attributeClass.Name == attributeName + "Attribute"
                && attributeClass.ContainingNamespace?.ToDisplayString() == "PalORM";
    }
}
