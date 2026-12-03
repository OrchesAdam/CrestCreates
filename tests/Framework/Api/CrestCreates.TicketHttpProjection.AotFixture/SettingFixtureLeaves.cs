using System.Linq.Expressions;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.DTOs;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.TicketHttpProjection.AotFixture;

/// <summary>
/// The Setting persistence leaf. The formal resolver only reads scope lists, so this read-only
/// store executes that shape and rejects every other query shape instead of compiling expressions.
/// </summary>
public sealed class MemorySettingRepository : ISettingRepository
{
    private readonly List<SettingValue> _rows = new();
    private readonly object _sync = new();

    public Task<SettingValue?> FindAsync(
        string name,
        SettingScope scope,
        string providerKey,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.FirstOrDefault(row =>
                string.Equals(row.Name, name, StringComparison.Ordinal)
                && row.Scope == scope
                && string.Equals(row.ProviderKey, providerKey, StringComparison.Ordinal)
                && string.Equals(row.TenantId, tenantId, StringComparison.Ordinal)));
        }
    }

    public Task<List<SettingValue>> GetListByScopeAsync(
        SettingScope scope,
        string? providerKey = null,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.Where(row =>
                row.Scope == scope
                && string.Equals(row.ProviderKey, providerKey, StringComparison.Ordinal)
                && string.Equals(row.TenantId, tenantId, StringComparison.Ordinal)).ToList());
        }
    }

    public IQueryable<SettingValue> GetQueryable()
        => throw Unsupported();

    public Task<List<SettingValue>> GetListAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.ToList());
        }
    }

    public Task<List<SettingValue>> GetListAsync(Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<List<SettingValue>> GetListAsync(Expression<Func<SettingValue, bool>> predicate, Expression<Func<SettingValue, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<SettingValue?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.FirstOrDefault(row => row.Id == id));
        }
    }

    public Task<SettingValue?> GetAsync(Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<SettingValue> InsertAsync(SettingValue entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<IEnumerable<SettingValue>> InsertRangeAsync(IEnumerable<SettingValue> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<SettingValue> UpdateAsync(SettingValue entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<IEnumerable<SettingValue>> UpdateRangeAsync(IEnumerable<SettingValue> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(SettingValue entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(Guid id, string expectedStamp, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteRangeAsync(IEnumerable<SettingValue> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteRangeAsync(Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<SettingValue>> GetPagedAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<SettingValue>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<SettingValue>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<SettingValue, bool>> predicate, Expression<Func<SettingValue, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<SettingValue>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<SettingValue, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<long> GetCountAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult((long)_rows.Count);
        }
    }

    public Task<long> GetCountAsync(Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<bool> AnyAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.Count > 0);
        }
    }

    public Task<bool> AnyAsync(Expression<Func<SettingValue, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return Task.FromResult(_rows.Any(row => row.Id == id));
        }
    }

    private static NotSupportedException Unsupported()
        => new("The native Ticket fixture executes only the setting read shapes the formal resolver uses.");
}

/// <summary>
/// Identity persistence leaf required by the formal SettingAppService registration. The Ticket
/// matrix never exercises the setting write surface, so every shape rejects instead of pretending
/// to store users; the registration stays intact for build-time validation.
/// </summary>
public sealed class FixtureUserRepository : IUserRepository
{
    public Task<User?> FindIdentityRecordAsync(Guid id, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User?> FindByUserNameAsync(string userName, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User?> FindByUserNameAsync(string userName, string tenantId, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<List<User>> GetByOrganizationIdAsync(Guid organizationId, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<List<User>> GetListByTenantIdAsync(string tenantId, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<int> GetCountByTenantIdAsync(string tenantId, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public IQueryable<User> GetQueryable()
        => throw Unsupported();

    public Task<List<User>> GetListAsync(CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<List<User>> GetListAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<List<User>> GetListAsync(Expression<Func<User, bool>> predicate, Expression<Func<User, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User?> GetAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User> InsertAsync(User entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<IEnumerable<User>> InsertRangeAsync(IEnumerable<User> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<User> UpdateAsync(User entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<IEnumerable<User>> UpdateRangeAsync(IEnumerable<User> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(User entity, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteAsync(Guid id, string expectedStamp, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteRangeAsync(IEnumerable<User> entities, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task DeleteRangeAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<User>> GetPagedAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<User>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<User>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<User, bool>> predicate, Expression<Func<User, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<PagedResult<User>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<User, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<long> GetCountAsync(CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<long> GetCountAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<bool> AnyAsync(CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<bool> AnyAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        => throw Unsupported();

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
        => throw Unsupported();

    private static NotSupportedException Unsupported()
        => new("The native Ticket fixture has no identity store; the setting write surface is outside the matrix.");
}

/// <summary>
/// Value-protection seam: fixture rows are plaintext and the matrix contains no encrypted setting,
/// so protection is the identity. The formal default lives in CrestCreates.Infrastructure, which
/// this fixture deliberately does not reference.
/// </summary>
public sealed class FixtureSettingEncryptionService : ISettingEncryptionService
{
    public string Protect(string value) => value;

    public string? Unprotect(string? protectedValue) => protectedValue;

    public string Mask(string? value) => value ?? string.Empty;
}

/// <summary>
/// Tenant-context seam: the Ticket contract declares a Tenant context requirement, so the fixture
/// binds one stable resolved tenant. Tenant switching still fails closed; the fixture has no tenant
/// store and never routes to another tenant.
/// </summary>
public sealed class FixtureCurrentTenant : ICurrentTenant
{
    public const string TenantIdValue = "11111111-1111-1111-1111-111111111111";

    private static readonly FixtureTenantInfo FixedTenant = new();

    public ITenantInfo? Tenant => FixedTenant;

    public string? Id => TenantIdValue;

    public Task<IDisposable> ChangeAsync(string tenantId)
        => throw new NotSupportedException("The native Ticket fixture binds exactly one tenant.");

    public IDisposable Change(ITenantInfo? tenant)
        => throw new NotSupportedException("The native Ticket fixture binds exactly one tenant.");

    public void SetTenantId(string tenantId)
        => throw new NotSupportedException("The native Ticket fixture binds exactly one tenant.");

    private sealed class FixtureTenantInfo : ITenantInfo
    {
        public string Id => TenantIdValue;
        public string Name => "ticket-native-fixture";
        public string? ConnectionString => null;
    }
}