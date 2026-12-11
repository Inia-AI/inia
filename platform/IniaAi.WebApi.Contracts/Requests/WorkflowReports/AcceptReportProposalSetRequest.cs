namespace IniaAi.WebApi.Contracts.Requests.WorkflowReports;

/// <summary>The analyst accepts a set of Inia's proposed changes as they saw it.</summary>
public sealed record AcceptReportProposalSetRequest
{
    /// <summary>The set's version as the conversation showed it.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>True when the analyst confirmed the set's headline warning; needed only when the set has one.</summary>
    public bool Confirmed { get; init; }
}
