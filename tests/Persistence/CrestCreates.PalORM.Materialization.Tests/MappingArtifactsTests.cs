using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace CrestCreates.PalORM.Materialization.Tests;

/// <summary>
/// #197 P4a S-A6 build-stage assertions: the consumer-declared <c>&lt;CrestPalOrmMapping&gt;</c> item goes
/// through the real CRUD precompile chain, so these tests read the artifacts the build actually produced
/// in this project's <c>obj</c> instead of trusting the in-memory contract.
/// </summary>
public class MappingArtifactsTests
{
    private const string AssetTypeName = "CrestCreates.Sample.AssetManagement.Domain.Entities.Asset";
    private const string TableName = "p4a_sa6_assets";
    private const string BaselineTypeName = "CrestCreates.PalORM.Materialization.Tests.BaselineAssetRow";
    private const string BaselineTableName = "p4a_sa6_baseline_assets";

    private static readonly Dictionary<string, string> ExpectedColumns = new(StringComparer.Ordinal)
    {
        ["Id"] = "id",
        ["TenantId"] = "tenant_id",
        ["AssetTag"] = "asset_tag",
        ["Name"] = "name",
        ["Description"] = "description",
        ["Category"] = "category",
        ["OrganizationId"] = "organization_id",
        ["Location"] = "location",
        ["Status"] = "status",
        ["AssignedUserId"] = "assigned_user_id",
        ["ActiveAssignmentId"] = "active_assignment_id",
        ["MaintenanceWorkflowInstanceId"] = "maintenance_workflow_instance_id",
        ["ConcurrencyStamp"] = "concurrency_stamp",
        ["CreationTime"] = "creation_time",
        ["LastModificationTime"] = "last_modification_time",
        ["CreatorId"] = "creator_id",
        ["LastModifierId"] = "last_modifier_id",
    };

    [Fact]
    public void Declaration_describes_the_real_asset_with_the_schema_version_one_protocol()
    {
        var path = Path.Combine(IntermediateDirectory(), "CrestCreates.PalOrmMappings.palorm-mapping.json");
        File.Exists(path).Should().BeTrue($"the CRUD precompile must emit the mapping declaration at {path}");

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        root.GetProperty("schemaVersion").GetInt32().Should().Be(1);

        var entities = root.GetProperty("entities");
        entities.GetArrayLength().Should().Be(2,
            "the project declares the asset and its same-shape R4-02 baseline");

        var entity = entities.EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == AssetTypeName);
        entity.GetProperty("type").GetString().Should().Be(AssetTypeName);
        entity.GetProperty("table").GetString().Should().Be(TableName);
        entity.GetProperty("key").GetString().Should().Be("Id");
        entity.GetProperty("factory").GetString().Should().Be("Rehydrate");
        entity.GetProperty("tenantAware").GetBoolean().Should().BeTrue();
        entity.GetProperty("softDelete").GetBoolean().Should().BeFalse();

        var columns = entity.GetProperty("columns").EnumerateArray()
            .ToDictionary(
                column => column.GetProperty("property").GetString()!,
                column => column.GetProperty("column").GetString()!,
                StringComparer.Ordinal);
        columns.Should().Equal(ExpectedColumns, "every mapped property keeps the snake_case convention");
        columns.Values.Should().NotContain("domain_events");

        var baseline = entities.EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == BaselineTypeName);
        baseline.GetProperty("table").GetString().Should().Be(BaselineTableName);
        baseline.GetProperty("key").GetString().Should().Be("Id");
        baseline.TryGetProperty("factory", out _).Should().BeFalse(
            "the object-initializer strategy omits the factory key; crest.4 rejects a present-but-null factory");
        baseline.GetProperty("tenantAware").GetBoolean().Should().BeTrue();
        baseline.GetProperty("softDelete").GetBoolean().Should().BeFalse();

        var baselineColumns = baseline.GetProperty("columns").EnumerateArray()
            .ToDictionary(
                column => column.GetProperty("property").GetString()!,
                column => column.GetProperty("column").GetString()!,
                StringComparer.Ordinal);
        baselineColumns.Should().Equal(ExpectedColumns,
            "the baseline shares the same base chain, so the mapped shape matches Asset column for column");

        // Serialization members never reach the persistence protocol.
        File.ReadAllText(path).Should().NotContain("DomainEvents");
    }

    [Fact]
    public void Generated_materializer_uses_the_stamped_factory_and_never_mentions_serialization_members()
    {
        var intermediate = IntermediateDirectory();
        var roots = new[] { "source-generators", "generated" }
            .Select(name => Path.Combine(intermediate, name))
            .Where(Directory.Exists)
            .ToArray();
        roots.Should().NotBeEmpty("the PalORM generator output must stay on disk under the intermediate path");

        var generated = roots
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
            .ToArray();
        generated.Should().NotBeEmpty();

        var text = string.Concat(generated.Select(File.ReadAllText));
        text.Should().Contain(TableName, "the PalORM generator consumed the Crest-emitted declaration");
        text.Should().Contain(BaselineTableName, "the R4-02 baseline declaration is consumed too");
        text.Should().Contain("Rehydrate", "the external mapping binds the [EntityMaterializer] factory");
        text.Should().NotContain("DomainEvents");
    }

    [Fact]
    public void Aggregate_crud_exposure_stays_none_and_the_outputs_manifest_records_no_artifacts()
    {
        var outputsPath = Path.Combine(IntermediateDirectory(), "CrestCreates.Crud.outputs.json");
        File.Exists(outputsPath).Should().BeTrue($"the CRUD stage must publish its outputs manifest at {outputsPath}");

        using var document = JsonDocument.Parse(File.ReadAllText(outputsPath));
        var root = document.RootElement;

        root.GetProperty("SchemaVersion").GetString().Should().Be("crud-artifacts-v1");
        root.GetProperty("Entries").GetArrayLength().Should().Be(0);

        var bundlePath = Path.Combine(IntermediateDirectory(), "CrestCreates.Crud.g.cs");
        if (File.Exists(bundlePath))
        {
            File.ReadAllText(bundlePath).Should().NotContain("AssetAppService");
        }
    }

    [Fact]
    public void Input_manifest_records_the_consumer_mapping_selection()
    {
        var path = Path.Combine(IntermediateDirectory(), "CrestCreates.Crud.inputs.json");
        File.Exists(path).Should().BeTrue($"the input fingerprint must exist at {path}");

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var mappings = document.RootElement.GetProperty("palOrmMappings")
            .EnumerateArray()
            .Select(item => item.GetString()!)
            .ToArray();
        mappings.Should().Contain($"{AssetTypeName} -> {TableName}");
        mappings.Should().Contain($"{BaselineTypeName} -> {BaselineTableName}");
    }

    private static string IntermediateDirectory()
    {
        // bin/<configuration>/<tfm> -> <project>/obj/<configuration>/<tfm>
        var targetFramework = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = targetFramework.Parent!.Name;
        var projectDirectory = targetFramework.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(projectDirectory, "obj", configuration, targetFramework.Name);
    }
}
