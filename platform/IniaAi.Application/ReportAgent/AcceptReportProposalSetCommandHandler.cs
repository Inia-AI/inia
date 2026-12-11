using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>Accepts a set whole through <see cref="ReportParagraphWriter.AcceptSetAsync"/>, which checks it under the set's lock.</summary>
public sealed class AcceptReportProposalSetCommandHandler : IRequestHandler<AcceptReportProposalSetCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public AcceptReportProposalSetCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    public Task<ErrorOr<Success>> Handle(AcceptReportProposalSetCommand request, CancellationToken cancellationToken)
    {
        return _writer.AcceptSetAsync(
            new SetAcceptance(new SetDecision(request.OrganizationId, request.ExecutionId, request.SetId, request.UserId), request.Request.Version, request.Request.Confirmed),
            cancellationToken);
    }
}
