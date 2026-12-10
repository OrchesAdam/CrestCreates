using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CrestCreates.Domain.Shared.Attributes;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// #197 P4a S-A6: the <c>prepare-crud</c> external mapping transport must emit the crest.4
/// <c>*.palorm-mapping.json</c> declaration (schemaVersion 1) from the one entity model, and every
/// contract violation must fail closed with CCCREPO006 instead of a silent partial mapping.
/// </summary>
public class PalOrmExternalMappingPrecompileTests
{
    private const string WidgetSource = """
        using System;
        using CrestCreates.Domain.Shared.Attributes;

        namespace Sa6.Domain
        {
            public class Widget
            {
                public Guid Id { get; private set; }
                public string Name { get; private set; } = string.Empty;
                public string? Note { get; private set; }

                [EntityMaterializer]
                public static Widget Rehydrate(Guid id, string name, string? note)
                    => new Widget { Id = id, Name = name, Note = note };
            }
        }
        """;

    private static readonly string[] ReferencePaths = BuildReferencePaths();

    [Fact]
    public void Prepare_crud_emits_the_schema_version_one_declaration_for_the_selected_entity()
    {
        var directory = NewDirectory();
        try
        {
            var response = CrudPrecompileProducer.Invoke("prepare-crud", directory, new
            {
                AssemblyName = "Sa6.Application",
                Sources = Sources(WidgetSource),
                ReferencePaths = ReferencePaths,
                LangVersion = "latest",
                Nullable = "enable",
                PalOrmMappings = new[] { new { TypeName = "Sa6.Domain.Widget", TableName = "sa6_widgets" } },
            });

            response.GetProperty("Diagnostics").GetArrayLength().Should().Be(0);
            var json = Encoding.UTF8.GetString(
                response.GetProperty("PalOrmMappingBytes").GetBytesFromBase64());
            json.Should().Be(
                "{\"schemaVersion\":1,\"entities\":[{\"type\":\"Sa6.Domain.Widget\","
                + "\"table\":\"sa6_widgets\",\"key\":\"Id\",\"factory\":\"Rehydrate\","
                + "\"tenantAware\":false,\"softDelete\":false,\"columns\":["
                + "{\"property\":\"Id\",\"column\":\"id\"},"
                + "{\"property\":\"Name\",\"column\":\"name\"},"
                + "{\"property\":\"Note\",\"column\":\"note\"}]}]}");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Prepare_crud_without_selections_emits_a_complete_empty_declaration_document()
    {
        var directory = NewDirectory();
        try
        {
            var response = CrudPrecompileProducer.Invoke("prepare-crud", directory, new
            {
                AssemblyName = "Sa6.Application",
                Sources = Sources(WidgetSource),
                ReferencePaths = ReferencePaths,
                LangVersion = "latest",
                Nullable = "enable",
            });

            response.GetProperty("Diagnostics").GetArrayLength().Should().Be(0);
            var json = Encoding.UTF8.GetString(
                response.GetProperty("PalOrmMappingBytes").GetBytesFromBase64());
            json.Should().Be("{\"schemaVersion\":1,\"entities\":[]}");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Prepare_crud_omits_the_factory_key_for_the_object_initializer_strategy()
    {
        // G4A-R6-03: the schemaVersion-1 wire contract is frozen for both materialization kinds.
        // ObjectInitializer (public parameterless constructor, no [EntityMaterializer]) must omit the
        // "factory" key entirely — crest.4 rejects a present-but-null factory (PALORM060), so an
        // explicit "factory":null or "factory":"" is invalid protocol, and StaticFactory must emit a
        // valid factory name (locked by the exact JSON in the test above). The invalid kind emits no
        // declaration at all (locked by the missing-factory negative control below).
        const string initializerSource = """
            using System;

            namespace Sa6.Domain
            {
                public class Widget
                {
                    public Guid Id { get; set; }
                    public string Name { get; set; } = string.Empty;
                    public string? Note { get; set; }
                }
            }
            """;
        var directory = NewDirectory();
        try
        {
            var response = CrudPrecompileProducer.Invoke("prepare-crud", directory, new
            {
                AssemblyName = "Sa6.Application",
                Sources = Sources(initializerSource),
                ReferencePaths = ReferencePaths,
                LangVersion = "latest",
                Nullable = "enable",
                PalOrmMappings = new[] { new { TypeName = "Sa6.Domain.Widget", TableName = "sa6_widgets" } },
            });

            response.GetProperty("Diagnostics").GetArrayLength().Should().Be(0);
            var json = Encoding.UTF8.GetString(
                response.GetProperty("PalOrmMappingBytes").GetBytesFromBase64());
            json.Should().Be(
                "{\"schemaVersion\":1,\"entities\":[{\"type\":\"Sa6.Domain.Widget\","
                + "\"table\":\"sa6_widgets\",\"key\":\"Id\","
                + "\"tenantAware\":false,\"softDelete\":false,\"columns\":["
                + "{\"property\":\"Id\",\"column\":\"id\"},"
                + "{\"property\":\"Name\",\"column\":\"name\"},"
                + "{\"property\":\"Note\",\"column\":\"note\"}]}]}",
                "the object-initializer strategy must omit the factory key; the fork treats an absent " +
                "factory as the object-initializer materialization");

            using var document = JsonDocument.Parse(json);
            var entity = document.RootElement.GetProperty("entities")[0];
            entity.TryGetProperty("factory", out _).Should().BeFalse(
                "a present-but-null or empty factory is invalid protocol, so the key must be absent");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("missing-factory", "public parameterless constructor")]
    [InlineData("factory-arity", "must accept every mapped property exactly once")]
    [InlineData("factory-type", "does not match the mapped property")]
    [InlineData("soft-delete", "ISoftDelete")]
    [InlineData("unknown-type", "was not found in the compilation")]
    public void Prepare_crud_fails_closed_with_cccrep006(string mutation, string expected)
    {
        var directory = NewDirectory();
        try
        {
            var typeName = mutation == "unknown-type" ? "Sa6.Domain.Missing" : "Sa6.Domain.Widget";
            var response = CrudPrecompileProducer.Invoke(
                "prepare-crud",
                directory,
                new
                {
                    AssemblyName = "Sa6.Application",
                    Sources = Sources(MutationSource(mutation)),
                    ReferencePaths = ReferencePaths,
                    LangVersion = "latest",
                    Nullable = "enable",
                    PalOrmMappings = new[] { new { TypeName = typeName, TableName = "sa6_widgets" } },
                },
                allowFailure: true);

            var diagnostics = response.GetProperty("Diagnostics").EnumerateArray().ToArray();
            diagnostics.Should().NotBeEmpty();
            diagnostics.Should().OnlyContain(diagnostic =>
                diagnostic.GetProperty("Id").GetString() == "CCCREPO006");
            diagnostics.Select(diagnostic => diagnostic.GetProperty("Message").GetString())
                .Should().Contain(message => message!.Contains(expected, StringComparison.Ordinal));

            response.GetProperty("PalOrmMappingBytes").ValueKind.Should().Be(JsonValueKind.Null);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string MutationSource(string mutation) => mutation switch
    {
        "missing-factory" => """
            using System;

            namespace Sa6.Domain
            {
                public class Widget
                {
                    public Guid Id { get; private set; }
                    public string Name { get; private set; } = string.Empty;
                    public string? Note { get; private set; }

                    private Widget() { }
                }
            }
            """,
        "factory-arity" => """
            using System;
            using CrestCreates.Domain.Shared.Attributes;

            namespace Sa6.Domain
            {
                public class Widget
                {
                    public Guid Id { get; private set; }
                    public string Name { get; private set; } = string.Empty;

                    [EntityMaterializer]
                    public static Widget Rehydrate(Guid id) => new Widget { Id = id };
                }
            }
            """,
        "factory-type" => """
            using System;
            using CrestCreates.Domain.Shared.Attributes;

            namespace Sa6.Domain
            {
                public class Widget
                {
                    public Guid Id { get; private set; }
                    public string Name { get; private set; } = string.Empty;

                    [EntityMaterializer]
                    public static Widget Rehydrate(Guid id, int name)
                        => new Widget { Id = id };
                }
            }
            """,
        "soft-delete" => """
            using System;
            using CrestCreates.Domain.Shared.Attributes;
            using CrestCreates.Domain.Shared.Entities.Auditing;

            namespace Sa6.Domain
            {
                public class Widget : ISoftDelete
                {
                    public Guid Id { get; set; }
                    public bool IsDeleted { get; set; }
                    public DateTime? DeletionTime { get; set; }
                    public Guid? DeleterId { get; set; }
                }
            }
            """,
        _ => WidgetSource,
    };

    private static object[] Sources(string source) =>
        [new { Path = "Declaration.cs", Text = source }];

    private static string[] BuildReferencePaths()
    {
        var paths = new List<string>
        {
            typeof(object).Assembly.Location,
            typeof(EntityMaterializerAttribute).Assembly.Location,
        };
        foreach (var name in new[] { "System.Runtime", "netstandard", "System.Collections", "System.Linq" })
        {
            try
            {
                paths.Add(System.Reflection.Assembly.Load(name).Location);
            }
            catch (Exception)
            {
                // Optional reference unavailable in this harness.
            }
        }

        paths.AddRange(CrudConsumerFrameworkClosure.SharedFrameworkAssemblies());
        return paths.Distinct().ToArray();
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "crud-palorm-mapping-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
