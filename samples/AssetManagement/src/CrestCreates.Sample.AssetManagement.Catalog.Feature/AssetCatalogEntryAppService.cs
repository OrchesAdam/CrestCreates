using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;

namespace CrestCreates.Sample.AssetManagement.Catalog.Feature.Entries;

/// <summary>
/// P5 S2: the only authored CRUD input of this assembly. DTOs, the service surface, the PalORM typed
/// query adapter, the HTTP projection and the JSON roots are materialized by the same toolchain as an
/// ordinary consumer, with the query provider switched to PalOrm.
/// </summary>
[GenerateCrudService(typeof(AssetCatalogEntry), RoutePrefix = "/api/asset-catalog-entries")]
public partial class AssetCatalogEntryAppService
{
}
