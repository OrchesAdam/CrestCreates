using System.Linq;
using CrestCreates.CodeGenerator.Tests.TestHelpers;
using CrestCreates.Tooling.HttpProjection;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace CrestCreates.CodeGenerator.Tests.AppServiceCompatibilityGenerator;

/// <summary>
/// S3 context contract: the declared <c>Context</c> flows from the attribute through the frozen
/// model into the emitted descriptor, and the default Host emission stays byte-identical.
/// </summary>
public sealed class AppServiceHttpContextRequirementTests
{
    private const string ContractSource = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using CrestCreates.Domain.Shared.Attributes;

        namespace Shop.Contracts
        {
            public sealed class WidgetDto { public Guid Id { get; set; } public string Name { get; set; } = ""; }

            public interface IWidgetAppService
            {
                [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "{id}", Kind = HttpProjectionOperationKind.Query, Permissions = new[] { "Widget.Get" }, Context = HttpProjectionContextRequirement.Tenant)]
                Task<WidgetDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

                [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "public", Kind = HttpProjectionOperationKind.Query, Context = HttpProjectionContextRequirement.Anonymous)]
                Task<WidgetDto> GetPublicAsync(CancellationToken cancellationToken = default);

                [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "host", Kind = HttpProjectionOperationKind.Query)]
                Task<WidgetDto> GetHostAsync(CancellationToken cancellationToken = default);
            }
        }

        namespace Shop.Http
        {
            [CapabilityCompatibilityProjection(
                ContractType = typeof(Shop.Contracts.IWidgetAppService),
                RoutePrefix = "api/widgets")]
            public static class WidgetHttpProjection { }
        }
        """;

    private const string ContradictoryContractSource = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using CrestCreates.Domain.Shared.Attributes;

        namespace Shop.Contracts
        {
            public sealed class WidgetDto { public Guid Id { get; set; } }

            public interface IWidgetAppService
            {
                [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "{id}", Kind = HttpProjectionOperationKind.Query, Permissions = new[] { "Widget.Get" }, Context = HttpProjectionContextRequirement.Anonymous)]
                Task<WidgetDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
            }
        }

        namespace Shop.Http
        {
            [CapabilityCompatibilityProjection(
                ContractType = typeof(Shop.Contracts.IWidgetAppService),
                RoutePrefix = "api/widgets")]
            public static class WidgetHttpProjection { }
        }
        """;

    private const string JsonContextStub = """
        namespace Generated.Tests
        {
            public static class HttpJsonContextStub
            {
                public static System.Text.Json.Serialization.JsonSerializerContext Default = null!;
            }
        }
        """;

    [Fact]
    public void Declared_context_flows_into_model_and_emitted_descriptor()
    {
        var (model, _, artifacts) = Emit(ContractSource);

        var tenantAction = model.Actions.Single(a => a.Name == "GetByIdAsync");
        tenantAction.ContextRequirement.Should().Be(AppServiceHttpContextRequirement.Tenant);
        model.Actions.Single(a => a.Name == "GetPublicAsync")
            .ContextRequirement.Should().Be(AppServiceHttpContextRequirement.Anonymous);
        model.Actions.Single(a => a.Name == "GetHostAsync")
            .ContextRequirement.Should().Be(AppServiceHttpContextRequirement.Host);

        var source = artifacts.Single().Source;
        source.Should().Contain(
            "ContextRequirement = global::CrestCreates.Metadata.Abstractions.DescriptorCapability.CapabilityContextRequirement.Tenant,");
        source.Should().Contain(
            "IdentityRequirement = global::CrestCreates.Metadata.Abstractions.DescriptorCapability.CapabilityIdentityRequirement.Authenticated,");
        source.Should().Contain(
            "ContextRequirement = global::CrestCreates.Metadata.Abstractions.DescriptorCapability.CapabilityContextRequirement.Anonymous,");
        source.Should().Contain("CapabilityEndpointAuthorizationMode.AllowAnonymous,");
    }

    [Fact]
    public void Default_host_declaration_emits_no_context_lines()
    {
        var (_, _, artifacts) = Emit(ContractSource);
        var hostDescriptorStart = artifacts.Single().Source;

        var defaultOnlyCompilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "Shop.Http",
            new[] { ContractSource.Replace(
                ", Context = HttpProjectionContextRequirement.Tenant", string.Empty).Replace(
                ", Context = HttpProjectionContextRequirement.Anonymous", string.Empty) });
        var anchor = defaultOnlyCompilation.GetTypeByMetadataName("Shop.Http.WidgetHttpProjection")!;
        var result = AppServiceHttpProjectionModelBuilder.Build(defaultOnlyCompilation, anchor);
        result.HasErrors.Should().BeFalse();
        var options = AppServiceHttpEmissionOptions.ForContract(result.Model!.ContractFullName) with
        {
            JsonContextFullName = "global::Generated.Tests.HttpJsonContextStub",
        };
        var defaultSource = AppServiceHttpProjectionEmitter.Emit(result.Model, options).Single().Source;

        defaultSource.Should().NotContain("ContextRequirement = ");
        defaultSource.Should().NotContain("IdentityRequirement = ");
        hostDescriptorStart.Should().NotBe(defaultSource);
    }

    [Fact]
    public void Anonymous_with_permissions_is_a_declaration_contradiction()
    {
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "Shop.Http", new[] { ContradictoryContractSource });
        var anchor = compilation.GetTypeByMetadataName("Shop.Http.WidgetHttpProjection")!;

        var result = AppServiceHttpProjectionModelBuilder.Build(compilation, anchor);

        result.HasErrors.Should().BeTrue();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Id == AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction
            && diagnostic.Message.Contains("Anonymous"));
    }

    [Fact]
    public void Context_descriptor_artifacts_compile_against_the_real_runtime_assemblies()
    {
        var (_, _, artifacts) = Emit(ContractSource);
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation(
            "Shop.Http",
            new[] { ContractSource, JsonContextStub }
                .Concat(artifacts.Select(a => a.Source))
                .ToArray(),
            additionalReferences: new[]
            {
                "CrestCreates.Metadata",
                "CrestCreates.Metadata.Abstractions",
                "CrestCreates.Capability.Abstractions",
                "CrestCreates.DynamicApi.Abstractions",
                "CrestCreates.Schema.Abstractions",
                "CrestCreates.Metadata.Abstractions.CanonicalHashing",
                "CrestCreates.Accountability.Abstractions",
            },
            additionalMetadataReferences: new[]
            {
                MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Options.IConfigureOptions<>).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Http.Json.JsonOptions).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Text.Json.JsonSerializer).Assembly.Location),
            });

        var errors = compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())
            .ToArray();
        errors.Should().BeEmpty("the context-annotated artifacts must compile as ordinary source");
    }

    private static (AppServiceHttpProjectionModel Model, AppServiceHttpEmissionOptions Options, System.Collections.Generic.IReadOnlyList<AppServiceHttpArtifact> Artifacts) Emit(string contractSource)
    {
        var compilation = SourceGeneratorTestHelper.CreateAnalysisCompilation("Shop.Http", new[] { contractSource });
        var anchor = compilation.GetTypeByMetadataName("Shop.Http.WidgetHttpProjection")!;
        var result = AppServiceHttpProjectionModelBuilder.Build(compilation, anchor);
        result.HasErrors.Should().BeFalse(string.Join(" | ", result.Diagnostics.Select(d => d.ToDisplayString())));
        var options = AppServiceHttpEmissionOptions.ForContract(result.Model!.ContractFullName) with
        {
            JsonContextFullName = "global::Generated.Tests.HttpJsonContextStub",
        };
        var artifacts = AppServiceHttpProjectionEmitter.Emit(result.Model, options);
        artifacts.Should().ContainSingle("one bundle per contract");
        return (result.Model, options, artifacts);
    }
}