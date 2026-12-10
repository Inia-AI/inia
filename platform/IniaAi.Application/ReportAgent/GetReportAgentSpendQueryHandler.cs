using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The organization's Inia spend this month and the caps, read through the spend seam so the page
/// shows what decides, with who last set the monthly cap and when.
/// </summary>
public sealed class GetReportAgentSpendQueryHandler : IRequestHandler<GetReportAgentSpendQuery, ErrorOr<ReportAgentSpendDto>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IReportAgentSpend _spend;
    private readonly IUserDisplayNameResolver _names;

    public GetReportAgentSpendQueryHandler(IUserDataUnitOfWork userData, IReportAgentSpend spend, IUserDisplayNameResolver names)
    {
        _userData = userData;
        _spend = spend;
        _names = names;
    }

    public async Task<ErrorOr<ReportAgentSpendDto>> Handle(GetReportAgentSpendQuery request, CancellationToken cancellationToken)
    {
        var setting = await _userData.Repository<Organization>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.Id == request.OrganizationId)
            .Select(static row => new { row.ReportAgentMonthlySpendCapSetByUserId, row.ReportAgentMonthlySpendCapSetAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (setting is null)
        {
            return Error.NotFound();
        }

        ReportAgentSpendSummary spend = await _spend.ReadAsync(request.OrganizationId, cancellationToken);
        string? setBy = setting.ReportAgentMonthlySpendCapSetByUserId;
        IReadOnlyDictionary<string, string> names = await _names.ResolveAsync(setBy is null ? [] : [setBy], cancellationToken);

        return new ReportAgentSpendDto
        {
            MonthSpentUsd = spend.MonthSpentUsd,
            MonthlyCapUsd = spend.MonthlyCapUsd,
            DailyCapUsd = spend.DailyCapUsd,
            MonthlyCapSetBy = setBy is null ? null : names.GetValueOrDefault(setBy, setBy),
            MonthlyCapSetAt = setting.ReportAgentMonthlySpendCapSetAt,
        };
    }
}
