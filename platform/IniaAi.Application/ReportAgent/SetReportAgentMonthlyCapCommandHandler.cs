using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>Sets or clears the monthly cap, records who changed it and when, and returns the spend as it now stands.</summary>
public sealed class SetReportAgentMonthlyCapCommandHandler : IRequestHandler<SetReportAgentMonthlyCapCommand, ErrorOr<ReportAgentSpendDto>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly ISender _sender;
    private readonly ILogger<SetReportAgentMonthlyCapCommandHandler> _logger;

    public SetReportAgentMonthlyCapCommandHandler(
        IUserDataUnitOfWork userData,
        ISender sender,
        ILogger<SetReportAgentMonthlyCapCommandHandler> logger)
    {
        _userData = userData;
        _sender = sender;
        _logger = logger;
    }

    public async Task<ErrorOr<ReportAgentSpendDto>> Handle(SetReportAgentMonthlyCapCommand request, CancellationToken cancellationToken)
    {
        Organization? organization = await _userData.Repository<Organization>()
            .GetAll()
            .SingleOrDefaultAsync(row => row.Id == request.OrganizationId, cancellationToken);
        if (organization is null)
        {
            return Error.NotFound();
        }

        organization.ReportAgentMonthlySpendCapUsd = request.MonthlyCapUsd;
        organization.ReportAgentMonthlySpendCapSetByUserId = request.UserId;
        organization.ReportAgentMonthlySpendCapSetAt = DateTime.UtcNow;
        _ = await _userData.CompleteAsync(cancellationToken);

        _logger.LogInformation(
            "Inia monthly spending cap of organization {OrganizationId} set to {MonthlyCapUsd} USD by user {UserId}",
            request.OrganizationId,
            request.MonthlyCapUsd,
            request.UserId);

        return await _sender.Send(new GetReportAgentSpendQuery(request.OrganizationId, request.UserId), cancellationToken);
    }
}
