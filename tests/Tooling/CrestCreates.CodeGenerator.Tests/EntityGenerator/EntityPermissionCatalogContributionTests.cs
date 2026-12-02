using Xunit;
using CrestCreates.CodeGenerator.EntityGenerator;
using CrestCreates.CodeGenerator.Tests.TestHelpers;

namespace CrestCreates.CodeGenerator.Tests.EntityGenerator
{
    /// <summary>
    /// §6: the source generator contributes the entity permission definitions of an assembly as one
    /// aggregated catalog provider, emitted only when the compilation wires the authorization
    /// abstractions. Permission values use the same '{Entity}.{Action}' convention as the CRUD wire
    /// matrix, so the generated catalog names and the declared endpoint permissions never diverge.
    /// </summary>
    public class EntityPermissionCatalogContributionTests
    {
        private const string EntitySource = @"
using System;
using CrestCreates.Domain.Shared.Attributes;

namespace Billing.Domain.Entities
{
    [Entity(GenerateRepository = false)]
    public class Invoice
    {
        public Guid Id { get; set; }
        public string Number { get; set; } = string.Empty;
    }
}
";

        [Fact]
        public void Entity_permissions_use_the_entity_action_convention()
        {
            var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(EntitySource);

            var permissions = result.GetSourceByFileName("InvoicePermissions.g.cs");
            Assert.NotNull(permissions);
            Assert.Contains("private const string CreateValue = \"Invoice.Create\";", permissions!.SourceText);
            Assert.DoesNotContain("Billing.Domain.Invoice.Create", permissions.SourceText);
        }

        [Fact]
        public void No_catalog_provider_is_emitted_without_the_authorization_abstractions()
        {
            var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(EntitySource);

            Assert.False(result.ContainsFile("EntityPermissionDefinitionProvider.g.cs"));
        }

        [Fact]
        public void One_aggregated_provider_is_emitted_when_authorization_abstractions_is_referenced()
        {
            var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
                EntitySource,
                additionalReferences: new[] { "CrestCreates.Authorization.Abstractions" });

            var provider = result.GetSourceByFileName("EntityPermissionDefinitionProvider.g.cs");
            Assert.NotNull(provider);
            Assert.Contains("namespace TestCompilation.GeneratedPermissions", provider!.SourceText);
            Assert.Contains(
                "public sealed class EntityPermissionDefinitionProvider",
                provider.SourceText);
            Assert.Contains(
                "global::CrestCreates.Authorization.Abstractions.IPermissionDefinitionProvider",
                provider.SourceText);
            Assert.Contains(
                "context.GetGroupOrNull(\"Invoice\") ?? context.AddGroup(\"Invoice\", \"Invoice\")",
                provider.SourceText);
            Assert.Contains("group_0.AddPermission(\"Invoice.Create\", \"Invoice.Create\");", provider.SourceText);
            Assert.Contains("group_0.AddPermission(\"Invoice.Delete\", \"Invoice.Delete\");", provider.SourceText);
            Assert.DoesNotContain("Billing.Domain.Invoice.Create", provider.SourceText);
        }

        [Fact]
        public void Custom_permissions_keep_their_qualified_names_in_the_provider()
        {
            const string source = @"
using System;
using CrestCreates.Domain.Shared.Attributes;

namespace Billing.Domain.Entities
{
    [Entity(GenerateRepository = false, CustomPermissions = new[] { ""Billing.Invoice.Read"", ""Archive"" })]
    public class Invoice
    {
        public Guid Id { get; set; }
    }
}
";

            var result = SourceGeneratorTestHelper.RunGenerator<EntitySourceGenerator>(
                source,
                additionalReferences: new[] { "CrestCreates.Authorization.Abstractions" });

            var provider = result.GetSourceByFileName("EntityPermissionDefinitionProvider.g.cs");
            Assert.NotNull(provider);
            // Bare custom actions follow the '{Entity}.{Action}' convention; dotted names stay as declared.
            Assert.Contains("group_0.AddPermission(\"Invoice.Archive\", \"Invoice.Archive\");", provider!.SourceText);
            Assert.Contains("group_0.AddPermission(\"Billing.Invoice.Read\", \"Billing.Invoice.Read\");",
                provider.SourceText);
        }
    }
}
