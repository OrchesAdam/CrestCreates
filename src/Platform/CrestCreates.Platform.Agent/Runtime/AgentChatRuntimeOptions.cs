namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>
/// Host-visible execution envelope of the Agent chat runtime. Tool grants are declared by the
/// host (the business tool catalog stays in the sample); budgets bound every run.
/// </summary>
public sealed class AgentChatRuntimeOptions
{
    public string AgentId { get; set; } = "agent";

    public string[] Tools { get; set; } = [];

    public long ModelTokenBudget { get; set; } = 12_000;

    public int ToolCallBudget { get; set; } = 8;

    public int MaxRounds { get; set; } = 6;

    public long MaxTokensPerRound { get; set; } = 2_000;

    public TimeSpan RunTimeout { get; set; } = TimeSpan.FromMinutes(10);

    public int MaxMessageLength { get; set; } = 4_000;

    public int MaxToolOutputLength { get; set; } = 8_000;
}
