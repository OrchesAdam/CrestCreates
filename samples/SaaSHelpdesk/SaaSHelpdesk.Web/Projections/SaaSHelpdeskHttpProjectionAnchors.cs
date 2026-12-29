using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.Interfaces;

namespace SaaSHelpdesk.Web.Projections;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IAgentAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/agent",
    CapabilityIdPrefix = "compat.appservice.agent")]
public static class AgentHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICategoryAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/category",
    CapabilityIdPrefix = "compat.appservice.category")]
public static class CategoryHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICustomerAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/customer",
    CapabilityIdPrefix = "compat.appservice.customer")]
public static class CustomerHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICustomerPortalAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/customer-portal",
    CapabilityIdPrefix = "compat.appservice.customer-portal")]
public static class CustomerPortalHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IDashboardAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/dashboard",
    CapabilityIdPrefix = "compat.appservice.dashboard")]
public static class DashboardHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IKnowledgeBaseAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/knowledge-base",
    CapabilityIdPrefix = "compat.appservice.knowledge-base")]
public static class KnowledgeBaseHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ISLAPolicyAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/s-l-a-policy",
    CapabilityIdPrefix = "compat.appservice.sla-policy")]
public static class SLAPolicyHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ITicketAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/ticket",
    CapabilityIdPrefix = "compat.appservice.ticket")]
public static class TicketHttpProjectionAnchor;
