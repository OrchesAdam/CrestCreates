#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4a S-A1: the single compile-time persistence model of one entity. Roslyn-free pure data so
/// the analyzer, the build-time tool and the persistence validator all read the same facts; the
/// model reader is the only place that interprets entity attributes. Field rules (which system
/// members are wire/CRUD/persistence members) live here exactly once.
/// </summary>
public sealed record EntityCompilationModel
{
    public required string EntityClassName { get; init; }

    public required string EntityNamespace { get; init; }

    /// <summary>Default symbol display used in diagnostic messages.</summary>
    public required string EntityDisplay { get; init; }

    /// <summary>Fully qualified display (<c>global::...</c>) used in emitted source.</summary>
    public required string EntityQualifiedDisplay { get; init; }

    public required EntityIdentityModel Identity { get; init; }

    /// <summary>Facts of the authored <c>[Entity]</c> attribute declared directly on the entity.</summary>
    public required EntityCrestAttributeModel CrestEntity { get; init; }

    /// <summary>Authored PalORM mapping facts; null when the base chain carries no <c>[PalORM.Table]</c>.</summary>
    public EntityPalOrmModel? PalOrm { get; init; }

    /// <summary>Base-chain display names, the entity first, then each base type.</summary>
    public required IReadOnlyList<string> InheritanceChain { get; init; }

    /// <summary>Public and non-public instance properties in entity-first declaration order.</summary>
    public required IReadOnlyList<EntityFieldModel> Fields { get; init; }

    public required bool ImplementsMustHaveTenant { get; init; }

    public required bool ImplementsConcurrencyStamp { get; init; }

    /// <summary>#197 P4a S-A6: true when the entity implements <c>ISoftDelete</c>.</summary>
    public required bool ImplementsSoftDelete { get; init; }

    /// <summary>
    /// #197 P4a S-A6: how a persistence adapter materializes the entity — the one
    /// <c>[EntityMaterializer]</c> static factory or the object-initializer shape. Read once here so
    /// the external-mapping declaration and the analyzer gates interpret the same contract.
    /// </summary>
    public required EntityMaterializationModel Materialization { get; init; }

    /// <summary>
    /// #197 P4a S-A4: true when the framework aggregate chain marks this entity as an aggregate root
    /// (<c>IAggregateRoot</c> or an AggregateRoot base type). Aggregates never get generic CRUD writes.
    /// </summary>
    public required bool IsAggregateRoot { get; init; }
}

/// <summary>#197 P4a S-A6: the authored materialization strategy of one entity.</summary>
public enum EntityMaterializationKind
{
    /// <summary>No <c>[EntityMaterializer]</c>; persistence materializes through setters.</summary>
    ObjectInitializer = 0,

    /// <summary>Exactly one valid <c>[EntityMaterializer]</c> static factory.</summary>
    StaticFactory = 1,

    /// <summary>The annotation set is unusable (several factories, wrong shape); never guessed.</summary>
    Invalid = 2,
}

/// <summary>#197 P4a S-A6: one by-value factory parameter as declared on the entity.</summary>
public sealed record EntityMaterializationParameterModel
{
    public required string Name { get; init; }

    /// <summary>Fully qualified display without the nullable annotation.</summary>
    public required string TypeQualifiedDisplay { get; init; }

    public required bool IsNullable { get; init; }
}

/// <summary>#197 P4a S-A6: materialization facts consumed by the external-mapping contract.</summary>
public sealed record EntityMaterializationModel
{
    public required EntityMaterializationKind Kind { get; init; }

    /// <summary>Factory method name when <see cref="Kind"/> is <see cref="EntityMaterializationKind.StaticFactory"/>.</summary>
    public string? FactoryMethodName { get; init; }

    public IReadOnlyList<EntityMaterializationParameterModel> FactoryParameters { get; init; } = [];

    /// <summary>True when a public parameterless constructor exists (implicit or declared).</summary>
    public required bool HasPublicParameterlessConstructor { get; init; }

    /// <summary>Diagnostic detail of an invalid annotation set; null unless <see cref="Kind"/> is Invalid.</summary>
    public string? InvalidDetail { get; init; }
}

/// <summary>
/// Identity facts of one entity. The CRUD surface resolves identity from <c>IEntity&lt;TId&gt;</c>
/// first and the <c>Id</c> member second; the entity source generator reads the framework base
/// class type argument. Both authorities are recorded so the two consumers stay byte-identical
/// while one reader owns the interpretation.
/// </summary>
public sealed record EntityIdentityModel
{
    public const string DefaultIdMemberName = "Id";

    public string IdMemberName => DefaultIdMemberName;

    /// <summary>Fully qualified id type display, resolved via IEntity or the Id member; empty when unresolvable.</summary>
    public required string ResolvedIdTypeDisplay { get; init; }

    /// <summary>Default symbol display of the resolved id type, used in diagnostic messages.</summary>
    public required string ResolvedIdTypeShortDisplay { get; init; }

    /// <summary>Id type from <c>IEntity&lt;TId&gt;</c>; null when the entity does not implement it.</summary>
    public required string? EntityInterfaceIdDisplay { get; init; }

    /// <summary>Id type from the framework base class (Entity/AggregateRoot/Audited*/FullyAudited*); null when absent.</summary>
    public required string? FrameworkBaseIdDisplay { get; init; }

    /// <summary>Id member type when the entity declares (or inherits) an Id property; null when absent.</summary>
    public required string? IdPropertyTypeDisplay { get; init; }

    public required string? IdDeclaringTypeFullName { get; init; }

    public required bool ImplementsEntityInterface { get; init; }

    /// <summary>Wire kind of the resolved identity; null when the type has no bounded route parse.</summary>
    public required CrudIdWireKind? WireKind { get; init; }
}

/// <summary>Facts of the authored <c>[Entity]</c> attribute (direct attribute only, defaults applied).</summary>
public sealed record EntityCrestAttributeModel
{
    public const string DefaultOrmProvider = "EfCore";

    public required bool HasAttribute { get; init; }

    public required string OrmProvider { get; init; }

    public required bool GenerateRepository { get; init; }

    public required bool GeneratePermissions { get; init; }

    public required string? TableName { get; init; }

    /// <summary>
    /// #197 P4a S-A4: authored CRUD exposure semantics (D-A3). <see cref="CrudExposureModel.None"/>
    /// when the entity carries no attribute or no explicit <c>CrudExposure</c> argument.
    /// </summary>
    public required CrudExposureModel CrudExposure { get; init; }

    /// <summary>
    /// False when the <c>CrudExposure</c> argument is not the framework
    /// <c>CrudExposure</c> enum or carries an undeclared member value; the CRUD builder must fail
    /// closed instead of guessing a meaning.
    /// </summary>
    public required bool CrudExposureIsValid { get; init; }

    /// <summary>Diagnostic detail of an invalid authored <c>CrudExposure</c> argument; null when valid.</summary>
    public string? CrudExposureInvalidDetail { get; init; }
}

/// <summary>
/// #197 P4a S-A4: the authored CRUD exposure values. The framework enum ships only these two members;
/// the model mirrors them Roslyn-free so the precompile tool and the analyzer share one reading.
/// </summary>
public enum CrudExposureModel
{
    None = 0,
    Full = 1,
}

/// <summary>Authored PalORM mapping facts carried by the base chain.</summary>
public sealed record EntityPalOrmModel
{
    /// <summary>
    /// Table name from the nearest <c>[PalORM.Table]</c> with exactly one constructor argument (the
    /// persistence-contract authority); null when the attribute names no usable table.
    /// </summary>
    public required string? TableName { get; init; }

    /// <summary>
    /// True when the entity itself carries a <c>[PalORM.Table]</c> annotation, regardless of whether
    /// its name argument is usable.
    /// </summary>
    public required bool HasDirectTableAnnotation { get; init; }

    /// <summary>
    /// Table name from a <c>[PalORM.Table]</c> declared directly on the entity (the mapping-description
    /// emitter authority, which never looks at base types); null when the entity carries none.
    /// </summary>
    public string? DirectTableName { get; init; }

    public required string? TableDeclaringTypeFullName { get; init; }
}

/// <summary>
/// Persistence/CRUD roles of one entity member (§3.3.1 field authorities). Roles are intrinsic to
/// the entity; service-level additions (ExcludeProperties, filterable/sortable declarations) are
/// applied by the consumers on top.
/// </summary>
[Flags]
public enum EntityFieldRoles
{
    None = 0,

    /// <summary>Readable through the generated wire contract (read DTO surface).</summary>
    WireRead = 1,

    /// <summary>Writable from the create body.</summary>
    CreateBody = 2,

    /// <summary>Writable from the update body.</summary>
    UpdateBody = 4,

    /// <summary>Filterable/sortable through the generated query adapter.</summary>
    Queryable = 8,

    /// <summary>Mapped by the authored PalORM column set (column present and materializable).</summary>
    PalOrmMapped = 16,
}

/// <summary>One entity property with every fact the persistence pipeline derives from it.</summary>
public sealed record EntityFieldModel
{
    public required string Name { get; init; }

    public required string DeclaringTypeFullName { get; init; }

    /// <summary>Nullable-annotated fully qualified display used verbatim in emitted declarations.</summary>
    public required string TypeDisplay { get; init; }

    /// <summary>Fully qualified display without the nullable annotation.</summary>
    public required string TypeQualifiedDisplay { get; init; }

    public required bool IsNullable { get; init; }

    public required bool IsRequiredString { get; init; }

    public required bool IsNonNullableReferenceType { get; init; }

    public required CrudFieldKind Kind { get; init; }

    public string? EnumTypeDisplay { get; init; }

    public string? EnumTypeName { get; init; }

    public bool EnumHasAliasedValues { get; init; }

    public required bool IsPubliclyDeclared { get; init; }

    public required bool CanBeReferencedByName { get; init; }

    public required bool HasGetter { get; init; }

    public required bool HasPublicGetter { get; init; }

    public required bool IsIndexer { get; init; }

    public required bool HasAnySetter { get; init; }

    public required bool HasPublicSetter { get; init; }

    /// <summary>#197 P4a S-A6: internal setters are reachable only from the declaring assembly.</summary>
    public required bool HasInternalSetter { get; init; }

    public required bool IsInitOnlySetter { get; init; }

    public required bool IsNavigation { get; init; }

    public required bool IsPalOrmNotMapped { get; init; }

    public required bool IsPalOrmKey { get; init; }

    /// <summary>PalORM column name from <c>[PalORM.Column]</c>; null means the property name.</summary>
    public string? PalOrmColumnName { get; init; }

    /// <summary>True when <c>[PalORM.Column(StoreAs = ...)]</c> names a non-text storage the CRUD contract cannot filter.</summary>
    public bool PalOrmStoreAsIncompatible { get; init; }

    public required EntityFieldRoles Roles { get; init; }
}

/// <summary>
/// The one field-rule table of the persistence pipeline: which members never enter the wire
/// read/create/update surfaces and which members are not wire members at all. The model reader
/// derives field roles from these lists; the model builder and the validator consume the roles.
/// </summary>
public static class EntityCompilationRules
{
    public const string DomainEventsMemberName = "DomainEvents";

    /// <summary>Members that are never read from Create/Update bodies.</summary>
    public static readonly IReadOnlyList<string> CreateExcludedFieldNames =
    [
        "Id", "CreationTime", "CreatorId", "LastModificationTime", "LastModifierId",
        "IsDeleted", "DeletionTime", "DeleterId", "ConcurrencyStamp", "TenantId",
    ];

    /// <summary>Update keeps the concurrency stamp on the contract; the entity stamp is not overwritten.</summary>
    public static readonly IReadOnlyList<string> UpdateExcludedFieldNames =
    [
        "Id", "CreationTime", "CreatorId", "LastModificationTime", "LastModifierId",
        "IsDeleted", "DeletionTime", "DeleterId", "TenantId",
    ];

    public static readonly IReadOnlyList<string> ReadExcludedFieldNames =
    [
        "IsDeleted", "DeletionTime", "DeleterId",
    ];

    /// <summary>Members that never participate in any generated wire surface.</summary>
    public static readonly IReadOnlyList<string> NonWireMemberNames =
    [
        DomainEventsMemberName,
    ];

    public static bool IsWireBaseMember(EntityFieldModel field) =>
        field.IsPubliclyDeclared
        && field.CanBeReferencedByName
        && field.HasGetter
        && !field.IsNavigation
        && !NonWireMemberNames.Contains(field.Name, StringComparer.Ordinal);
}
