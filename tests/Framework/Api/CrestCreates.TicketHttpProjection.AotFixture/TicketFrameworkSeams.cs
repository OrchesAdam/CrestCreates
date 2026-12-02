using System.Security.Claims;
using System.Text.Encodings.Web;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.DataFilter;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CrestCreates.TicketHttpProjection.AotFixture;

/// <summary>
/// Permission seam: the native fixture has no authorization store, so the default is grant-all. A
/// scenario can add a permission to <see cref="Denied"/> to prove the endpoint authorization path
/// rejects it before business code.
/// </summary>
public sealed class FixturePermissionChecker : IPermissionChecker
{
    public HashSet<string> Denied { get; } = new(StringComparer.Ordinal);

    public Task<bool> IsGrantedAsync(PermissionName permissionName)
        => Task.FromResult(!Denied.Contains(permissionName.RequireValue()));

    public Task<bool> IsGrantedAsync(ClaimsPrincipal principal, PermissionName permissionName)
        => Task.FromResult(!Denied.Contains(permissionName.RequireValue()));

    public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
        => Task.FromResult(Result(permissionNames));

    public Task<MultiplePermissionGrantResult> IsGrantedAsync(ClaimsPrincipal principal, IReadOnlyCollection<PermissionName> permissionNames)
        => Task.FromResult(Result(permissionNames));

    public Task CheckAsync(PermissionName permissionName)
        => Denied.Contains(permissionName.RequireValue())
            ? throw new CrestPermissionException(permissionName.RequireValue())
            : Task.CompletedTask;

    private MultiplePermissionGrantResult Result(IReadOnlyCollection<PermissionName> permissionNames)
        => new(permissionNames.ToDictionary(
            name => name,
            name => !Denied.Contains(name.RequireValue())));
}

/// <summary>One stable authenticated identity; Ticket is not tenant-scoped.</summary>
public sealed class FixtureCurrentUser : ICurrentUser
{
    public string Id { get; } = "22222222-2222-2222-2222-222222222222";
    public string UserName { get; } = "ticket-native-fixture";
    public bool IsAuthenticated => true;
    public string TenantId { get; } = string.Empty;
    public string[] Roles { get; } = Array.Empty<string>();
    public Guid? OrganizationId => null;
    public IReadOnlyList<Guid> OrganizationIds { get; } = Array.Empty<Guid>();
    public int DataScopeValue => 0;
    public bool IsSuperAdmin => false;
    public string FindClaimValue(string claimType) => string.Empty;
    public string[] FindClaimValues(string claimType) => Array.Empty<string>();
    public bool IsInRole(string roleName) => false;
    public bool IsInOrganization(Guid orgId) => false;
}

/// <summary>
/// HTTP identity seam: generated endpoints that inherit capability permissions carry ASP.NET
/// authorization metadata, so the host must run the authentication/authorization middleware a real
/// host runs. The fixture has no credential store, so every request is authenticated as the same
/// identity <see cref="FixtureCurrentUser"/> reports.
/// </summary>
public sealed class TicketFixtureAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ticket-fixture";
    public const string UserId = "22222222-2222-2222-2222-222222222222";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, UserId),
            new Claim(ClaimTypes.Name, "ticket-native-fixture"),
        ], SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

/// <summary>Identity data-permission filter: the fixture has no data-scope store.</summary>
public sealed class IdentityDataPermissionFilter : IDataPermissionFilter
{
    public Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);

    public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);

    public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        => Task.FromResult(query);
}
