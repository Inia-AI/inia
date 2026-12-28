using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One <c>fx_rate</c> call of Inia's, for the report of run <paramref name="ExecutionId"/>. The
/// caller has checked the turn's token; the handler checks the arguments and answers with the rate.
/// </summary>
/// <param name="RefuseNew">The refusal to return in place of a lookup when the turn has used its exchange rate lookups.</param>
public sealed record LookUpExchangeRateQuery(
    string OrganizationId,
    string ExecutionId,
    string From,
    string To,
    string Date,
    Error? RefuseNew = null) : IRequest<ErrorOr<string>>;
