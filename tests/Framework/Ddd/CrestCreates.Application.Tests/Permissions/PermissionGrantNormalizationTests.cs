using System;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

/// <summary>
/// Identity canonicalization now lives in the typed identities themselves: every identity
/// stores one canonical spelling and comparison is ordinal on that spelling. There is no
/// evaluation-time candidate set any more.
/// </summary>
public class PermissionGrantNormalizationTests
{
    private const string CanonicalTenantId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string VariantTenantId = "  AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA  ";
    private const string CanonicalUserId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    private const string VariantUserId = " BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB ";

    [Fact]
    public void TenantId_CollapsesGuidCasingAndWhitespace()
    {
        new TenantId(VariantTenantId).Value.Should().Be(CanonicalTenantId);
        TenantId.From(null).Should().BeNull();
        TenantId.From("   ").Should().BeNull();
        new TenantId(" host-name ").Value.Should().Be("host-name");
        new TenantId("tenant-a").Should().NotBe(new TenantId("TENANT-A"));
    }

    [Fact]
    public void SubjectId_CollapsesGuidCasingAndWhitespace()
    {
        new SubjectId(VariantUserId).Value.Should().Be(CanonicalUserId);
        new SubjectId(" Librarian ").Value.Should().Be("Librarian");
        new SubjectId("librarian").Should().NotBe(new SubjectId("Librarian"));
    }

    [Fact]
    public void RoleId_IsStrictGuidIdentity()
    {
        var lower = RoleId.Parse(CanonicalUserId);
        var upper = RoleId.Parse(VariantUserId.Trim().ToUpperInvariant());

        lower.Should().Be(upper);
        lower.ToString().Should().Be(CanonicalUserId);
        ((Action)(() => RoleId.Parse("Librarian"))).Should().Throw<ArgumentException>();
        ((Action)(() => RoleId.Parse(Guid.Empty.ToString()))).Should().Throw<ArgumentException>();
        RoleId.TryParse(" ", out _).Should().BeFalse();
    }

    [Fact]
    public void ProviderRoleKey_PreservesRoleNameSpellingAndRejectsMalformedProviders()
    {
        var key = new ProviderRoleKey("CustomerApiKey", " CustomerPortal.ApiKey ");
        key.ToString().Should().Be("CustomerApiKey:CustomerPortal.ApiKey");
        ProviderRoleKey.Parse("CustomerApiKey:CustomerPortal.ApiKey").Should().Be(key);

        var roleWithColon = ProviderRoleKey.Parse("CustomerApiKey:Portal:Role");
        roleWithColon.Provider.Should().Be("CustomerApiKey");
        roleWithColon.RoleName.Should().Be("Portal:Role");

        ((Action)(() => new ProviderRoleKey("Customer:ApiKey", "Role"))).Should().Throw<ArgumentException>();
        ((Action)(() => ProviderRoleKey.Parse("CustomerApiKey"))).Should().Throw<ArgumentException>();
        new ProviderRoleKey("CustomerApiKey", "Role")
            .Should().NotBe(new ProviderRoleKey("CustomerApiKey", "role"));
    }

    [Fact]
    public void SubjectRef_UsesSingleCanonicalKeyPerKind()
    {
        var roleFromVariant = SubjectRef.Parse(PermissionGrantProviderType.Role, VariantUserId.Trim().ToUpperInvariant());
        roleFromVariant.CanonicalKey.Should().Be(CanonicalUserId);
        roleFromVariant.Should().Be(SubjectRef.ForRole(RoleId.Parse(CanonicalUserId)));

        var userFromVariant = SubjectRef.ForUser(VariantUserId);
        userFromVariant.CanonicalKey.Should().Be(CanonicalUserId);
        userFromVariant.Should().Be(SubjectRef.ForUser(CanonicalUserId));

        var providerRole = SubjectRef.ForProviderRole(new ProviderRoleKey("CustomerApiKey", "CustomerPortal.ApiKey"));
        providerRole.CanonicalKey.Should().Be("CustomerApiKey:CustomerPortal.ApiKey");
        default(SubjectRef).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void PermissionGrant_CanonicalizesIdentityAtConstruction()
    {
        var grant = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName(" Books.View "),
            SubjectRef.Parse(PermissionGrantProviderType.Role, VariantUserId.Trim().ToUpperInvariant()),
            PermissionGrantScope.Tenant,
            new TenantId(VariantTenantId));

        grant.PermissionName.Should().Be("Books.View");
        grant.ProviderType.Should().Be(PermissionGrantProviderType.Role);
        grant.ProviderKey.Should().Be(CanonicalUserId);
        grant.TenantId.Should().Be(CanonicalTenantId);
    }

    [Fact]
    public void SubjectRefFactories_RejectEmptyPayloads()
    {
        default(SubjectRef).IsEmpty.Should().BeTrue();
        default(ProviderRoleKey).IsEmpty.Should().BeTrue();

        ((Action)(() => SubjectRef.ForUser(default(SubjectId)))).Should().Throw<ArgumentException>();
        ((Action)(() => SubjectRef.ForUser("   "))).Should().Throw<ArgumentException>();
        ((Action)(() => SubjectRef.ForRole(default(RoleId)))).Should().Throw<ArgumentException>();
        ((Action)(() => SubjectRef.ForProviderRole(default(ProviderRoleKey)))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PermissionGrant_RejectsTenantScopeWithoutTenantAndUndefinedScopes()
    {
        var permission = new PermissionName("Books.View");
        var subject = SubjectRef.ForRole(RoleId.Parse(CanonicalUserId));

        ((Action)(() => new PermissionGrant(
                Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, null)))
            .Should().Throw<ArgumentException>();
        ((Action)(() => new PermissionGrant(
                Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, default(TenantId))))
            .Should().Throw<ArgumentException>();
        ((Action)(() => new PermissionGrant(
                Guid.NewGuid(), permission, subject, (PermissionGrantScope)42, new TenantId(CanonicalTenantId))))
            .Should().Throw<ArgumentOutOfRangeException>();

        var global = new PermissionGrant(
            Guid.NewGuid(), permission, subject, PermissionGrantScope.Global, new TenantId(CanonicalTenantId));
        global.TenantId.Should().BeNull("global grants never carry a tenant column value");
    }

    [Fact]
    public void ResourceId_OnlyAcceptsCanonicalValues()
    {
        ResourceId.FromCanonical("res-1").RequireValue().Should().Be("res-1");
        ResourceId.FromCanonical("res-1").Should().Be(ResourceId.FromCanonical("res-1"));

        ((Action)(() => ResourceId.FromCanonical(" res-1 "))).Should().Throw<ArgumentException>();
        ((Action)(() => ResourceId.FromCanonical("  "))).Should().Throw<ArgumentException>();
        default(ResourceId).IsEmpty.Should().BeTrue();
    }
}
