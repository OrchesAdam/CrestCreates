using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed class HelpdeskPermissionSeeder : IDataSeeder
{
    private readonly HelpdeskPermissionDirectory _directory;
    private readonly IPermissionGrantRepository _grantRepository;
    private readonly IConfiguration _configuration;

    public HelpdeskPermissionSeeder(
        HelpdeskPermissionDirectory directory,
        IPermissionGrantRepository grantRepository,
        IConfiguration configuration)
    {
        _directory = directory;
        _grantRepository = grantRepository;
        _configuration = configuration;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var directoryContext = _directory.Context;
        var tenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var roleName = _configuration["SeedIdentity:RoleName"] ?? "Administrators";
        var tenant = await directoryContext.Tenants.SingleOrDefaultAsync(
            entry => entry.Name == tenantName, cancellationToken);
        if (tenant is null)
        {
            throw new InvalidOperationException("Helpdesk permission seeding requires the seeded host tenant.");
        }

        var role = await directoryContext.Roles.SingleOrDefaultAsync(
            entry => entry.Name == roleName && entry.TenantId == tenant.Id.ToString(), cancellationToken);
        if (role is null)
        {
            throw new InvalidOperationException("Helpdesk permission seeding requires the seeded administrator role.");
        }

        await HelpdeskPermissionDefaults.EnsureAsync(
            directoryContext,
            HelpdeskPermissionDefaults.HostStateKey,
            async token =>
            {
                await HelpdeskPermissionDefaults.ReconcileAdministratorGrantsAsync(
                    directoryContext, _grantRepository,
                    new RoleId(role.Id), new TenantId(tenant.Id.ToString()), token);
                await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                    directoryContext, _grantRepository, tenant.Id, token);
            },
            cancellationToken);
    }
}

public sealed class HelpdeskInstallationStateSeeder : IDataSeeder
{
    private readonly HelpdeskDbContext _dbContext;

    public HelpdeskInstallationStateSeeder(HelpdeskDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await HelpdeskPermissionDefaults.EnsureAsync(
            _dbContext,
            HelpdeskPermissionDefaults.InstallationMarkerKey,
            async token =>
            {
                var existingInstallation = await _dbContext.Users.AnyAsync(token);
                _dbContext.SettingValues.Add(new SettingValue(
                    Guid.NewGuid(), HelpdeskPermissionDefaults.InstallationStateKey, SettingScope.Global,
                    string.Empty, existingInstallation ? HelpdeskPermissionDefaults.ExistingInstallationState : "Fresh", false));
            },
            cancellationToken);
    }
}

/// <summary>
/// Provision issues every default once and records a durable per-grant provenance fact;
/// upgrade reconciles against those facts. A provenance record means the seeder already
/// decided this default: an absent grant row behind an issued record is operator revocation
/// and is never restored. Pre-provenance installations are recognised by surviving grant
/// rows; a missing default beside surviving rows is treated as operator revocation, while a
/// database with no rows at all has never been provisioned and receives the full default set.
/// Provisioning only ever writes the host permission directory; tenant databases hold no
/// authorization facts.
/// </summary>
public static class HelpdeskPermissionDefaults
{
    public const string HostStateKey = "Helpdesk.PermissionDefaults.Host.V2";
    public const string PortalStateKeyPrefix = "Helpdesk.PermissionDefaults.Portal.V2";
    public const string InstallationStateKey = "Helpdesk.Installation.State";
    public const string InstallationMarkerKey = "Helpdesk.Installation.State.Recorded.V1";
    public const string ExistingInstallationState = "Existing";
    public const string GrantProvenancePrefix = "Helpdesk.PermissionDefaults.Grant|";
    public const string IssuedProvenanceValue = "1";
    public const string OperatorRemovedProvenanceValue = "0";

    public static string BuildPortalStateKey(Guid tenantId) => $"{PortalStateKeyPrefix}|{tenantId:D}";

    public static async Task<bool> EnsureAsync(
        HelpdeskDbContext dbContext,
        string stateKey,
        Func<CancellationToken, Task> seed,
        CancellationToken cancellationToken)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({stateKey}))", cancellationToken);
        if (await dbContext.SettingValues.AnyAsync(
                setting => setting.Name == stateKey && setting.Scope == SettingScope.Global,
                cancellationToken))
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return false;
        }

        await seed(cancellationToken);
        dbContext.SettingValues.Add(new SettingValue(
            Guid.NewGuid(), stateKey, SettingScope.Global, string.Empty, "1", false));
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        return true;
    }

    public static string BuildGrantProvenanceName(
        SubjectRef subject,
        PermissionGrantScope scope,
        TenantId? tenantId,
        PermissionName permissionName)
        => $"{GrantProvenancePrefix}{subject.Kind}|{subject.CanonicalKey}|{scope}|{tenantId?.Value}|{permissionName}";

    public static async Task<bool> EnsurePortalGrantsAsync(
        HelpdeskDbContext dbContext,
        IPermissionGrantRepository grantRepository,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        return await EnsureAsync(
            dbContext,
            BuildPortalStateKey(tenantId),
            token => ReconcilePortalGrantsAsync(
                dbContext, grantRepository, new TenantId(tenantId.ToString()), token),
            cancellationToken);
    }

    public static async Task ReconcileAdministratorGrantsAsync(
        HelpdeskDbContext dbContext,
        IPermissionGrantRepository grantRepository,
        RoleId roleId,
        TenantId tenantId,
        CancellationToken cancellationToken)
    {
        var subject = SubjectRef.ForRole(roleId);
        var tenantKey = tenantId.RequireValue();
        var existingRows = (await grantRepository.GetListBySubjectAsync(subject, cancellationToken))
            .Where(grant => grant.Scope == PermissionGrantScope.Tenant &&
                            string.Equals(grant.TenantId, tenantKey, StringComparison.Ordinal))
            .ToList();
        var previouslyProvisioned = existingRows.Count > 0 || await dbContext.SettingValues.AnyAsync(
            setting => setting.Name == InstallationStateKey && setting.Scope == SettingScope.Global &&
                       setting.Value == ExistingInstallationState, cancellationToken);

        foreach (var permissionName in HelpdeskPermissions.AdministratorPermissions)
        {
            var permission = new PermissionName(permissionName);
            var provenanceName = BuildGrantProvenanceName(
                subject, PermissionGrantScope.Tenant, tenantId, permission);
            if (await HasProvenanceRecordAsync(dbContext, provenanceName, cancellationToken))
            {
                continue;
            }

            if (existingRows.Any(grant =>
                    string.Equals(grant.PermissionName, permission.RequireValue(), StringComparison.Ordinal)))
            {
                AddProvenanceRecord(dbContext, provenanceName, IssuedProvenanceValue);
                continue;
            }

            if (previouslyProvisioned)
            {
                AddProvenanceRecord(dbContext, provenanceName, OperatorRemovedProvenanceValue);
                continue;
            }

            await grantRepository.InsertAsync(new PermissionGrant(
                Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, tenantId), cancellationToken);
            AddProvenanceRecord(dbContext, provenanceName, IssuedProvenanceValue);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task ReconcilePortalGrantsAsync(
        HelpdeskDbContext dbContext,
        IPermissionGrantRepository grantRepository,
        TenantId tenantId,
        CancellationToken cancellationToken)
    {
        var tenantKey = tenantId.RequireValue();
        var subject = SubjectRef.ForProviderRole(
            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName));
        var subjectRows = await grantRepository.GetListBySubjectAsync(subject, cancellationToken);
        var legacyGlobalRows = subjectRows
            .Where(grant => grant.Scope == PermissionGrantScope.Global)
            .ToList();
        var tenantRows = subjectRows
            .Where(grant => grant.Scope == PermissionGrantScope.Tenant &&
                            string.Equals(grant.TenantId, tenantKey, StringComparison.Ordinal))
            .ToList();
        var previouslyProvisioned = legacyGlobalRows.Count > 0 || tenantRows.Count > 0;
        var legacyPermissionNames = legacyGlobalRows
            .Select(grant => grant.PermissionName)
            .ToHashSet(StringComparer.Ordinal);

        // Legacy global portal rows are invalid under tenant-scoped provisioning. Remove every one,
        // including when its tenant replacement or provenance record already exists.
        if (legacyGlobalRows.Count > 0)
        {
            await grantRepository.DeleteRangeAsync(legacyGlobalRows, cancellationToken);
        }

        foreach (var permissionName in new[]
                 {
                     HelpdeskPermissions.CustomerPortal.Create,
                     HelpdeskPermissions.CustomerPortal.Search,
                 })
        {
            var permission = new PermissionName(permissionName);
            var provenanceName = BuildGrantProvenanceName(
                subject, PermissionGrantScope.Tenant, tenantId, permission);
            if (await HasProvenanceRecordAsync(dbContext, provenanceName, cancellationToken))
            {
                continue;
            }

            if (tenantRows.Any(grant =>
                    string.Equals(grant.PermissionName, permission.RequireValue(), StringComparison.Ordinal)))
            {
                AddProvenanceRecord(dbContext, provenanceName, IssuedProvenanceValue);
                continue;
            }

            if (legacyPermissionNames.Contains(permissionName))
            {
                await grantRepository.InsertAsync(new PermissionGrant(
                    Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, tenantId), cancellationToken);
                AddProvenanceRecord(dbContext, provenanceName, IssuedProvenanceValue);
                continue;
            }

            if (previouslyProvisioned)
            {
                AddProvenanceRecord(dbContext, provenanceName, OperatorRemovedProvenanceValue);
                continue;
            }

            await grantRepository.InsertAsync(new PermissionGrant(
                Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, tenantId), cancellationToken);
            AddProvenanceRecord(dbContext, provenanceName, IssuedProvenanceValue);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static Task<bool> HasProvenanceRecordAsync(
        HelpdeskDbContext dbContext,
        string provenanceName,
        CancellationToken cancellationToken)
        => dbContext.SettingValues.AnyAsync(
            setting => setting.Name == provenanceName && setting.Scope == SettingScope.Global,
            cancellationToken);

    private static void AddProvenanceRecord(HelpdeskDbContext dbContext, string provenanceName, string value)
        => dbContext.SettingValues.Add(new SettingValue(
            Guid.NewGuid(), provenanceName, SettingScope.Global, string.Empty, value, false));
}
