# PalORM Materialization — S-A6 real-aggregate fixture and R4 permanent regressions

#197 P4a evidence fixture, promoted into the regular solution/CI test system (R4-05). The sample
`Asset` aggregate stays ORM-free in its Domain assembly; this host project only declares the
consumer-side storage selection:

```xml
<CrestPalOrmMapping Include="CrestCreates.Sample.AssetManagement.Domain.Entities.Asset" Table="p4a_sa6_assets" />
<CrestPalOrmMapping Include="CrestCreates.PalORM.Materialization.Tests.BaselineAssetRow" Table="p4a_sa6_baseline_assets" />
```

The CRUD precompile chain emits `obj/<Configuration>/net11.0/CrestCreates.PalOrmMappings.palorm-mapping.json`
(schemaVersion 1) before `CoreCompile`; the PalORM generator consumes it as an AdditionalFile in the
same compiler run and binds the `[EntityMaterializer]` factory (`Asset.Rehydrate`) or, for the
baseline, the object-initializer strategy (the `factory` key is omitted, which crest.4 treats as
object initialization).

Run it serially against an isolated PostgreSQL instance:

```bash
CREST_PALORM_TEST_PG_CONNECTION="Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false" \
  dotnet test tests/Persistence/CrestCreates.PalORM.Materialization.Tests/CrestCreates.PalORM.Materialization.Tests.csproj
```

Assertions:

- `MappingArtifactsTests` — declaration JSON for both entities (17 snake_case columns each, key `Id`,
  Asset binds factory `Rehydrate`, baseline omits the `factory` key, `tenantAware=true`,
  `softDelete=false`, no `DomainEvents`); generated `RowFactory` invokes the factory and never
  mentions serialization members; `CrudExposure.None` leaves the CRUD outputs manifest empty; the
  input fingerprint records both mapping selections.
- `MaterializedAssetRuntimeTests` — on the dedicated PostgreSQL instance: `ValidateSchemaAsync<Asset>`
  has no gaps after `MigrateAsync`; round-trip materializes through `Rehydrate`; DomainEvents are
  published only after the UoW commits and never stored; repository stamp rotation plus stale-write
  rejection; audit stamping and the tenant gate do not regress; the Organization scope keeps the
  current organization's rows and hides foreign ones (R4-03).
- `MaterializationBenchmarkTests` (R4-02) — same CLR shape, two materialization strategies: six
  alternating measured rounds over 500 rows each, asserting per-strategy row counts, per-round
  allocation stability (max/min ≤ 1.25) and a loose budget (static factory ≤ 2× object initializer).
  Timing is recorded but never asserted. The assembly disables test parallelization because the
  measurement reads process-wide allocation counters.

Negative controls for the enclosing contract live in
`tests/Tooling/CrestCreates.CodeGenerator.Tests/CrudServiceGenerator/PalOrmExternalMappingPrecompileTests.cs`
(CCCREPO006 fail-closed cases: missing materializer, factory arity/type mismatch, ISoftDelete,
unknown type).
