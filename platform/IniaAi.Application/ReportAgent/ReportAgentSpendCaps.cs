using ErrorOr;
using IniaAi.Application.Common.AgentConversations;
using IniaAi.Common;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The open build's <see cref="IReportAgentSpend"/>: an organization's messages to Inia stop at
/// the deployment's daily cap (<see cref="ReportAgentSettings.DailySpendCapUsd"/>) and at the
/// monthly cap an admin sets on the organization, when one is set. Each cap counts what the
/// organization's settled messages cost since the UTC day or month began, as the runtime reported
/// it, with every waiting or running message at <see cref="AgentMessageSettings.MaxBudgetUsdPerMessage"/>,
/// and admits a message only while one more ceiling still fits under it. The monthly cap is checked
/// first, so a message refused by both says the later reset.
/// </summary>
public sealed class ReportAgentSpendCaps : IReportAgentSpend
{
    /// <summary>
    /// The word that starts the log line of a refused message, with the organization id and the
    /// cap kind only. An alarm's metric filter matches it, so renaming it breaks the alarm.
    /// </summary>
    public const string CAP_REACHED_LOG_EVENT = "ReportAgentSpendCapReached";

    private const string DAILY_CAP = "daily";
    private const string MONTHLY_CAP = "monthly";

    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportAgentSettings _settings;
    private readonly ILogger<ReportAgentSpendCaps> _logger;

    public ReportAgentSpendCaps(IUserDataUnitOfWork userData, IOptions<ReportAgentSettings> settings, ILogger<ReportAgentSpendCaps> logger)
    {
        _userData = userData;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> ReserveAsync(string organizationId, string executionId, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        decimal ceiling = _settings.MaxBudgetUsdPerMessage;
        int inFlight = await AgentSpend.TurnsInFlightAsync(_userData, organizationId, ReportAgentConversation.PURPOSE, cancellationToken);
        decimal held = (inFlight + 1) * ceiling;

        if (await MonthlyCapAsync(organizationId, cancellationToken) is decimal monthlyCap
            && await SettledSinceAsync(organizationId, now.ToMonthStart(), cancellationToken) + held > monthlyCap)
        {
            LogCapReached(organizationId, MONTHLY_CAP);
            return ReportAgentErrors.MonthlySpendCapReached(monthlyCap, now.ToMonthStart().AddMonths(1));
        }

        if (await SettledSinceAsync(organizationId, AgentSpend.DayStart(now), cancellationToken) + held > _settings.DailySpendCapUsd)
        {
            LogCapReached(organizationId, DAILY_CAP);
            return ReportAgentErrors.DailySpendCapReached(_settings.DailySpendCapUsd, AgentSpend.DayStart(now).AddDays(1));
        }

        return Result.Success;
    }

    public async Task<ReportAgentSpendSummary> ReadAsync(string organizationId, CancellationToken cancellationToken)
    {
        decimal? monthlyCap = await MonthlyCapAsync(organizationId, cancellationToken);
        decimal month = await SettledSinceAsync(organizationId, DateTime.UtcNow.ToMonthStart(), cancellationToken);

        return new ReportAgentSpendSummary(month, monthlyCap, _settings.DailySpendCapUsd);
    }

    private Task<decimal?> MonthlyCapAsync(string organizationId, CancellationToken cancellationToken)
    {
        return _userData.Repository<Organization>()
            .GetAll()
            .AsNoTracking()
            .Where(organization => organization.Id == organizationId)
            .Select(static organization => organization.ReportAgentMonthlySpendCapUsd)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private Task<decimal> SettledSinceAsync(string organizationId, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        return AgentSpend.SettledSinceAsync(_userData, organizationId, ReportAgentConversation.PURPOSE, sinceUtc, cancellationToken);
    }

    private void LogCapReached(string organizationId, string cap)
    {
        _logger.LogWarning(CAP_REACHED_LOG_EVENT + ": organization {OrganizationId} reached its {Cap} cap", organizationId, cap);
    }
}
