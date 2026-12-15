namespace CrestCreates.Platform.Agent.Contracts;

public sealed class CreateAgentChatSessionInput
{
    public string? Title { get; set; }
}

public sealed class SendAgentChatMessageInput
{
    public string Content { get; set; } = string.Empty;
}

public sealed class DecideAgentChatApprovalInput
{
    public bool Approved { get; set; }

    public string? Comment { get; set; }
}

public sealed class AgentChatSessionDto
{
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string AgentId { get; set; } = string.Empty;

    /// <summary>active | running | waiting-approval | completed | failed | cancelled</summary>
    public string Status { get; set; } = string.Empty;

    public Guid? CurrentRunId { get; set; }

    public int MessageCount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class AgentChatMessageDto
{
    public Guid Id { get; set; }

    /// <summary>user | assistant | tool | system</summary>
    public string Role { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public string? ToolName { get; set; }

    public Guid? RunId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AgentChatRunDto
{
    public Guid RunId { get; set; }

    /// <summary>running | waiting-approval | returned | failed | cancelled</summary>
    public string Status { get; set; } = string.Empty;

    public string Task { get; set; } = string.Empty;

    public string? ResultCode { get; set; }

    public string? OutputId { get; set; }

    public long RemainingModelTokens { get; set; }

    public int RemainingToolCalls { get; set; }
}

public sealed class AgentChatApprovalDto
{
    public Guid ApprovalId { get; set; }

    public Guid SessionId { get; set; }

    public Guid RunId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;

    public string ToolName { get; set; } = string.Empty;

    public string? ArgumentsJson { get; set; }

    /// <summary>pending | approved | rejected | cancelled</summary>
    public string Status { get; set; } = string.Empty;

    public string RequesterId { get; set; } = string.Empty;

    public string? DecidedBy { get; set; }

    public string? Comment { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
}

public sealed class AgentChatSessionDetailDto
{
    public AgentChatSessionDto Session { get; set; } = new();

    public IReadOnlyList<AgentChatMessageDto> Messages { get; set; } = [];

    public AgentChatRunDto? Run { get; set; }

    public IReadOnlyList<AgentChatApprovalDto> Approvals { get; set; } = [];
}
