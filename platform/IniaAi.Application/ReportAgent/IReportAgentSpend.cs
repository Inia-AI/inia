using ErrorOr;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// What an organization's messages to Inia may spend: the seam a report turn calls before it is
/// recorded. The open build caps each organization's daily and monthly spend
/// (<see cref="ReportAgentSpendCaps"/>); a closed module may register its own in its place, or wrap
/// the caps.
/// </summary>
public interface IReportAgentSpend
{
    /// <summary>
    /// Reserves the per-message ceiling for one more message on the report of run
    /// <paramref name="executionId"/>, or refuses it with the reason the analyst reads. Called under
    /// the shared layer's lock when a message is sent, so messages sent at the same moment cannot
    /// pass a cap together. The reservation is the turn itself while it waits or runs; the save
    /// that settles the turn writes its real cost in the reservation's place, a failed turn's
    /// included, so there is no separate settle call.
    /// </summary>
    Task<ErrorOr<Success>> ReserveAsync(string organizationId, string executionId, CancellationToken cancellationToken);

    /// <summary>The organization's spend this month and the caps that decide, as an admin reads them.</summary>
    Task<ReportAgentSpendSummary> ReadAsync(string organizationId, CancellationToken cancellationToken);
}

/// <param name="MonthSpentUsd">What the organization's settled messages cost since the UTC month began.</param>
/// <param name="MonthlyCapUsd">The monthly cap; null when none applies.</param>
/// <param name="DailyCapUsd">The daily cap.</param>
public sealed record ReportAgentSpendSummary(decimal MonthSpentUsd, decimal? MonthlyCapUsd, decimal DailyCapUsd);
