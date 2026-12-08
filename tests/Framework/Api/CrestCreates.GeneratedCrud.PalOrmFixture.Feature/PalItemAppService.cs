using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items;

/// <summary>
/// #197 P4 S6 fixture: the only authored CRUD input of this assembly. The DTOs, the service
/// interface/implementation, the PalORM typed query adapter, the HTTP projection and the JSON roots
/// are materialized by the same toolchain as an ordinary consumer, with the query provider switched
/// to PalOrm. The assembly is woven (Rougamo.Fody + FodyWeavers.xml), so the generated
/// [UnitOfWorkMo] methods — writes and the PalORM reads — run under the unique UnitOfWork kernel.
/// </summary>
[GenerateCrudService(typeof(PalItem), RoutePrefix = "/api/pal-items")]
public partial class PalItemAppService
{
}
