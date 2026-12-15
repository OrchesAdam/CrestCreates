using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Platform.Agent.Contracts;

/// <summary>
/// Framework Agent chat sessions. Turns run synchronously in the request; a turn that reaches a
/// high-risk tool suspends the run and returns the waiting detail, then resumes from the approval
/// decision request.
/// </summary>
public interface IAgentChatAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.SessionCreate })]
    Task<AgentChatSessionDto> CreateSessionAsync(
        CreateAgentChatSessionInput input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "", Kind = HttpProjectionOperationKind.Query,
        Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.SessionSearch })]
    Task<IReadOnlyList<AgentChatSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "{sessionId}", Kind = HttpProjectionOperationKind.Query,
        Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.SessionSearch })]
    Task<AgentChatSessionDetailDto> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "{sessionId}/messages",
        Kind = HttpProjectionOperationKind.Command, Body = HttpProjectionBodyPolicy.Required,
        Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.SessionUse })]
    Task<AgentChatSessionDetailDto> SendMessageAsync(
        Guid sessionId, SendAgentChatMessageInput input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "{sessionId}/cancel",
        Kind = HttpProjectionOperationKind.Command, Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.SessionUse })]
    Task<AgentChatSessionDetailDto> CancelRunAsync(Guid sessionId, CancellationToken cancellationToken = default);
}

/// <summary>Tenant-wide approval inbox of the framework Agent runtime.</summary>
public interface IAgentChatApprovalAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "", Kind = HttpProjectionOperationKind.Query,
        Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.ApprovalSearch })]
    Task<IReadOnlyList<AgentChatApprovalDto>> GetPendingAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "{approvalId}/decide",
        Kind = HttpProjectionOperationKind.Command, Body = HttpProjectionBodyPolicy.Required,
        Context = HttpProjectionContextRequirement.Tenant,
        Permissions = new[] { AgentChatPermissions.ApprovalDecide })]
    Task<AgentChatApprovalDto> DecideAsync(
        Guid approvalId, DecideAgentChatApprovalInput input, CancellationToken cancellationToken = default);
}
