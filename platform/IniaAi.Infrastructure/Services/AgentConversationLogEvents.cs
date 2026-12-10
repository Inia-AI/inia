namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The words that start the log lines an alarm on agent conversations reads. Each line carries
/// the purpose, so one alarm can watch one consumer. A metric filter matches these, so renaming
/// one breaks its alarm. The lines hold ids, counts and amounts, never a message or an answer.
/// </summary>
public static class AgentConversationLogEvents
{
    /// <summary>A turn settled Failed.</summary>
    public const string TURN_FAILED = "AgentConversationTurnFailed";

    /// <summary>A settled turn's spend was recorded.</summary>
    public const string TURN_SPEND = "AgentConversationTurnSpend";

    /// <summary>
    /// A dispatch pass passed over waiting turns because the purpose's deployment cap or an
    /// organization's cap is full; logged once per purpose and cap per pass.
    /// </summary>
    public const string ADMISSION_WAIT = "AgentConversationAdmissionWait";
}
