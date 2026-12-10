namespace IniaAi.Domain.Entities.AgentRuntime;

/// <summary>The limit of one message that stopped a turn before it answered.</summary>
public enum AgentConversationTurnLimit
{
    Spending = 0,
    Time = 1,
}
