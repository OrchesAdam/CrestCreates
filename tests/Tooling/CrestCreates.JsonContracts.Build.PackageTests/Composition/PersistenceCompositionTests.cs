using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CrestCreates.JsonContracts.Build.PackageTests.Infrastructure;
using FluentAssertions;

namespace CrestCreates.JsonContracts.Build.PackageTests.Composition;

/// <summary>
/// #197 P4a S-A7: the packaged persistence composition gate. The first consumer proves the frozen
/// crest.4 packages are resolved from the local feed (isolated package cache; this version does not
/// exist on nuget.org) and that a <c>&lt;CrestPalOrmMapping&gt;</c> selection travels the packaged
/// toolchain into the schemaVersion-1 declaration the PalORM generator consumes. The second consumer
/// publishes a NativeAOT binary of a real base-class entity and runs the generated row factory
/// through the public PalORM runtime surface, keeping the P4 composite native signal.
/// </summary>
public sealed class PersistenceCompositionTests(JsonContractBuildFixture fixture)
    : JsonContractContractTestBase(fixture)
{
    private const string NuGetOrgSource = "https://api.nuget.org/v3/index.json";
    private const string NativeSentinel = "CRESTCREATES_PALORM_EXTERNAL_MAPPING_NATIVE_OK";

    // The isolated-cache consumer must not drag the full framework graph (EF Core and friends) into
    // a fresh package folder on every fixture run, so it compiles against a local entity shim the
    // CRUD precompile still reads exactly as it reads a real entity.
    private const string FeedEntitySource =
        """
        using System;
        using CrestCreates.Domain.Shared.Attributes;
        using CrestCreates.Domain.Shared.Entities;
        using PalORM;

        namespace FeedConsumer;

        public abstract class Entity<TId> : IEntity<TId>, IEntityIdSetter<TId>
            where TId : IEquatable<TId>
        {
            [Key(AutoIncrement = false)]
            [Column("id")]
            public TId Id { get; set; } = default!;

            void IEntityIdSetter<TId>.SetId(TId id) => Id = id;
        }

        [Entity]
        public sealed class FeedMappedItem : Entity<Guid>
        {
            public string Name { get; private set; } = string.Empty;
            public string Note { get; private set; } = string.Empty;

            private FeedMappedItem() { }

            [EntityMaterializer]
            public static FeedMappedItem Rehydrate(Guid id, string name, string note)
                => new() { Id = id, Name = name, Note = note };
        }
        """;

    private const string RealEntitySource =
        """
        using CrestCreates.Domain.Entities;
        using CrestCreates.Domain.Shared.Attributes;

        namespace CompositionConsumer;

        [Entity]
        public sealed class MaterializedItem : MustHaveTenantOrganizationEntity<Guid>
        {
            public string Name { get; private set; } = string.Empty;
            public string Code { get; private set; } = string.Empty;
            public string? Note { get; private set; }

            private MaterializedItem() { }

            [EntityMaterializer]
            public static MaterializedItem Rehydrate(
                Guid id,
                string tenantId,
                Guid? organizationId,
                string name,
                string code,
                string? note,
                string concurrencyStamp,
                DateTime creationTime,
                DateTime? lastModificationTime,
                Guid? creatorId,
                Guid? lastModifierId)
            {
                return new MaterializedItem
                {
                    Id = id,
                    TenantId = tenantId,
                    OrganizationId = organizationId,
                    Name = name,
                    Code = code,
                    Note = note,
                    ConcurrencyStamp = concurrencyStamp,
                    CreationTime = creationTime,
                    LastModificationTime = lastModificationTime,
                    CreatorId = creatorId,
                    LastModifierId = lastModifierId,
                };
            }
        }
        """;

    // The published binary's Main: it consumes the mapping exclusively through the public PalORM
    // runtime registry, materializes with a fake DbDataReader (no database involved), and prints one
    // PASS line per probe plus the total sentinel only when every probe succeeded.
    private const string NativeProgramSource =
        """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Data.Common;
        using PalORM;

        namespace CompositionConsumer;

        public static class NativeMaterializationProbe
        {
            private const string Sentinel = "CRESTCREATES_PALORM_EXTERNAL_MAPPING_NATIVE_OK";
            private const string ExpectedTable = "p4a_sa7_items";

            private static readonly string[] s_expectedColumns =
            [
                "name", "code", "note",
                "tenant_id", "organization_id", "creator_id",
                "creation_time", "last_modification_time", "last_modifier_id",
                "concurrency_stamp", "id",
            ];

            public static int Main()
            {
                var entityType = typeof(MaterializedItem);
                var failures = new List<string>();

                if (PalORM_Runtime.TableNames.TryGetValue(entityType, out var table)
                    && string.Equals(table, ExpectedTable, StringComparison.Ordinal))
                    Console.WriteLine("table:PASS");
                else
                    failures.Add("table:FAIL");

                if (!PalORM_Runtime.ColumnNames.TryGetValue(entityType, out var columns))
                {
                    failures.Add("columns:FAIL(not-registered)");
                    columns = Array.Empty<string>();
                }
                else
                {
                    var matches = columns.Count == s_expectedColumns.Length;
                    foreach (var expected in s_expectedColumns)
                        matches &= columns.Contains(expected, StringComparer.Ordinal);
                    matches &= !columns.Contains("domain_events", StringComparer.Ordinal);
                    if (matches)
                        Console.WriteLine("columns:PASS");
                    else
                        failures.Add("columns:FAIL");
                }

                if (PalORM_Runtime.RowFactories.TryGetValue(entityType, out var entry)
                    && entry is Func<DbDataReader, MaterializedItem> factory)
                {
                    var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
                    var organizationId = Guid.Parse("22222222-2222-2222-2222-222222222222");
                    var creatorId = Guid.Parse("33333333-3333-3333-3333-333333333333");
                    var creationTime = new DateTime(2026, 12, 9, 1, 2, 3, DateTimeKind.Utc);

                    object? ValueFor(string column) => column switch
                    {
                        "id" => id,
                        "tenant_id" => "tenant-native",
                        "organization_id" => (Guid?)organizationId,
                        "creator_id" => (Guid?)creatorId,
                        "name" => "native-name",
                        "code" => "N-001",
                        "note" => null,
                        "concurrency_stamp" => "stamp-native",
                        "creation_time" => creationTime,
                        "last_modification_time" => (DateTime?)null,
                        "last_modifier_id" => (Guid?)null,
                        _ => throw new InvalidOperationException($"Unexpected mapped column '{column}'."),
                    };

                    // The generated reader ordinals follow the registered column order, so the fake
                    // row is assembled in exactly that order instead of hardcoding indices.
                    var values = new object?[columns.Count];
                    for (var i = 0; i < columns.Count; i++)
                        values[i] = ValueFor(columns[i]);

                    using var reader = new SingleRowReader(values);
                    var item = factory(reader);
                    if (item.Id == id
                        && string.Equals(item.TenantId, "tenant-native", StringComparison.Ordinal)
                        && item.OrganizationId == organizationId
                        && string.Equals(item.Name, "native-name", StringComparison.Ordinal)
                        && string.Equals(item.Code, "N-001", StringComparison.Ordinal)
                        && item.Note is null
                        && string.Equals(item.ConcurrencyStamp, "stamp-native", StringComparison.Ordinal)
                        && item.CreationTime == creationTime
                        && item.LastModificationTime is null
                        && item.CreatorId == creatorId
                        && item.LastModifierId is null)
                        Console.WriteLine("materialize:PASS");
                    else
                        failures.Add("materialize:FAIL");
                }
                else
                {
                    failures.Add("materialize:FAIL(no-factory)");
                }

                if (PalORM_Runtime.CreateTableSqlByDialect.TryGetValue(entityType, out var ddl)
                    && ddl.PostgreSql.Contains(ExpectedTable, StringComparison.Ordinal))
                    Console.WriteLine("ddl:PASS");
                else
                    failures.Add("ddl:FAIL");

                if (failures.Count > 0)
                {
                    foreach (var failure in failures)
                        Console.WriteLine(failure);
                    return 1;
                }

                Console.WriteLine(Sentinel);
                return 0;
            }
        }

        internal sealed class SingleRowReader(object?[] values) : DbDataReader
        {
            public override int Depth => 0;
            public override int FieldCount => values.Length;
            public override bool HasRows => true;
            public override bool IsClosed => false;
            public override int RecordsAffected => 0;

            public override object this[int ordinal] => GetValue(ordinal);
            public override object this[string name] => throw new NotSupportedException("Ordinal access only.");

            public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
            public override byte GetByte(int ordinal) => throw new NotSupportedException();
            public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
            public override char GetChar(int ordinal) => throw new NotSupportedException();
            public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
            public override string GetDataTypeName(int ordinal) => "text";
            public override DateTime GetDateTime(int ordinal) => (DateTime)values[ordinal]!;
            public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
            public override double GetDouble(int ordinal) => throw new NotSupportedException();
            public override IEnumerator GetEnumerator() => throw new NotSupportedException();
            public override Type GetFieldType(int ordinal) => typeof(object);
            public override float GetFloat(int ordinal) => throw new NotSupportedException();
            public override Guid GetGuid(int ordinal) => (Guid)values[ordinal]!;
            public override short GetInt16(int ordinal) => throw new NotSupportedException();
            public override int GetInt32(int ordinal) => throw new NotSupportedException();
            public override long GetInt64(int ordinal) => throw new NotSupportedException();
            public override string GetName(int ordinal) => "column" + ordinal;
            public override int GetOrdinal(string name) => throw new NotSupportedException("Ordinal access only.");
            public override string GetString(int ordinal) => (string)values[ordinal]!;
            public override object GetValue(int ordinal) => values[ordinal]!;
            public override int GetValues(object[] valuesTarget) => throw new NotSupportedException();
            public override bool IsDBNull(int ordinal) => values[ordinal] is null;
            public override bool NextResult() => false;
            public override bool Read() => false;
        }
        """;

    [Fact]
    public async Task Package_consumer_pulls_crest4_from_the_local_feed_and_emits_the_mapping_declaration()
    {
        var spec = new ConsumerSpec(
            Transport: "Package",
            SourceFiles: [FeedEntitySource],
            ProjectReferences:
            [
                "src/Core/CrestCreates.Core.Abstractions",
                "src/Framework/Ddd/CrestCreates.Domain.Shared",
            ],
            RuntimePackageReferences:
            [
                $"CrestCreates.PalORM.Core@{Fixture.PalOrmVersion}",
                $"CrestCreates.PalORM.PostgreSql@{Fixture.PalOrmVersion}",
            ],
            PackageReferences:
            [
                $"CrestCreates.PalORM.SourceGen@{Fixture.PalOrmVersion}",
            ],
            ExtraItems:
            [
                "<CrestPalOrmMapping Include=\"FeedConsumer.FeedMappedItem\" Table=\"p4a_sa7_feed_items\" />",
            ],
            ExtraProperties: ["EmitCompilerGeneratedFiles=true"],
            ExtraPackageSources: [Fixture.PalOrmFeedDirectory, NuGetOrgSource],
            IncludeCoreAbstractionsPackage: false,
            IsolatedPackageCache: true);

        var project = await CreatePackageConsumerAsync(spec);
        var build = await BuildAsync(project);

        build.ExitCode.Should().Be(0, build.StandardOutput + build.StandardError);

        // The isolated cache is the feed-consumption proof: the fixture redirected the global
        // packages folder, and the pinned crest version exists only in the vendored third_party feed.
        var isolatedPackages = Path.Combine(Fixture.FixtureRoot, "packages");
        foreach (var packageId in new[]
                 {
                     "crestcreates.palorm.core",
                     "crestcreates.palorm.postgresql",
                     "crestcreates.palorm.sourcegen",
                 })
        {
            Directory.Exists(Path.Combine(isolatedPackages, packageId, Fixture.PalOrmVersion.ToLowerInvariant()))
                .Should().BeTrue(
                    $"'{packageId}' must have been restored from the local feed into the isolated cache");
        }

        using (var assetsDocument = JsonDocument.Parse(
                   File.ReadAllText(Path.Combine(project.ProjectDirectory, "obj", "project.assets.json"))))
        {
            var libraries = assetsDocument.RootElement.GetProperty("libraries").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            foreach (var packageId in new[]
                     {
                         "CrestCreates.PalORM.Core",
                         "CrestCreates.PalORM.PostgreSql",
                         "CrestCreates.PalORM.SourceGen",
                     })
            {
                var expected = $"{packageId}/{Fixture.PalOrmVersion}";
                libraries.Should().Contain(
                    name => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase),
                    $"the consumer assets must carry '{expected}' as the packaged identity");
            }

            libraries.Where(name => name.StartsWith("CrestCreates.PalORM.", StringComparison.OrdinalIgnoreCase))
                .Should().OnlyContain(name => name.EndsWith("/" + Fixture.PalOrmVersion, StringComparison.Ordinal),
                    "every PalORM package must resolve to the single vendored crest version");

            assetsDocument.RootElement.GetProperty("packageFolders").EnumerateObject()
                .Select(folder => folder.Name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Should().Contain(
                    isolatedPackages.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    "the restore output must point at the isolated package cache");
        }

        var intermediate = Path.Combine(project.ProjectDirectory, "obj", "Debug", "net11.0");
        var declarationPath = Path.Combine(intermediate, "CrestCreates.PalOrmMappings.palorm-mapping.json");
        File.Exists(declarationPath).Should().BeTrue(
            $"the packaged toolchain must emit the mapping declaration at {declarationPath}");
        var declarationText = File.ReadAllText(declarationPath);

        using (var declaration = JsonDocument.Parse(declarationText))
        {
            var root = declaration.RootElement;
            root.GetProperty("schemaVersion").GetInt32().Should().Be(1);

            var entities = root.GetProperty("entities");
            entities.GetArrayLength().Should().Be(1);

            var entity = entities[0];
            entity.GetProperty("type").GetString().Should().Be("FeedConsumer.FeedMappedItem");
            entity.GetProperty("table").GetString().Should().Be("p4a_sa7_feed_items");
            entity.GetProperty("key").GetString().Should().Be("Id");
            entity.GetProperty("factory").GetString().Should().Be("Rehydrate");
            entity.GetProperty("tenantAware").GetBoolean().Should().BeFalse();
            entity.GetProperty("softDelete").GetBoolean().Should().BeFalse();

            var columns = entity.GetProperty("columns").EnumerateArray()
                .ToDictionary(
                    column => column.GetProperty("property").GetString()!,
                    column => column.GetProperty("column").GetString()!,
                    StringComparer.Ordinal);
            columns.Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Id"] = "id",
                ["Name"] = "name",
                ["Note"] = "note",
            });
        }

        declarationText.Should().NotContain("DomainEvents");

        var generatedRoots = new[] { "source-generators", "generated" }
            .Select(name => Path.Combine(intermediate, name))
            .Where(Directory.Exists)
            .ToArray();
        generatedRoots.Should().NotBeEmpty(
            "EmitCompilerGeneratedFiles must leave the PalORM generator output under the intermediate path");
        var generated = string.Concat(
            generatedRoots
                .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
                .Select(File.ReadAllText));
        generated.Should().Contain("p4a_sa7_feed_items",
            "the PalORM generator must consume the Crest-emitted declaration");
        generated.Should().Contain("Rehydrate");

        using var inputs = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(intermediate, "CrestCreates.Crud.inputs.json")));
        inputs.RootElement.GetProperty("palOrmMappings").EnumerateArray()
            .Select(mapping => mapping.GetString()!)
            .Should().Contain("FeedConsumer.FeedMappedItem -> p4a_sa7_feed_items");
    }

    [Fact]
    public async Task Native_consumer_materializes_the_real_base_entity_and_keeps_the_p4_native_signal()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            // The composite native signal (ELF entry, no CoreCLR host) is pinned to linux-x64; the
            // in-repo native gate owns any wider platform matrix.
            return;
        }

        var spec = new ConsumerSpec(
            Transport: "Package",
            SourceFiles: [RealEntitySource, NativeProgramSource],
            ProjectReferences:
            [
                "src/Core/CrestCreates.Core.Abstractions",
                "src/Framework/Ddd/CrestCreates.Domain.Shared",
                "src/Framework/Ddd/CrestCreates.Domain",
            ],
            RuntimePackageReferences:
            [
                $"CrestCreates.PalORM.Core@{Fixture.PalOrmVersion}",
                $"CrestCreates.PalORM.PostgreSql@{Fixture.PalOrmVersion}",
            ],
            PackageReferences:
            [
                $"CrestCreates.PalORM.SourceGen@{Fixture.PalOrmVersion}",
            ],
            ExtraItems:
            [
                "<CrestPalOrmMapping Include=\"CompositionConsumer.MaterializedItem\" Table=\"p4a_sa7_items\" />",
            ],
            ExtraProperties:
            [
                "OutputType=Exe",
                "PublishAot=true",
                "InvariantGlobalization=true",
                "EmitCompilerGeneratedFiles=true",
            ],
            ExtraPackageSources: [Fixture.PalOrmFeedDirectory, NuGetOrgSource],
            IncludeCoreAbstractionsPackage: false,
            IsolatedPackageCache: false);

        var project = await CreatePackageConsumerAsync(spec);
        var projectId = Path.GetFileName(project.ProjectDirectory);
        var outputDirectory = Path.Combine(Fixture.PublishDirectory, projectId);
        Directory.CreateDirectory(outputDirectory);

        var publish = await PublishAotAsync(project, outputDirectory);
        publish.ExitCode.Should().Be(0, publish.StandardOutput + publish.StandardError);

        var executable = Path.Combine(outputDirectory, projectId);
        AssertNativeAotArtifacts(outputDirectory, projectId, executable);

        var run = await RunExecutableAsync(executable, TimeSpan.FromMinutes(2));
        run.TimedOut.Should().BeFalse("the native probe must terminate by itself");
        run.ExitCode.Should().Be(0, run.Output);
        run.Output.Should().Contain("table:PASS");
        run.Output.Should().Contain("columns:PASS");
        run.Output.Should().Contain("materialize:PASS");
        run.Output.Should().Contain("ddl:PASS");
        run.Output.Should().Contain(NativeSentinel,
            "the total sentinel must be printed only after every probe line passed");
    }

    /// <summary>
    /// The P4 composite native signal: a silently downgraded self-contained IL publish would satisfy
    /// the exit-code assertions while proving nothing.
    /// </summary>
    private static void AssertNativeAotArtifacts(string outputDirectory, string projectId, string executable)
    {
        File.Exists(executable).Should().BeTrue("the native AOT publish must produce the entry executable");

        var header = new byte[4];
        using (var stream = File.OpenRead(executable))
        {
            stream.ReadExactly(header);
        }

        header.Should().Equal(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' },
            "the entry point must be a native ELF binary; a managed apphost would still need the CoreCLR");

        File.Exists(Path.Combine(outputDirectory, projectId + ".runtimeconfig.json"))
            .Should().BeFalse("a native AOT publish must not ship a CoreCLR runtime configuration");

        File.Exists(Path.Combine(outputDirectory, projectId + ".dll"))
            .Should().BeFalse("the entry assembly must not remain a managed IL assembly");

        foreach (var hostLibrary in new[] { "libcoreclr.so", "libhostfxr.so", "libhostpolicy.so" })
        {
            File.Exists(Path.Combine(outputDirectory, hostLibrary)).Should().BeFalse(
                $"a native AOT publish must not ship the CoreCLR host library '{hostLibrary}'");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                executable,
                File.GetUnixFileMode(executable)
                | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    private static async Task<(int ExitCode, string Output, bool TimedOut)> RunExecutableAsync(
        string executable,
        TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();

        using var timeoutSource = new CancellationTokenSource(timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            try { process.Kill(true); } catch { }
        }

        var output = await outputTask + await errorTask;
        return (process.HasExited ? process.ExitCode : -1, output, timedOut);
    }
}
