namespace CrestCreates.CodeGenerator.RepositoryGenerator;

/// <summary>
/// #130 S1 freezes the diagnostic ids that S4 wires into the repository generators. Non-EF
/// generated repositories/CRUD are not part of the verified provider chain; silently emitting
/// nothing or falling back to EF instead of reporting one of these errors is a defect.
/// </summary>
public static class RepositoryGeneratorDiagnosticCodes
{
    /// <summary>
    /// A generated repository/CRUD was requested for a provider other than EF Core. Use the
    /// verified explicit asynchronous repository entry point for that provider instead.
    /// </summary>
    public const string NonEfProviderNotSupported = "CCCREPO001";

    /// <summary>
    /// The requested ORM provider is unknown. The generators must not silently default to EF Core.
    /// </summary>
    public const string UnknownProvider = "CCCREPO002";

    /// <summary>
    /// A PalORM repository was requested for an entity that lacks the authored PalORM
    /// <c>[Table]</c> annotation (or the PalORM annotation types are unavailable).
    /// </summary>
    public const string PalOrmMappingMissing = "CCCREPO003";

    /// <summary>
    /// A PalORM repository was requested for an entity whose <c>[Key]</c> shape is invalid
    /// (exactly one key is required and the key property must be writable).
    /// </summary>
    public const string PalOrmKeyInvalid = "CCCREPO004";

    /// <summary>
    /// A PalORM repository was requested for a tenant entity whose <c>TenantId</c> is missing,
    /// nullable, or not mapped.
    /// </summary>
    public const string PalOrmTenantShapeInvalid = "CCCREPO005";
}
