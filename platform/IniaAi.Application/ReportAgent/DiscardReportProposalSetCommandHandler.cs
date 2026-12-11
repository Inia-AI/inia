using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Closes an open or stale set without writing the report, only for the analyst who sent the request
/// that opened it (anyone else is told it does not exist), in one conditional update so an Accept
/// running at the same moment either wins or sees the set discarded. Discarding a discarded set
/// again is a success.
/// </summary>
public sealed class DiscardReportProposalSetCommandHandler : IRequestHandler<DiscardReportProposalSetCommand, ErrorOr<Success>>
{
    private readonly IUserDataUnitOfWork _userData;

    public DiscardReportProposalSetCommandHandler(IUserDataUnitOfWork userData)
    {
        _userData = userData;
    }

    public async Task<ErrorOr<Success>> Handle(DiscardReportProposalSetCommand request, CancellationToken cancellationToken)
    {
        IQueryable<ReportProposalSet> rows = _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Where(row => row.Id == request.SetId
                && row.OrganizationId == request.OrganizationId
                && row.WorkflowExecutionId == request.ExecutionId
                && row.Turn != null
                && row.Turn.UserId == request.UserId);
        DateTime now = DateTime.UtcNow;
        string version = ReportProposalSet.NewVersion();
        int discarded = await rows
            .Where(static row => row.State == ReportProposalSetState.Open || row.State == ReportProposalSetState.Stale)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.State, ReportProposalSetState.Discarded)
                    .SetProperty(row => row.DecidedByUserId, request.UserId)
                    .SetProperty(row => row.DecidedAt, now)
                    .SetProperty(row => row.Version, version)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (discarded > 0)
        {
            return Result.Success;
        }

        ReportProposalSetState? state = await rows.AsNoTracking().Select(static row => (ReportProposalSetState?)row.State).SingleOrDefaultAsync(cancellationToken);
        return state switch
        {
            null => ReportProposalErrors.SetNotFound,
            ReportProposalSetState.Discarded => Result.Success,
            _ => ReportProposalErrors.SetAccepted,
        };
    }
}
