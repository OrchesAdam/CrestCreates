using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Authorization;

public static class ErpResourceTypes
{
    public const string Customer = "Customer";
    public const string SalesOrder = "SalesOrder";
}

/// <summary>
/// P1.4 declarations: Customer instances are ACL-governed (user allow/deny, deny wins over role
/// allows); SalesOrder submit is governed by a code policy over the resource snapshot.
/// </summary>
public sealed class ErpResourceAuthorizationDefinitionProvider : IResourceAuthorizationDefinitionProvider
{
    public void Define(IResourceAuthorizationDefinitionContext context)
    {
        context.AddResource(new ResourceTypeRef(ErpResourceTypes.Customer), ResourceDataScopeMode.Acl);

        context.AddResource(new ResourceTypeRef(ErpResourceTypes.SalesOrder), ResourceDataScopeMode.Policy)
            .WithAttributeProvider<SalesOrderCreditAttributeProvider>()
            .WithPolicy<SalesOrderCreditPolicy>(new PermissionName(ErpPermissions.SalesOrders.Submit));
    }
}

public sealed record SalesOrderCreditSnapshot(decimal TotalAmount, decimal? CreditLimit, Guid CustomerId);

/// <summary>
/// Supplies the credit facts the submit policy needs: the order total and the owning customer's
/// credit limit. Missing order or unparseable tenant means "no snapshot", which the policy denies.
/// </summary>
public sealed class SalesOrderCreditAttributeProvider(
    ISalesOrderRepository orders,
    ICrestRepositoryBase<Customer, Guid> customers,
    ICurrentTenant currentTenant) : IResourceAttributeProvider
{
    public async Task<object?> FindSnapshotAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(resource.Id.Value, out var orderId) ||
            !Guid.TryParse(currentTenant.Id, out var tenantId))
        {
            return null;
        }

        var order = await orders.GetWithLinesAsync(tenantId, orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var customer = await customers.GetAsync(order.CustomerId, cancellationToken);
        return new SalesOrderCreditSnapshot(order.TotalAmount, customer?.CreditLimit, order.CustomerId);
    }
}

/// <summary>
/// ABAC: a sales order may be submitted only while its total stays within the customer's credit
/// limit. The attribute snapshot is mandatory and fail-closed; the amount approval chain
/// (HumanTask) remains the separate path for orders within credit but above the approval threshold.
/// </summary>
public sealed class SalesOrderCreditPolicy : IResourceAuthorizationPolicy
{
    public Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default)
    {
        if (context.ResourceSnapshot is not SalesOrderCreditSnapshot snapshot ||
            snapshot.CreditLimit is null)
        {
            return Task.FromResult(ResourcePolicyVerdict.Deny);
        }

        return Task.FromResult(snapshot.TotalAmount <= snapshot.CreditLimit.Value
            ? ResourcePolicyVerdict.Allow
            : ResourcePolicyVerdict.Deny);
    }
}
