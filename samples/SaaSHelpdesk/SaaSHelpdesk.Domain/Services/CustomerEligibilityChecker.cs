using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Repositories;
using CrestCreates.MultiTenancy.Abstract;
using SaaSHelpdesk.Domain.Entities;

namespace SaaSHelpdesk.Domain.Services;

/// <summary>
/// Shared customer eligibility invariant for every ticket creation entry (staff HTTP projection
/// and customer portal): the customer must exist, be active, and belong to the current tenant
/// context. Host context (no tenant id) carries no tenant constraint; tenant entries must supply
/// a tenant context themselves.
/// </summary>
public sealed class CustomerEligibilityChecker
{
    private readonly ICrestRepositoryBase<Customer, Guid> _customerRepository;
    private readonly ICurrentTenant _currentTenant;

    public CustomerEligibilityChecker(
        ICrestRepositoryBase<Customer, Guid> customerRepository,
        ICurrentTenant currentTenant)
    {
        _customerRepository = customerRepository;
        _currentTenant = currentTenant;
    }

    public async Task EnsureEligibleAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        var customer = customerId == Guid.Empty
            ? null
            : await _customerRepository.GetAsync(customerId, cancellationToken);
        if (customer is null || !customer.IsActive)
        {
            throw new UnauthorizedAccessException("当前客户不属于有效租户上下文");
        }

        if (!string.IsNullOrWhiteSpace(_currentTenant.Id))
        {
            if (!Guid.TryParse(_currentTenant.Id, out var tenantId) || customer.TenantId != tenantId)
            {
                throw new UnauthorizedAccessException("当前客户不属于有效租户上下文");
            }
        }
    }
}