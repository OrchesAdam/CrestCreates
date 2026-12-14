using System.Linq.Expressions;
using CrestCreates.Application.Services;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Features;
using CrestCreates.Domain.Repositories;
using CrestCreates.Aop.Interceptors;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Organization.Abstractions;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Integration;
using EnterpriseManagement.Application.Events;
using EnterpriseManagement.Application.Integration;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Authorization;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICustomerAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/customer",
    CapabilityIdPrefix = "compat.appservice.customer")]
public class CustomerAppService : CrestAppServiceBase<Customer, Guid, CustomerDto, CreateCustomerDto, UpdateCustomerDto>, ICustomerAppService
{
    private const string CustomerDataResource = nameof(Customer);

    private static readonly DataPermissionFieldMapping CustomerDataScopeMapping = new()
    {
        UserIdField = nameof(Customer.OwnerUserId),
        OrganizationUnitIdField = nameof(Customer.OrganizationUnitId),
        TenantIdField = nameof(Customer.TenantId)
    };

    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly ErpIntegrationOutbox _outbox;
    private readonly IDataPermissionRuntime _dataPermissionRuntime;
    private readonly IOrganizationIdentityService _organizationIdentityService;
    private readonly IResourceAuthorizationService _resourceAuthorizationService;

    public CustomerAppService(
        ICrestRepositoryBase<Customer, Guid> repository,
        IServiceProvider serviceProvider,
        ICurrentUser currentUser,
        IDataPermissionFilter dataPermissionFilter,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentPrincipalAccessor principalAccessor,
        ErpIntegrationOutbox outbox,
        IDataPermissionRuntime dataPermissionRuntime,
        IOrganizationIdentityService organizationIdentityService,
        IResourceAuthorizationService resourceAuthorizationService)
        : base(repository, serviceProvider, currentUser, dataPermissionFilter, permissionChecker)
    {
        _currentTenant = currentTenant;
        _principalAccessor = principalAccessor;
        _outbox = outbox;
        _dataPermissionRuntime = dataPermissionRuntime;
        _organizationIdentityService = organizationIdentityService;
        _resourceAuthorizationService = resourceAuthorizationService;
    }

    /// <summary>
    /// P1.3 (D2 sample-side enforcement): reads resolve the caller's data scope through the
    /// organization kernel and translate it to Customer owner/organization/tenant predicates.
    /// Superadmin bypass is the identity fact; provider subjects keep integration behavior.
    /// </summary>
    protected override async Task<IQueryable<TEntityFilter>> ApplyDataPermissionFilterAsync<TEntityFilter>(
        IQueryable<TEntityFilter> query)
        where TEntityFilter : class
    {
        query = await base.ApplyDataPermissionFilterAsync(query);

        if (typeof(TEntityFilter) != typeof(Customer) ||
            !CurrentUser.IsAuthenticated ||
            CurrentUser.IsSuperAdmin ||
            !string.IsNullOrWhiteSpace(
                CurrentUser.FindClaimValue(AuthenticationProviderClaimTypes.AuthenticationProvider)))
        {
            return query;
        }

        var scope = await _dataPermissionRuntime.ResolveScopeAsync(new DataPermissionScopeRequest
        {
            UserId = CurrentUser.Id,
            TenantId = _currentTenant.Id,
            Resource = CustomerDataResource,
            Action = DataPermissionAction.Read
        });

        var filter = _dataPermissionRuntime.BuildFilter(scope, CustomerDataScopeMapping);
        if (filter.IsDenied)
        {
            throw new UnauthorizedAccessException("数据范围拒绝访问该客户数据。");
        }

        if (filter.IsUnrestricted)
        {
            return query;
        }

        var customerQuery = (IQueryable<Customer>)(object)query;
        foreach (var rule in filter.Rules)
        {
            customerQuery = customerQuery.Where(BuildCustomerDataScopePredicate(rule));
        }

        return (IQueryable<TEntityFilter>)(object)customerQuery;
    }

    protected override async Task SetCreationAuditPropertiesAsync<TEntityAudit>(TEntityAudit entity)
        where TEntityAudit : class
    {
        await base.SetCreationAuditPropertiesAsync(entity);
        if (entity is not Customer customer)
        {
            return;
        }

        var userId = CurrentUser.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        customer.SetOwnerUserId(userId);
        if (!string.IsNullOrWhiteSpace(_currentTenant.Id))
        {
            var context = await _organizationIdentityService.GetContextAsync(userId, _currentTenant.Id);
            customer.SetOrganizationUnitId(context.PrimaryOrganizationUnitId);
        }
    }

    private static Expression<Func<Customer, bool>> BuildCustomerDataScopePredicate(
        DataPermissionFilterRule rule)
    {
        var parameter = Expression.Parameter(typeof(Customer), "customer");
        Expression body;
        switch (rule.FieldName)
        {
            case nameof(Customer.TenantId):
                if (rule.Operator != DataPermissionFilterOperator.Equal ||
                    !Guid.TryParse(rule.Value, out var tenantId))
                {
                    throw new InvalidOperationException("数据范围租户规则无效。");
                }

                body = Expression.Equal(
                    Expression.Property(parameter, nameof(Customer.TenantId)),
                    Expression.Constant(tenantId));
                break;

            case nameof(Customer.OwnerUserId):
            case nameof(Customer.OrganizationUnitId):
                var property = Expression.Property(parameter, rule.FieldName);
                body = rule.Operator switch
                {
                    DataPermissionFilterOperator.Equal => Expression.Equal(
                        property, Expression.Constant(rule.Value, typeof(string))),
                    DataPermissionFilterOperator.In => BuildInPredicate(property, rule.Values),
                    _ => throw new InvalidOperationException($"不支持的数据范围运算符: {rule.Operator}")
                };
                break;

            default:
                throw new InvalidOperationException($"不支持的数据范围字段: {rule.FieldName}");
        }

        return Expression.Lambda<Func<Customer, bool>>(body, parameter);
    }

    private static Expression BuildInPredicate(MemberExpression property, IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return Expression.Constant(false);
        }

        Expression? combined = null;
        foreach (var value in values)
        {
            var equality = Expression.Equal(property, Expression.Constant(value, typeof(string)));
            combined = combined is null ? equality : Expression.OrElse(combined, equality);
        }

        return combined!;
    }

    protected override Task CheckPermissionAsync(string permissionName, CancellationToken cancellationToken = default)
    {
        if ((permissionName == CreatePermissionName || permissionName == UpdatePermissionName)
            && _principalAccessor.IsClient(_currentTenant, ErpIntegrationClients.Crm))
            return Task.CompletedTask;

        return base.CheckPermissionAsync(permissionName, cancellationToken);
    }

    public async Task<(CustomerDto Customer, bool Created)> UpsertFromCrmAsync(
        CreateCustomerDto input, decimal? creditLimit, CancellationToken cancellationToken)
    {
        if (!_principalAccessor.IsClient(_currentTenant, ErpIntegrationClients.Crm))
            throw new UnauthorizedAccessException("CRM integration credentials are required.");

        var tenantId = _currentTenant.GetErpTenantId();
        var existing = await Repository.GetAsync(customer => customer.TenantId == tenantId && customer.Code == input.Code,
            cancellationToken);
        if (existing is null)
            return (await CreateAsync(input, cancellationToken), true);

        return (await UpdateAsync(existing.Id, new UpdateCustomerDto
        {
            Code = existing.Code,
            Name = input.Name,
            ContactName = input.ContactName ?? existing.ContactName,
            Phone = input.Phone ?? existing.Phone,
            Email = input.Email ?? existing.Email,
            CreditLimit = creditLimit ?? existing.CreditLimit,
            Address = existing.Address,
            Notes = existing.Notes
        }, cancellationToken), false);
    }

    [UnitOfWorkMo]
    public override async Task<CustomerDto> CreateAsync(CreateCustomerDto input, CancellationToken cancellationToken = default)
    {
        var customer = await base.CreateAsync(input, cancellationToken);
        await PublishCustomerChangedAsync(customer, cancellationToken);
        return customer;
    }

    [UnitOfWorkMo]
    public override async Task<CustomerDto> UpdateAsync(Guid id, UpdateCustomerDto input, CancellationToken cancellationToken = default)
    {
        await AuthorizeCustomerInstanceAsync(id, ErpPermissions.Customers.Update, cancellationToken);
        var customer = await base.UpdateAsync(id, input, cancellationToken);
        await PublishCustomerChangedAsync(customer, cancellationToken);
        return customer;
    }

    [UnitOfWorkMo]
    public override async Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default)
    {
        await AuthorizeCustomerInstanceAsync(id, ErpPermissions.Customers.Delete, cancellationToken);
        await base.DeleteAsync(id, expectedStamp, cancellationToken);
    }

    /// <summary>
    /// P1.4 (L2): instance writes go through the frozen resource-type registry; Customer is Acl
    /// mode, so only an explicit allow row (user or role) passes and a matching user deny wins.
    /// </summary>
    private async Task AuthorizeCustomerInstanceAsync(
        Guid id,
        string permissionName,
        CancellationToken cancellationToken)
    {
        var result = await _resourceAuthorizationService.AuthorizeAsync(
            new ResourceAuthorizationRequest(
                new PermissionName(permissionName),
                TenantId.From(_currentTenant.Id),
                new ResourceRef(
                    new ResourceTypeRef(ErpResourceTypes.Customer),
                    ResourceId.FromCanonical(id.ToString()))),
            cancellationToken);

        if (!result.IsAllowed)
        {
            throw new UnauthorizedAccessException($"资源授权拒绝: {result.Code}。");
        }
    }

    private Task PublishCustomerChangedAsync(CustomerDto customer, CancellationToken cancellationToken)
        => _outbox.AppendAsync(new CrmCustomerChanged(customer.Id, customer.Code, customer.Name, _currentTenant.GetErpTenantId()),
            Guid.NewGuid(), DateTimeOffset.UtcNow, cancellationToken);

    protected override Customer MapToEntity(CreateCustomerDto dto)
    {
        var tenantId = Guid.TryParse(_currentTenant.Id, out var tid) ? tid : Guid.Empty;
        var customer = new Customer(Guid.NewGuid(), dto.Code, dto.Name, tenantId);
        customer.SetContactName(dto.ContactName);
        customer.SetPhone(dto.Phone);
        customer.SetEmail(dto.Email);
        customer.SetAddress(dto.Address);
        customer.SetCreditLimit(dto.CreditLimit);
        customer.SetNotes(dto.Notes);
        return customer;
    }

    protected override CustomerDto MapToDto(Customer entity)
    {
        return new CustomerDto
        {
            Id = entity.Id,
            Code = entity.Code,
            Name = entity.Name,
            ContactName = entity.ContactName,
            Phone = entity.Phone,
            Email = entity.Email,
            Address = entity.Address,
            CreditLimit = entity.CreditLimit,
            IsActive = entity.IsActive,
            Notes = entity.Notes,
            CreationTime = entity.CreationTime,
            ConcurrencyStamp = entity.ConcurrencyStamp
        };
    }

    protected override void MapToEntity(UpdateCustomerDto dto, Customer entity)
    {
        entity.SetCode(dto.Code);
        entity.SetName(dto.Name);
        entity.SetContactName(dto.ContactName);
        entity.SetPhone(dto.Phone);
        entity.SetEmail(dto.Email);
        entity.SetAddress(dto.Address);
        entity.SetCreditLimit(dto.CreditLimit);
        entity.SetNotes(dto.Notes);
    }
}