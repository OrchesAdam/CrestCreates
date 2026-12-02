using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Permissions;
using SaaSHelpdesk.Domain.Shared.Enums;

namespace SaaSHelpdesk.Application.Services;

[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IDashboardAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/dashboard",
    CapabilityIdPrefix = "compat.appservice.dashboard")]
public class DashboardAppService : IDashboardAppService
{
    private readonly ICrestRepositoryBase<Ticket, Guid> _ticketRepository;
    private readonly IPermissionChecker _permissionChecker;

    public DashboardAppService(
        ICrestRepositoryBase<Ticket, Guid> ticketRepository,
        IPermissionChecker permissionChecker)
    {
        _ticketRepository = ticketRepository;
        _permissionChecker = permissionChecker;
    }

    public async Task<DashboardSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.Dashboard.Search);
        var today = DateTime.UtcNow.Date;

        // Load all tickets for in-memory aggregation (acceptable for dashboard workloads)
        var allTickets = await _ticketRepository.GetListAsync();
        var counted = allTickets.ToList();

        var byPriority = new Dictionary<string, int>();
        foreach (var p in Enum.GetValues<TicketPriority>())
            byPriority[p.ToString()] = 0;

        foreach (var t in counted)
        {
            byPriority[t.Priority.ToString()]++;
        }

        // Average resolution hours for resolved tickets (based on ResolvedAt)
        var resolvedTickets = counted.Where(t => t.ResolvedAt.HasValue).ToList();
        var averageResolutionHours = resolvedTickets.Count > 0
            ? resolvedTickets.Average(t => (t.ResolvedAt!.Value - t.CreationTime).TotalHours)
            : 0.0;

        // Agent workloads: group assigned tickets by AssigneeId
        var agentWorkloads = counted
            .Where(t => t.AssigneeId.HasValue)
            .GroupBy(t => t.AssigneeId!.Value)
            .Select(g => new AgentWorkloadDto
            {
                AgentName = g.Key.ToString(),
                AssignedTickets = g.Count(),
                ResolvedTickets = g.Count(t => t.Status == TicketStatus.Resolved)
            })
            .ToList();

        return new DashboardSummaryDto
        {
            TotalTickets = counted.Count,
            OpenTickets = counted.Count(t => t.Status == TicketStatus.Open),
            InProgressTickets = counted.Count(t => t.Status == TicketStatus.InProgress),
            ResolvedTickets = counted.Count(t => t.Status == TicketStatus.Resolved),
            ClosedTickets = counted.Count(t => t.Status == TicketStatus.Closed),
            OverdueTickets = counted.Count(t => t.DueDate.HasValue && t.DueDate.Value.Date < today && t.Status != TicketStatus.Closed),
            TicketsCreatedToday = counted.Count(t => t.CreationTime.Date >= today),
            AverageResolutionHours = averageResolutionHours,
            TicketsByPriority = byPriority,
            AgentWorkloads = agentWorkloads,
        };
    }
}
