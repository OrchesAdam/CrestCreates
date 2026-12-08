#nullable enable
namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// #197 P4: the ORM provider the generated CRUD query adapter binds to. The provider travels from the
/// MSBuild property through the precompile transport into the model, so the analyzer and the build
/// stage always emit the same adapter shape and an unknown value fails closed instead of silently
/// falling back to EF.
/// </summary>
public static class CrudQueryProviders
{
    public const string EfCore = "EfCore";

    public const string PalOrm = "PalOrm";

    public static bool IsKnown(string? provider) => provider is EfCore or PalOrm;
}
