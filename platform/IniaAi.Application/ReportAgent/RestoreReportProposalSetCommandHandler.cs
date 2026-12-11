using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>Undoes an accepted set through <see cref="ReportParagraphWriter.RestoreSetAsync"/>, which checks it under the set's lock.</summary>
public sealed class RestoreReportProposalSetCommandHandler : IRequestHandler<RestoreReportProposalSetCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public RestoreReportProposalSetCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    public Task<ErrorOr<Success>> Handle(RestoreReportProposalSetCommand request, CancellationToken cancellationToken)
    {
        return _writer.RestoreSetAsync(
            new SetDecision(request.OrganizationId, request.ExecutionId, request.SetId, request.UserId),
            cancellationToken);
    }
}
