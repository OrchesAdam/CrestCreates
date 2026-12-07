using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags;

/// <summary>
/// #197 P4 S6 dual-feature fixture: the second PalORM generated Feature assembly. Its only authored
/// input is this declaration; the DTOs, service, projection and JSON roots are materialized by the
/// same toolchain with the PalOrm query provider, so activation proves two independently generated
/// PalORM Features close together.
/// </summary>
[GenerateCrudService(typeof(PalTag), RoutePrefix = "/api/pal-tags")]
public partial class PalTagAppService
{
}
