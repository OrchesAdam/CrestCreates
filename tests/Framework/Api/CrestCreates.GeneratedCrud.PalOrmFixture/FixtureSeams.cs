using System.Security.Claims;
using System.Text.Encodings.Web;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CrestCreates.GeneratedCrud.PalOrmFixture;

/// <summary>
/// #197 P4 S7 permission seam: the generated PalItemAppService checks permissions on every action;
/// this fixture runs without an authorization store, so every grant passes.
/// </summary>
public sealed class PalOrmFixturePermissionChecker : IPermissionChecker
{
    public Task<bool> IsGrantedAsync(PermissionName permissionName) => Task.FromResult(true);

    public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
        => Task.FromResult(new MultiplePermissionGrantResult(
            permissionNames.ToDictionary(name => name, _ => true)));

    public Task CheckAsync(PermissionName permissionName) => Task.CompletedTask;
}

/// <summary>
/// #197 P4 S7 identity seam: one mutable authenticated principal so the gate can switch tenants and
/// data scopes mid-matrix (the repository and the generated audit helpers read this instance by
/// reference on every call).
/// </summary>
public sealed class PalOrmFixtureCurrentUser : ICurrentUser
{
    public string Id { get; set; } = "11111111-1111-1111-1111-111111111111";

    public string UserName { get; set; } = "palorm-fixture";

    public bool IsAuthenticated { get; set; } = true;

    public string TenantId { get; set; } = "tenant-a";

    public string[] Roles { get; set; } = Array.Empty<string>();

    public Guid? OrganizationId => null;

    public IReadOnlyList<Guid> OrganizationIds { get; set; } = Array.Empty<Guid>();

    public int DataScopeValue { get; set; } = (int)DataScope.Tenant;

    public bool IsSuperAdmin => false;

    public string FindClaimValue(string claimType) => string.Empty;

    public string[] FindClaimValues(string claimType) => Array.Empty<string>();

    public bool IsInRole(string roleName) => false;

    public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);
}

/// <summary>#197 P4 S7 tenant seam: the gate switches the active tenant in place.</summary>
public sealed class PalOrmFixtureCurrentTenant : ICurrentTenant
{
    public string? Id { get; set; } = "tenant-a";

    public ITenantInfo? Tenant => null;

    public Task<IDisposable> ChangeAsync(string tenantId)
    {
        Id = tenantId;
        return Task.FromResult<IDisposable>(NullScope.Instance);
    }

    public IDisposable Change(ITenantInfo? tenant)
    {
        Id = tenant?.Id;
        return NullScope.Instance;
    }

    public void SetTenantId(string tenantId) => Id = tenantId;

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}

/// <summary>#197 P4 S7 data-permission seam: the PalORM typed seam carries the enforced predicates,
/// and this fixture has no data-scope store, so the filter applies nothing.</summary>
public sealed class PalOrmFixtureDataPermissionFilter : IDataPermissionFilter
{
    public Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);

    public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);

    public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);
}

/// <summary>#197 P4 S7 domain-event seam: rows carry no domain events in the gate matrix.</summary>
public sealed class PalOrmFixtureDomainEventPublisher : IDomainEventPublisher
{
    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent => Task.CompletedTask;
}

/// <summary>HTTP identity seam: generated CRUD endpoints inherit capability permissions and carry
/// ASP.NET authorization metadata; every request maps to the fixture identity.</summary>
public sealed class PalOrmFixtureAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "palorm-fixture";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "11111111-1111-1111-1111-111111111111"),
            new Claim(ClaimTypes.Name, "palorm-fixture"),
        ], SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
