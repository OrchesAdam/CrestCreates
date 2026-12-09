#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4a S-A1: the one reader that interprets entity persistence attributes into
/// <see cref="EntityCompilationModel"/>. The CRUD model builder, the persistence validator and the
/// entity source generator consume this model instead of parsing attributes themselves, so the
/// interpretation (identity, [Entity], [PalORM.Table]/[Key]/[Column]/[NotMapped], field roles)
/// exists exactly once.
/// </summary>
public static class EntityModelReader
{
    private const string ConcurrencyStampInterfaceFullName =
        "CrestCreates.Domain.Shared.Entities.Auditing.IHasConcurrencyStamp";

    /// <summary>#197 P4: the PalORM tenant marker the repository generator and the adapter contract validate.</summary>
    private const string PalOrmTenantInterfaceFullName =
        "CrestCreates.Domain.Shared.Entities.Auditing.IMustHaveTenant";

    /// <summary>#197 P4a S-A6: the soft-delete marker the external-mapping contract reads.</summary>
    private const string SoftDeleteInterfaceFullName =
        "CrestCreates.Domain.Shared.Entities.Auditing.ISoftDelete";

    private const string EntityMaterializerAttributeNamespace = "CrestCreates.Domain.Shared.Attributes";

    private const string CrestEntityAttributeNamespace = "CrestCreates.Domain.Shared.Attributes";

    private const string CrudExposureEnumFullName = "CrestCreates.Domain.Shared.Attributes.CrudExposure";

    private const string DomainEntityNamespace = "CrestCreates.Domain.Entities";

    private const string AggregateRootInterfaceFullName = "CrestCreates.Domain.Entities.IAggregateRoot";

    private const string PalOrmNamespace = "PalORM";

    private static readonly IReadOnlyList<string> FrameworkIdBaseNames =
    [
        "Entity", "AggregateRoot", "AuditedEntity", "AuditedAggregateRoot",
        "FullyAuditedEntity", "FullyAuditedAggregateRoot",
    ];

    private static readonly IReadOnlyList<string> AggregateBaseNames =
    [
        "AggregateRoot", "AuditedAggregateRoot", "FullyAuditedAggregateRoot",
    ];

    public static EntityCompilationModel Read(INamedTypeSymbol entityType)
    {
        var fields = ReadFields(entityType);
        return new EntityCompilationModel
        {
            EntityClassName = entityType.Name,
            EntityNamespace = entityType.ContainingNamespace.ToDisplayString(),
            EntityDisplay = entityType.ToDisplayString(),
            EntityQualifiedDisplay = entityType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Identity = ReadIdentity(entityType),
            CrestEntity = ReadCrestEntityAttribute(entityType),
            PalOrm = ReadPalOrmTable(entityType),
            InheritanceChain = BuildInheritanceChain(entityType),
            Fields = fields,
            ImplementsMustHaveTenant = ImplementsInterface(entityType, PalOrmTenantInterfaceFullName),
            ImplementsConcurrencyStamp = ImplementsInterface(entityType, ConcurrencyStampInterfaceFullName),
            ImplementsSoftDelete = ImplementsInterface(entityType, SoftDeleteInterfaceFullName),
            Materialization = ReadMaterialization(entityType),
            IsAggregateRoot = IsAggregateRoot(entityType),
        };
    }

    /// <summary>
    /// #197 P4a S-A6: reads the authored materializer facts. The annotation set is interpreted exactly
    /// once: at most one <c>[EntityMaterializer]</c>, and it must be a public, non-generic, static
    /// factory returning the entity type itself with by-value parameters. The fork-side contract
    /// additionally resolves the factory by name in the declaring type, so a same-named eligible
    /// overload makes the reference ambiguous and is rejected here instead of at generation time.
    /// </summary>
    private static EntityMaterializationModel ReadMaterialization(INamedTypeSymbol entityType)
    {
        var annotated = entityType.GetMembers()
            .OfType<IMethodSymbol>()
            .Where(method => method.GetAttributes().Any(IsEntityMaterializerAttribute))
            .ToArray();
        var hasPublicParameterlessConstructor = entityType.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 0
            && constructor.DeclaredAccessibility == Accessibility.Public);

        if (annotated.Length == 0)
        {
            return new EntityMaterializationModel
            {
                Kind = EntityMaterializationKind.ObjectInitializer,
                HasPublicParameterlessConstructor = hasPublicParameterlessConstructor,
            };
        }

        if (annotated.Length > 1)
        {
            return new EntityMaterializationModel
            {
                Kind = EntityMaterializationKind.Invalid,
                HasPublicParameterlessConstructor = hasPublicParameterlessConstructor,
                InvalidDetail = "multiple [EntityMaterializer] methods are declared; exactly one factory is allowed",
            };
        }

        var factory = annotated[0];
        var invalid = DescribeInvalidFactory(entityType, factory);
        if (invalid is not null)
        {
            return new EntityMaterializationModel
            {
                Kind = EntityMaterializationKind.Invalid,
                HasPublicParameterlessConstructor = hasPublicParameterlessConstructor,
                InvalidDetail = invalid,
            };
        }

        return new EntityMaterializationModel
        {
            Kind = EntityMaterializationKind.StaticFactory,
            FactoryMethodName = factory.Name,
            FactoryParameters = factory.Parameters
                .Select(parameter => new EntityMaterializationParameterModel
                {
                    Name = parameter.Name,
                    TypeQualifiedDisplay = parameter.Type
                        .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    IsNullable = IsNullableType(parameter.Type),
                })
                .ToArray(),
            HasPublicParameterlessConstructor = hasPublicParameterlessConstructor,
        };
    }

    private static string? DescribeInvalidFactory(INamedTypeSymbol entityType, IMethodSymbol factory)
    {
        if (!factory.IsStatic)
        {
            return $"the [EntityMaterializer] method '{factory.Name}' must be static";
        }

        if (factory.IsGenericMethod)
        {
            return $"the [EntityMaterializer] method '{factory.Name}' must be non-generic";
        }

        if (factory.DeclaredAccessibility != Accessibility.Public)
        {
            return $"the [EntityMaterializer] method '{factory.Name}' must be public";
        }

        if (!SymbolEqualityComparer.Default.Equals(factory.ReturnType, entityType))
        {
            return $"the [EntityMaterializer] method '{factory.Name}' must return '{entityType.Name}'";
        }

        var byRef = factory.Parameters.FirstOrDefault(parameter => parameter.RefKind != RefKind.None);
        if (byRef is not null)
        {
            return $"the [EntityMaterializer] parameter '{byRef.Name}' must be by-value";
        }

        // The generator resolves the factory by name in the declaring type; a same-named eligible
        // overload (public, static, non-generic, class-returning) is an ambiguous declaration.
        var eligibleOverloads = entityType.GetMembers(factory.Name)
            .OfType<IMethodSymbol>()
            .Count(method => method.IsStatic
                && !method.IsGenericMethod
                && method.DeclaredAccessibility == Accessibility.Public
                && method.ReturnType.TypeKind == TypeKind.Class);
        if (eligibleOverloads > 1)
        {
            return $"the [EntityMaterializer] factory name '{factory.Name}' has {eligibleOverloads} eligible overloads; "
                + "the factory must be unambiguous";
        }

        return null;
    }

    private static bool IsEntityMaterializerAttribute(AttributeData data) =>
        data.AttributeClass is { } attributeClass
        && attributeClass.Name == "EntityMaterializerAttribute"
        && attributeClass.ContainingNamespace?.ToDisplayString() == EntityMaterializerAttributeNamespace;

    private static EntityIdentityModel ReadIdentity(INamedTypeSymbol entityType)
    {
        var entityInterface = entityType.AllInterfaces.FirstOrDefault(@interface =>
            @interface.OriginalDefinition.MetadataName == "IEntity`1"
            && @interface.OriginalDefinition.ContainingNamespace?.ToDisplayString()
                == "CrestCreates.Domain.Shared.Entities");
        INamedTypeSymbol? interfaceId = null;
        if (entityInterface is not null && entityInterface.TypeArguments.Length == 1)
        {
            interfaceId = entityInterface.TypeArguments[0] as INamedTypeSymbol;
        }

        var idProperty = FindProperty(entityType, EntityIdentityModel.DefaultIdMemberName);
        var idPropertyType = idProperty?.Type as INamedTypeSymbol;

        // The CRUD authority resolves IEntity<TId> first; the Id member is only the fallback when the
        // entity does not implement the interface. An unnameable type argument is no identity.
        var resolved = entityInterface is not null && entityInterface.TypeArguments.Length == 1
            ? interfaceId
            : idPropertyType;

        return new EntityIdentityModel
        {
            ResolvedIdTypeDisplay = resolved?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                ?? string.Empty,
            ResolvedIdTypeShortDisplay = resolved?.ToDisplayString() ?? string.Empty,
            EntityInterfaceIdDisplay = interfaceId?.ToDisplayString(),
            FrameworkBaseIdDisplay = ReadFrameworkBaseId(entityType),
            IdPropertyTypeDisplay = idPropertyType?.ToDisplayString(),
            IdDeclaringTypeFullName = idProperty?.ContainingType
                .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            ImplementsEntityInterface = entityInterface is not null,
            WireKind = resolved is null ? null : ResolveIdWireKind(resolved),
        };
    }

    /// <summary>The id type the entity source generator reads from the framework base class chain.</summary>
    private static string? ReadFrameworkBaseId(INamedTypeSymbol entityType)
    {
        for (var baseType = entityType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (FrameworkIdBaseNames.Contains(baseType.Name, StringComparer.Ordinal)
                && baseType.TypeArguments.Length > 0)
            {
                return baseType.TypeArguments[0].ToDisplayString();
            }
        }

        return null;
    }

    /// <summary>
    /// §7.4: the route identity is parsed statically by the generated binder. Only identities with a
    /// bounded, culture-invariant parse surface are supported.
    /// </summary>
    private static CrudIdWireKind? ResolveIdWireKind(INamedTypeSymbol idType)
    {
        // Guid is not a C# special type, so it is matched by its runtime identity.
        if (idType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == "global::System.Guid")
        {
            return CrudIdWireKind.Guid;
        }

        return idType.SpecialType switch
        {
            SpecialType.System_String => CrudIdWireKind.String,
            SpecialType.System_Int16 => CrudIdWireKind.Int16,
            SpecialType.System_Int32 => CrudIdWireKind.Int32,
            SpecialType.System_Int64 => CrudIdWireKind.Int64,
            SpecialType.System_UInt16 => CrudIdWireKind.UInt16,
            SpecialType.System_UInt32 => CrudIdWireKind.UInt32,
            SpecialType.System_UInt64 => CrudIdWireKind.UInt64,
            SpecialType.System_Byte => CrudIdWireKind.Byte,
            SpecialType.System_SByte => CrudIdWireKind.SByte,
            _ => null,
        };
    }

    private static EntityCrestAttributeModel ReadCrestEntityAttribute(INamedTypeSymbol entityType)
    {
        var attribute = FindCrestEntityAttribute(entityType);
        if (attribute is null)
        {
            return new EntityCrestAttributeModel
            {
                HasAttribute = false,
                OrmProvider = EntityCrestAttributeModel.DefaultOrmProvider,
                GenerateRepository = true,
                GeneratePermissions = true,
                TableName = null,
                CrudExposure = CrudExposureModel.None,
                CrudExposureIsValid = true,
                CrudExposureInvalidDetail = null,
            };
        }

        var provider = attribute.NamedArguments
            .FirstOrDefault(argument => argument.Key == "OrmProvider").Value.Value as string;
        var tableName = attribute.NamedArguments
            .FirstOrDefault(argument => argument.Key == "TableName").Value.Value as string;
        var (crudExposure, crudExposureIsValid, crudExposureInvalidDetail) =
            ReadCrudExposure(attribute);
        return new EntityCrestAttributeModel
        {
            HasAttribute = true,
            OrmProvider = string.IsNullOrEmpty(provider)
                ? EntityCrestAttributeModel.DefaultOrmProvider
                : provider!,
            GenerateRepository = ReadBool(attribute, "GenerateRepository", true),
            GeneratePermissions = ReadBool(attribute, "GeneratePermissions", true),
            TableName = string.IsNullOrEmpty(tableName) ? null : tableName,
            CrudExposure = crudExposure,
            CrudExposureIsValid = crudExposureIsValid,
            CrudExposureInvalidDetail = crudExposureInvalidDetail,
        };
    }

    /// <summary>
    /// #197 P4a S-A4: only the framework <c>CrudExposure</c> enum's declared members carry meaning.
    /// A missing argument is the safe default <c>None</c>; anything else unresolvable is recorded as
    /// invalid so the CRUD builder fails closed instead of guessing an exposure.
    /// </summary>
    private static (CrudExposureModel Exposure, bool IsValid, string? InvalidDetail) ReadCrudExposure(
        AttributeData attribute)
    {
        var argument = attribute.NamedArguments
            .FirstOrDefault(entry => entry.Key == "CrudExposure");
        if (argument.Key is null)
        {
            return (CrudExposureModel.None, true, null);
        }

        var constant = argument.Value;
        if (constant.Kind != TypedConstantKind.Enum
            || constant.Type?.ToDisplayString() != CrudExposureEnumFullName
            || constant.Value is not int value
            || (value != (int)CrudExposureModel.None && value != (int)CrudExposureModel.Full))
        {
            return (CrudExposureModel.None, false, constant.Value?.ToString() ?? "unresolved");
        }

        return ((CrudExposureModel)value, true, null);
    }

    /// <summary>
    /// #197 P4a S-A4: the framework aggregate chain is the marker — either the <c>IAggregateRoot</c>
    /// contract or an AggregateRoot base type from the Domain namespace. An aggregate never receives
    /// the generic CRUD write surface, regardless of its authored exposure.
    /// </summary>
    private static bool IsAggregateRoot(INamedTypeSymbol entityType)
    {
        if (ImplementsInterface(entityType, AggregateRootInterfaceFullName))
        {
            return true;
        }

        for (var baseType = entityType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (AggregateBaseNames.Contains(baseType.Name, StringComparer.Ordinal)
                && baseType.ContainingNamespace?.ToDisplayString() == DomainEntityNamespace)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReadBool(AttributeData data, string name, bool defaultValue)
    {
        var value = data.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value;
        return value.Value is bool flag ? flag : defaultValue;
    }

    private static EntityPalOrmModel? ReadPalOrmTable(INamedTypeSymbol entityType)
    {
        var directTable = FindPalOrmAttribute(entityType, "Table");
        var directTableName = directTable is { ConstructorArguments.Length: > 0 }
            ? directTable.ConstructorArguments[0].Value as string
            : null;

        for (var current = entityType; current is not null; current = current.BaseType)
        {
            var table = FindPalOrmAttribute(current, "Table");
            if (table is not null)
            {
                return new EntityPalOrmModel
                {
                    TableName = table.ConstructorArguments.Length == 1
                        ? table.ConstructorArguments[0].Value as string
                        : null,
                    HasDirectTableAnnotation = directTable is not null,
                    DirectTableName = directTableName,
                    TableDeclaringTypeFullName =
                        current.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                };
            }
        }

        return null;
    }

    private static IReadOnlyList<string> BuildInheritanceChain(INamedTypeSymbol entityType)
    {
        var chain = new List<string>();
        for (var current = entityType; current is not null; current = current.BaseType)
        {
            chain.Add(current.ToDisplayString());
        }

        return chain;
    }

    private static IReadOnlyList<EntityFieldModel> ReadFields(INamedTypeSymbol entityType)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<EntityFieldModel>();

        for (var current = entityType; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic
                    || EntityCompilationRules.NonWireMemberNames.Contains(property.Name, StringComparer.Ordinal)
                    || !seen.Add(property.Name))
                {
                    continue;
                }

                fields.Add(ReadField(property));
            }
        }

        return fields;
    }

    private static EntityFieldModel ReadField(IPropertySymbol property)
    {
        var (kind, enumTypeDisplay, enumTypeName, enumHasAliasedValues) = ResolveFieldKind(property);
        var isPubliclyDeclared = property.DeclaredAccessibility == Accessibility.Public;
        var hasGetter = property.GetMethod is not null;
        var hasNonWireBase = isPubliclyDeclared
            && property.CanBeReferencedByName
            && hasGetter
            && !IsNavigationProperty(property);

        var roles = EntityFieldRoles.None;
        if (hasNonWireBase
            && !EntityCompilationRules.ReadExcludedFieldNames.Contains(property.Name, StringComparer.Ordinal))
        {
            roles |= EntityFieldRoles.WireRead | EntityFieldRoles.Queryable;
        }

        if (hasNonWireBase
            && !EntityCompilationRules.CreateExcludedFieldNames.Contains(property.Name, StringComparer.Ordinal))
        {
            roles |= EntityFieldRoles.CreateBody;
        }

        if (hasNonWireBase
            && !EntityCompilationRules.UpdateExcludedFieldNames.Contains(property.Name, StringComparer.Ordinal))
        {
            roles |= EntityFieldRoles.UpdateBody;
        }

        var isNotMapped = FindPalOrmAttribute(property, "NotMapped") is not null;
        if (!property.IsIndexer && hasGetter && property.SetMethod is not null && !isNotMapped)
        {
            roles |= EntityFieldRoles.PalOrmMapped;
        }

        var column = FindPalOrmAttribute(property, "Column");
        return new EntityFieldModel
        {
            Name = property.Name,
            DeclaringTypeFullName = property.ContainingType
                .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            TypeDisplay = PropertyTypeDisplay(property),
            TypeQualifiedDisplay = property.Type
                .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            IsNullable = IsNullableProperty(property),
            IsRequiredString = property.Type.SpecialType == SpecialType.System_String
                && property.NullableAnnotation != NullableAnnotation.Annotated,
            IsNonNullableReferenceType = property.Type.IsReferenceType
                && property.NullableAnnotation != NullableAnnotation.Annotated,
            Kind = kind,
            EnumTypeDisplay = enumTypeDisplay,
            EnumTypeName = enumTypeName,
            EnumHasAliasedValues = enumHasAliasedValues,
            IsPubliclyDeclared = isPubliclyDeclared,
            CanBeReferencedByName = property.CanBeReferencedByName,
            HasGetter = hasGetter,
            HasPublicGetter = property.GetMethod?.DeclaredAccessibility == Accessibility.Public,
            IsIndexer = property.IsIndexer,
            HasAnySetter = property.SetMethod is not null,
            HasPublicSetter = property.SetMethod?.DeclaredAccessibility == Accessibility.Public,
            HasInternalSetter = property.SetMethod?.DeclaredAccessibility == Accessibility.Internal,
            IsInitOnlySetter = property.SetMethod?.IsInitOnly == true,
            IsNavigation = IsNavigationProperty(property),
            IsPalOrmNotMapped = isNotMapped,
            IsPalOrmKey = FindPalOrmAttribute(property, "Key") is not null,
            PalOrmColumnName = column is null
                ? null
                : column.ConstructorArguments.Length > 0
                    ? column.ConstructorArguments[0].Value as string
                    : null,
            PalOrmStoreAsIncompatible = HasIncompatibleStoreAs(column),
            Roles = roles,
        };
    }

    /// <summary>
    /// §8: the field's static CLR kind, read from the real symbol (special type, Nullable&lt;T&gt;
    /// unwrapping, TypeKind.Enum). The display text is never parsed; a type without a bounded
    /// FilterValueReader call stays Unsupported and gets no filter case.
    /// </summary>
    private static (CrudFieldKind Kind, string? EnumTypeDisplay, string? EnumTypeName, bool HasAliases)
        ResolveFieldKind(IPropertySymbol property)
    {
        var type = property.Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            && nullable.TypeArguments.Length == 1)
        {
            type = nullable.TypeArguments[0];
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return (CrudFieldKind.Enum,
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                type.Name,
                HasAliasedEnumValues((INamedTypeSymbol)type));
        }

        if (type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == "global::System.Guid")
        {
            return (CrudFieldKind.Guid, null, null, false);
        }

        return (type.SpecialType switch
        {
            SpecialType.System_String => CrudFieldKind.String,
            SpecialType.System_Boolean => CrudFieldKind.Bool,
            SpecialType.System_Int32 => CrudFieldKind.Int32,
            SpecialType.System_Int64 => CrudFieldKind.Int64,
            SpecialType.System_Decimal => CrudFieldKind.Decimal,
            SpecialType.System_Double => CrudFieldKind.Double,
            SpecialType.System_DateTime => CrudFieldKind.DateTime,
            _ => CrudFieldKind.Unsupported,
        }, null, null, false);
    }

    /// <summary>
    /// §8: true when the property's type accepts null (Nullable&lt;T&gt; or an annotated type). This is the
    /// pre-model predicate verbatim: an annotated type parameter is nullable even though it is not a
    /// reference type, and the tenant gates must keep rejecting it.
    /// </summary>
    private static bool IsNullableProperty(IPropertySymbol property) => IsNullableType(property.Type);

    private static bool IsNullableType(ITypeSymbol type)
        => type.NullableAnnotation == NullableAnnotation.Annotated
            || type is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
            };

    private static string PropertyTypeDisplay(IPropertySymbol property)
    {
        var display = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (property.NullableAnnotation == NullableAnnotation.Annotated
            && !display.EndsWith("?", StringComparison.Ordinal))
        {
            display += "?";
        }

        return display;
    }

    private static bool IsNavigationProperty(IPropertySymbol property)
    {
        var type = property.Type;
        if (type.TypeKind == TypeKind.Class
            && type.SpecialType == SpecialType.None
            && type.ToDisplayString() != "System.String"
            && type.ToDisplayString() != "System.DateTime"
            && type.ToDisplayString() != "System.DateTimeOffset"
            && type.ToDisplayString() != "System.Guid")
        {
            return true;
        }

        return false;
    }

    private static bool HasAliasedEnumValues(INamedTypeSymbol enumType)
    {
        var seen = new HashSet<object>();
        return enumType.GetMembers().OfType<IFieldSymbol>()
            .Where(field => field.HasConstantValue)
            .Any(field => !seen.Add(field.ConstantValue!));
    }

    private static bool HasIncompatibleStoreAs(AttributeData? column)
    {
        if (column is null)
        {
            return false;
        }

        var storeAs = column.NamedArguments.FirstOrDefault(argument => argument.Key == "StoreAs").Value;
        if (storeAs.Value is null || storeAs.Type is not INamedTypeSymbol storeAsType)
        {
            return false;
        }

        var member = storeAsType.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.HasConstantValue
                && Equals(field.ConstantValue, storeAs.Value));
        return member is not null && member.Name is not ("Default" or "AsString");
    }

    private static IPropertySymbol? FindProperty(INamedTypeSymbol type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var property = current.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            if (property is not null)
            {
                return property;
            }
        }

        return null;
    }

    private static bool ImplementsInterface(INamedTypeSymbol type, string fullMetadataName)
    {
        // Metadata-name comparison: an original generic definition's display string carries its type
        // parameter (IEntity<TId>), so a display guess would never match the constructed interface.
        var separator = fullMetadataName.LastIndexOf('.');
        var interfaceNamespace = fullMetadataName.Substring(0, separator);
        var metadataName = fullMetadataName.Substring(separator + 1);
        return type.AllInterfaces.Any(@interface =>
            @interface.OriginalDefinition.MetadataName == metadataName
            && @interface.OriginalDefinition.ContainingNamespace?.ToDisplayString() == interfaceNamespace);
    }

    private static AttributeData? FindCrestEntityAttribute(ISymbol symbol) =>
        symbol.GetAttributes().FirstOrDefault(data =>
            data.AttributeClass is { } attributeClass
            && attributeClass.Name is "EntityAttribute" or "Entity"
            && attributeClass.ContainingNamespace?.ToDisplayString() == CrestEntityAttributeNamespace);

    /// <summary>
    /// PalORM attributes are recognised by their metadata namespace (namespace <c>PalORM</c>), never by
    /// a short name, so a same-named test stub or another ORM's attribute can never satisfy the contract.
    /// </summary>
    internal static AttributeData? FindPalOrmAttribute(ISymbol symbol, string attributeName) =>
        symbol.GetAttributes().FirstOrDefault(data =>
            data.AttributeClass is { } attributeClass
            && attributeClass.Name == attributeName + "Attribute"
            && attributeClass.ContainingNamespace?.ToDisplayString() == PalOrmNamespace);
}
