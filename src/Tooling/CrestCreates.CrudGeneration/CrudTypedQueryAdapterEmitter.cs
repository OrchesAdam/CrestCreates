#nullable enable
using System;

namespace CrestCreates.Tooling.CrudGeneration;

/// <summary>
/// S-A5: the one provider dispatch of the typed query adapter. The prepared query plan (fields,
/// operator matrix, default ordering, readers and rejections) lives in
/// <see cref="CrudQueryPlan"/>; each provider emitter only translates that plan onto its own query
/// medium, so the two adapters accept and reject exactly the same requests.
/// </summary>
internal static class CrudTypedQueryAdapterEmitter
{
    internal static CrudArtifact EmitTypedQueryAdapter(CrudGenerationModel model)
    {
        if (model is null)
        {
            throw new ArgumentNullException(nameof(model));
        }

        return model.QueryProvider == CrudQueryProviders.PalOrm
            ? PalOrmTypedQueryAdapterEmitter.Emit(model)
            : EfCoreTypedQueryAdapterEmitter.Emit(model);
    }
}
