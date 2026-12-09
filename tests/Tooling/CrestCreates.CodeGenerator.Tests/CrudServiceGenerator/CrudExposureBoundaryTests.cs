using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrestCreates.CodeGenerator.EntityGenerator;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Tooling.CrudGeneration;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// #197 P4a S-A4 (D-A3): CRUD exposure is a dual explicit authorization. The entity must declare
/// <c>[Entity(CrudExposure = Full)]</c> and the service must declare <c>[GenerateCrudService(typeof(T))]</c>;
/// either half missing, an undeclared enum member, or an aggregate-root shape fails closed with no model
/// and therefore no CRUD capability/artifact. <c>None</c> only closes the automatic CRUD surface — the
/// entity generator keeps materializing the repository and mapping products.
/// </summary>
public class CrudExposureBoundaryTests
{
    private const string PalOrmStubs = """
        namespace PalORM
        {
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class TableAttribute : System.Attribute
            {
                public TableAttribute(string name) { Name = name; }
                public string Name { get; }
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class KeyAttribute : System.Attribute
            {
                public bool AutoIncrement { get; init; } = true;
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class ColumnAttribute : System.Attribute
            {
                public ColumnAttribute(string name) { Name = name; }
                public string Name { get; }
                public StoreAs StoreAs { get; init; }
            }

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class NotMappedAttribute : System.Attribute { }

            public enum StoreAs { Default, AsInt32, AsInt64, AsString }
        }
        """;

    private static string ServiceDeclaration(string entityName = "Product") => $$"""
        namespace Shop.Application.Products
        {
            [CrestCreates.Domain.Shared.Attributes.GenerateCrudService(
                typeof(Shop.Domain.Entities.{{entityName}}), RoutePrefix = "/api/products")]
            public partial class ProductAppService
            {
            }
        }
        """;

    private static string EfCoreDeclaration(string entityAttributes, bool withService = true) => $$"""
        using System;
        using CrestCreates.Domain.Shared.Attributes;

        namespace Shop.Domain.Entities
        {
            {{entityAttributes}}
            public class Product
            {
                public Guid Id { get; set; }
                public string Name { get; set; } = string.Empty;
                public decimal Price { get; set; }
            }
        }

        {{(withService ? ServiceDeclaration() : string.Empty)}}
        """;

    private static string PalOrmDeclaration(string entityAttributes) => $$"""
        using System;
        using CrestCreates.Domain.Shared.Attributes;

        namespace Shop.Domain.Entities
        {
            {{entityAttributes}}
            public class Product
            {
                [PalORM.Key(AutoIncrement = false)]
                [PalORM.Column("id")]
                public Guid Id { get; set; }

                [PalORM.Column("name")]
                public string Name { get; set; } = string.Empty;
            }
        }

        {{ServiceDeclaration()}}
        """;

    private static readonly string[] DeclaredReferenceNames =
    [
        "System.Runtime",
        "netstandard",
        "System.Collections",
        "System.Collections.Concurrent",
        "System.Linq",
        "System.Linq.Expressions",
        "System.Threading.Tasks",
        "System.ComponentModel",
        "System.ComponentModel.Annotations",
        "System.Text.Json",
        "CrestCreates.Domain",
        "CrestCreates.Authorization.Abstractions",
        "CrestCreates.Application.Contracts",
        "CrestCreates.Core.Abstractions",
        "CrestCreates.DynamicApi",
        "CrestCreates.DynamicApi.Abstractions",
        "CrestCreates.Capability.Abstractions",
        "CrestCreates.Metadata.Abstractions",
        "CrestCreates.Validation",
        "Microsoft.AspNetCore.Http",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.AspNetCore.Mvc.Core",
        "Rougamo",
    ];

    private static IReadOnlyList<MetadataReference> ClosureReferences()
    {
        var referencePaths = new List<string> { typeof(object).Assembly.Location };
        referencePaths.Add(typeof(GenerateCrudServiceAttribute).Assembly.Location);
        foreach (var referenceName in DeclaredReferenceNames)
        {
            try
            {
                referencePaths.Add(System.Reflection.Assembly.Load(referenceName).Location);
            }
            catch (Exception)
            {
                // Optional reference unavailable in this harness: the same closure rule as the
                // existing formal-declaration baselines.
            }
        }

        referencePaths.AddRange(CrudConsumerFrameworkClosure.SharedFrameworkAssemblies());
        return referencePaths
            .Distinct()
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    private static readonly IReadOnlyList<MetadataReference> References = ClosureReferences();

    private static Compilation CreateCompilation(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        return CSharpCompilation.Create(
            "Shop.Application",
            [
                CSharpSyntaxTree.ParseText(PalOrmStubs, parseOptions, "PalOrmStubs.cs"),
                CSharpSyntaxTree.ParseText(source, parseOptions, "Declaration.cs"),
            ],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static CrudModelBuildResult Build(string source, string provider = CrudQueryProviders.EfCore) =>
        CrudGenerationModelBuilder.Build(CreateCompilation(source), "Shop.Application", provider);

    private static void AssertRejected(
        CrudModelBuildResult result,
        string diagnosticId,
        string messageFragment)
    {
        result.Models.Should().BeEmpty(
            "a rejected exposure boundary must not produce a partial model or CRUD capability");
        result.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Id == diagnosticId
                          && diagnostic.Message.Contains(messageFragment, StringComparison.Ordinal),
            $"{diagnosticId} must name the violated boundary; got: "
            + string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
    }

    [Fact]
    public void Full_exposure_with_a_service_declaration_builds_the_ef_surface()
    {
        var result = Build(EfCoreDeclaration("[Entity(CrudExposure = CrudExposure.Full)]"));

        result.Diagnostics.Should().BeEmpty(
            string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        var model = result.Models.Should().ContainSingle().Subject;
        model.QueryProvider.Should().Be("EfCore");
        CrudArtifactEmitter.Emit(model).Should().NotBeEmpty(
            "Full exposure plus a formal service declaration is the one combination that materializes the surface");
    }

    [Fact]
    public void Full_exposure_with_a_service_declaration_builds_the_palorm_surface()
    {
        var result = Build(
            PalOrmDeclaration(
                "[PalORM.Table(\"products\")]\n        [Entity(CrudExposure = CrudExposure.Full, OrmProvider = \"PalOrm\")]"),
            CrudQueryProviders.PalOrm);

        result.Diagnostics.Should().BeEmpty(
            string.Join(" | ", result.Diagnostics.Select(issue => issue.ToDisplayString())));
        result.Models.Should().ContainSingle().Which.QueryProvider.Should().Be("PalOrm");
    }

    [Fact]
    public void An_entity_without_an_entity_attribute_defaults_to_none_and_fails_closed()
    {
        var result = Build(EfCoreDeclaration("// no [Entity]"));

        AssertRejected(
            result,
            CrudDiagnosticIds.CrudExposureNotGranted,
            "does not grant automatic CRUD exposure");
        result.Diagnostics.Should().ContainSingle(
            "the exposure gate must be the recorded reason, not a downstream symptom");
    }

    [Fact]
    public void An_explicit_none_exposure_fails_closed_even_with_a_service_declaration()
    {
        var result = Build(EfCoreDeclaration("[Entity(CrudExposure = CrudExposure.None)]"));

        AssertRejected(
            result,
            CrudDiagnosticIds.CrudExposureNotGranted,
            "[Entity(CrudExposure = CrudExposure.Full)]");
    }

    [Fact]
    public void An_unsupported_exposure_member_fails_closed()
    {
        var result = Build(EfCoreDeclaration("[Entity(CrudExposure = (CrudExposure)7)]"));

        AssertRejected(
            result,
            CrudDiagnosticIds.CrudExposureUnsupported,
            "7");
    }

    [Fact]
    public void An_aggregate_root_with_full_exposure_fails_closed()
    {
        var source = """
            using System;
            using CrestCreates.Domain.Shared.Attributes;

            namespace Shop.Domain.Entities
            {
                [Entity(CrudExposure = CrudExposure.Full)]
                public class Product : CrestCreates.Domain.Entities.AggregateRoot<Guid>
                {
                    public Product()
                    {
                    }

                    public string Name { get; set; } = string.Empty;
                }
            }

            namespace Shop.Application.Products
            {
                [GenerateCrudService(typeof(Shop.Domain.Entities.Product), RoutePrefix = "/api/products")]
                public partial class ProductAppService
                {
                }
            }
            """;

        var result = Build(source);

        AssertRejected(
            result,
            CrudDiagnosticIds.AggregateCrudUnsupported,
            "aggregate root");
    }

    [Fact]
    public void Full_exposure_does_not_relax_the_crud_shape_contract()
    {
        var source = EfCoreDeclaration("[Entity(CrudExposure = CrudExposure.Full)]")
            .Replace(
                "public class Product\n    {\n",
                "public class Product\n    {\n        private Product() { }\n");

        var result = Build(source);

        AssertRejected(
            result,
            CrudDiagnosticIds.StaticClosureUnsupported,
            "public parameterless constructor");
    }

    [Fact]
    public void Full_exposure_without_a_service_declaration_generates_nothing()
    {
        var result = Build(EfCoreDeclaration(
            "[Entity(CrudExposure = CrudExposure.Full)]",
            withService: false));

        result.Models.Should().BeEmpty(
            "the semantic qualification alone never generates a CRUD surface");
        result.Diagnostics.Should().BeEmpty(
            "an exposed but undeclared entity is not an error; generation stays request-driven");
    }

    [Fact]
    public void None_exposure_leaves_repository_and_mapping_generation_unchanged()
    {
        var source = EfCoreDeclaration("[Entity(CrudExposure = CrudExposure.None)]");
        var compilation = CreateCompilation(source);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new EntitySourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
        var files = driver.GetRunResult().GeneratedTrees
            .Select(tree => Path.GetFileName(tree.FilePath))
            .ToArray();

        files.Should().Contain("ProductRepositoryBase.g.cs",
            "None closes only the automatic CRUD surface, not persistence/repository generation");
        files.Should().Contain("ProductMapping.g.cs",
            "None does not block the ORM mapping products either");
        files.Should().NotContain(
            name => name.Contains("Crud", StringComparison.OrdinalIgnoreCase),
            "the entity generator must not materialize CRUD products under any exposure");
    }
}
