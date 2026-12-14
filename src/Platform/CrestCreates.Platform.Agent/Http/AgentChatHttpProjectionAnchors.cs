using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Platform.Agent.Contracts;

namespace CrestCreates.Platform.Agent.Http;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IAgentChatAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/agent-sessions",
    CapabilityIdPrefix = "compat.appservice.agent-chat")]
public static class AgentChatHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IAgentChatApprovalAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/agent-approvals",
    CapabilityIdPrefix = "compat.appservice.agent-approvals")]
public static class AgentChatApprovalHttpProjectionAnchor;
