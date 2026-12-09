# P4aMaterialization — S-A6 real-aggregate materialization fixture

#197 P4a S-A6 evidence fixture. The sample `Asset` aggregate stays ORM-free in its Domain assembly;
this host project only declares the consumer-side storage selection:

```xml
<CrestPalOrmMapping Include="CrestCreates.Sample.AssetManagement.Domain.Entities.Asset" Table="p4a_sa6_assets" />
```

The CRUD precompile chain emits `obj/<Configuration>/net11.0/CrestCreates.PalOrmMappings.palorm-mapping.json`
(schemaVersion 1) before `CoreCompile`; the PalORM generator consumes it as an AdditionalFile in the
same compiler run and binds the `[EntityMaterializer]` factory (`Asset.Rehydrate`).

The fixture is deliberately outside the solution (Issue #197 gate style). Run it serially:

```bash
CREST_PALORM_TEST_PG_CONNECTION="Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false" \
  dotnet test tests/Issue197/P4aMaterialization/CrestCreates.P4aMaterialization.Tests.csproj
```

Assertions:

- `MappingArtifactsTests` — declaration JSON (17 snake_case columns, key `Id`, factory `Rehydrate`,
  `tenantAware=true`, `softDelete=false`, no `DomainEvents`); generated `RowFactory` invokes the
  factory and never mentions serialization members; `CrudExposure.None` leaves the CRUD outputs
  manifest empty; the input fingerprint records the mapping selection.
- `MaterializedAssetRuntimeTests` — on the dedicated `cc-197-pg` instance: `ValidateSchemaAsync<Asset>`
  has no gaps after `MigrateAsync`; round-trip materializes through `Rehydrate`; DomainEvents are
  published only after the UoW commits and never stored; repository stamp rotation plus stale-write
  rejection; audit stamping and the tenant gate do not regress.

Negative controls for the enclosing contract live in
`tests/Tooling/CrestCreates.CodeGenerator.Tests/CrudServiceGenerator/PalOrmExternalMappingPrecompileTests.cs`
(CCCREPO006 fail-closed cases: missing materializer, factory arity/type mismatch, ISoftDelete,
unknown type).
