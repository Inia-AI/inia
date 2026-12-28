using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One <c>market_data</c> call of Inia's, for a report of organization
/// <paramref name="OrganizationId"/>. The caller has checked the turn's token; the handler checks
/// the arguments and answers with the organization's own market data key.
/// </summary>
/// <param name="RefuseNew">The refusal to return in place of a lookup when the turn has used its market data lookups.</param>
public sealed record LookUpMarketDataQuery(
    string OrganizationId,
    string Ticker,
    string Kind,
    string? Period,
    int? Periods,
    Error? RefuseNew = null) : IRequest<ErrorOr<string>>;
