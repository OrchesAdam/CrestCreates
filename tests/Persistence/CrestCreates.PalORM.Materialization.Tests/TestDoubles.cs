using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.PalORM.Materialization.Tests;

public sealed record AssetProbeEvent(string Description, DateTime OccurredOn) : IDomainEvent;

/// <summary>记录型域事件发布器：区分「提交前不发布」与「提交后通知」。</summary>
public sealed class RecordingDomainEventPublisher : IDomainEventPublisher
{
    private readonly List<IDomainEvent> _events = new();

    public IReadOnlyList<IDomainEvent> Events
    {
        get
        {
            lock (_events)
            {
                return _events.ToList();
            }
        }
    }

    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        lock (_events)
        {
            _events.Add(domainEvent);
        }

        return Task.CompletedTask;
    }

    public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent
        => PublishAsync((IDomainEvent)domainEvent!, cancellationToken);
}

public sealed class MutableCurrentTenant : ICurrentTenant
{
    public string? Id { get; set; }

    public ITenantInfo? Tenant => null;

    public Task<IDisposable> ChangeAsync(string tenantId)
    {
        Id = tenantId;
        return Task.FromResult<IDisposable>(NoopScope.Instance);
    }

    public IDisposable Change(ITenantInfo? tenant)
    {
        Id = tenant?.Id;
        return NoopScope.Instance;
    }

    public void SetTenantId(string tenantId) => Id = tenantId;

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}

public sealed class MutableCurrentUser : ICurrentUser
{
    public string Id { get; set; } = string.Empty;

    public string UserName { get; set; } = string.Empty;

    public bool IsAuthenticated { get; set; }

    public string TenantId { get; set; } = string.Empty;

    public string[] Roles { get; set; } = Array.Empty<string>();

    public Guid? OrganizationId { get; set; }

    public IReadOnlyList<Guid> OrganizationIds { get; set; } = Array.Empty<Guid>();

    public int DataScopeValue { get; set; }

    public bool IsSuperAdmin => false;

    public string FindClaimValue(string claimType) => string.Empty;

    public string[] FindClaimValues(string claimType) => Array.Empty<string>();

    public bool IsInRole(string roleName) => false;

    public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);

    public void SetTenantMember(Guid id)
    {
        Id = id.ToString();
        UserName = "tenant-member";
        IsAuthenticated = true;
        DataScopeValue = (int)DataScope.Tenant;
    }

    public void SetSelfScoped(Guid id)
    {
        Id = id.ToString();
        UserName = "self-scoped";
        IsAuthenticated = true;
        DataScopeValue = (int)DataScope.Self;
    }

    public void SetOrganizationScoped(Guid id, Guid organizationId)
    {
        Id = id.ToString();
        UserName = "org-scoped";
        IsAuthenticated = true;
        OrganizationId = organizationId;
        DataScopeValue = (int)DataScope.Organization;
    }
}
