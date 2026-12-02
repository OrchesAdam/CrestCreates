using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Aop.Abstractions;
using CrestCreates.Aop.Interceptors;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Domain.Shared.Attributes;
using Microsoft.AspNetCore.Http;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Services;
using SaaSHelpdesk.Domain.Shared.Permissions;
using SaaSHelpdesk.Domain.Shared.Enums;

namespace SaaSHelpdesk.Application.Services;

[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICustomerPortalAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/customer-portal",
    CapabilityIdPrefix = "compat.appservice.customer-portal")]
public class CustomerPortalAppService : ICustomerPortalAppService, IServiceProviderAccessor
{
    private readonly ICrestRepositoryBase<Ticket, Guid> _ticketRepository;
    private readonly CustomerEligibilityChecker _customerEligibility;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;

    public CustomerPortalAppService(
        ICrestRepositoryBase<Ticket, Guid> ticketRepository,
        CustomerEligibilityChecker customerEligibility,
        IHttpContextAccessor httpContextAccessor,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        IServiceProvider serviceProvider)
    {
        _ticketRepository = ticketRepository;
        _customerEligibility = customerEligibility;
        _httpContextAccessor = httpContextAccessor;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        ServiceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <summary>Intercept contract for the woven <c>[UnitOfWorkMo]</c> members below.</summary>
    public IServiceProvider ServiceProvider { get; }

    private Guid GetCurrentCustomerId()
    {
        var claim = _httpContextAccessor.HttpContext?.User.FindFirst("CustomerId");
        if (claim is null || !Guid.TryParse(claim.Value, out var customerId) || customerId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("当前客户身份不存在");
        }

        return customerId;
    }

    [UnitOfWorkMo]
    public async Task<TicketDto> CreateTicketAsync(CreateCustomerPortalTicketDto input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.CustomerPortal.Create);
        var customerId = GetCurrentCustomerId();
        // The portal identity must be tenant-scoped; customer eligibility itself is the shared
        // domain invariant also enforced by the staff ticket creation entry.
        if (!Guid.TryParse(_currentTenant.Id, out _))
        {
            throw new UnauthorizedAccessException("当前客户不属于有效租户上下文");
        }

        await _customerEligibility.EnsureEligibleAsync(customerId, cancellationToken);

        var ticket = new Ticket(Guid.NewGuid(), input.Title, input.Description,
            input.Priority, input.Type, customerId);
        await _ticketRepository.InsertAsync(ticket, cancellationToken);
        return MapToDto(ticket);
    }

    public async Task<List<TicketDto>> GetMyTicketsAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.CustomerPortal.Search);
        var customerId = GetCurrentCustomerId();
        var tickets = await _ticketRepository.GetListAsync(t => t.CustomerId == customerId, cancellationToken);
        return tickets.Select(MapToDto).ToList();
    }

    public async Task<TicketDto?> GetTicketAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.CustomerPortal.Search);
        var ticket = await _ticketRepository.GetAsync(id, cancellationToken);
        if (ticket == null || ticket.CustomerId != GetCurrentCustomerId())
            return null;
        return MapToDto(ticket);
    }

    private static TicketDto MapToDto(Ticket entity)
    {
        return new TicketDto
        {
            Id = entity.Id,
            Title = entity.Title,
            Description = entity.Description,
            Status = entity.Status,
            Priority = entity.Priority,
            Type = entity.Type,
            CustomerId = entity.CustomerId,
            AssigneeId = entity.AssigneeId,
            CategoryId = entity.CategoryId,
            CreationTime = entity.CreationTime,
        };
    }
}
