using SaaSHelpdesk.Domain.Shared.Enums;

namespace SaaSHelpdesk.Application.Contracts.DTOs;

public sealed class CreateCustomerPortalTicketDto
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public TicketPriority Priority { get; set; }
    public TicketType Type { get; set; }
}
