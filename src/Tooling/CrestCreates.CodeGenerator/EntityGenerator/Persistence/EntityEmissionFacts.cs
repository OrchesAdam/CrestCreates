#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using CrestCreates.Tooling.CrudGeneration;

namespace CrestCreates.CodeGenerator.EntityGenerator;

/// <summary>
/// #197 P4a S-A3: the entity facts the host and every persistence emitter read, extracted verbatim so
/// the emitters can stay Roslyn-only consumers of one implementation.
/// </summary>
internal static class EntityEmissionFacts
{
    internal static bool IsAudited(INamedTypeSymbol entityClass)
    {
        return entityClass.AllInterfaces.Any(i => i.Name == "IAuditedEntity" || i.Name == "IFullyAuditedEntity")
               || GetAttributeProperty(entityClass, "GenerateAuditing", true);
    }

    internal static bool IsFullyAudited(INamedTypeSymbol entityClass)
    {
        return entityClass.AllInterfaces.Any(i => i.Name == "IFullyAuditedEntity")
               || entityClass.BaseType?.Name == "FullyAuditedEntity"
               || entityClass.BaseType?.Name == "FullyAuditedAggregateRoot";
    }

    internal static string GetEntityIdType(INamedTypeSymbol entityClass)
    {
        // S-A1: the base-class identity fact is read once by the shared entity model; the default
        // for entities without a framework base stays "int".
        return EntityModelReader.Read(entityClass).Identity.FrameworkBaseIdDisplay ?? "int";
    }

    internal static bool HasAttribute(ISymbol symbol, string attributeName)
    {
        return symbol.GetAttributes().Any(attr =>
            attr.AttributeClass?.Name == attributeName || attr.AttributeClass?.Name == attributeName + "Attribute");
    }

    internal static T GetAttributeProperty<T>(ISymbol symbol, string propertyName, T defaultValue)
    {
        var attr = symbol.GetAttributes().FirstOrDefault(attr =>
            attr.AttributeClass?.Name == "EntityAttribute" || attr.AttributeClass?.Name == "Entity");

        if (attr == null) return defaultValue;

        var namedArg = attr.NamedArguments.FirstOrDefault(arg => arg.Key == propertyName);
        if (namedArg.Key != propertyName) return defaultValue;

        var typedConstant = namedArg.Value;

        if (typeof(T) == typeof(string[]) && typedConstant.Kind == TypedConstantKind.Array)
        {
            var values = typedConstant.Values
                .Select(v => v.Value?.ToString())
                .Where(v => v != null)
                .Cast<string>()
                .ToArray();
            return (T)(object)values;
        }

        if (typedConstant.Value is T value) return value;

        return defaultValue;
    }

    internal static List<IPropertySymbol> GetEntityProperties(INamedTypeSymbol entityClass)
    {
        return entityClass.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => p.DeclaredAccessibility == Accessibility.Public &&
                       !p.IsStatic &&
                       p.CanBeReferencedByName &&
                       p.Name != "Id")
            .ToList();
    }
}
