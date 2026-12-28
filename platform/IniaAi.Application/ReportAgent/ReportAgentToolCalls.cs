using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Reports;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One call of Inia's to a platform tool, from a turn whose token the MCP route has checked. Each
/// call checks the turn in one query (running, not stopped, and the one the token names; the
/// report's run completed and its report one the reader may read; the organization from the run's
/// row; the analyst still a member, so still a reader of the report). It then takes its place
/// under the limits (<see cref="ReportAgentToolLimits"/>) by writing its audit row
/// (<see cref="ReportAgentToolCall"/>) as pending under the organization's lock
/// (<see cref="IReportAgentToolGate"/>), runs the tool, and sets the row's outcome. One log line
/// holds ids, codes, sizes and the duration. A failed check or limit is a tool error Inia can act
/// on. Only an unknown tool or malformed arguments are protocol errors: those are refused before
/// any query.
/// </summary>
public sealed class ReportAgentToolCalls
{
    /// <summary>The code of a protocol error: the tool is not one the server lists.</summary>
    public const string UNKNOWN_TOOL = "ReportAgentTool.Unknown";

    /// <summary>The code of a protocol error: the arguments do not have the shape of the tool's input schema.</summary>
    public const string MALFORMED_ARGUMENTS = "ReportAgentTool.MalformedArguments";

    private static readonly TimeSpan _rateWindow = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions _strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly IUserDataUnitOfWork _userData;
    private readonly ISender _sender;
    private readonly IReportAgentToolGate _gate;
    private readonly IReportContentRule _reportContent;
    private readonly ILogger<ReportAgentToolCalls> _logger;

    public ReportAgentToolCalls(
        IUserDataUnitOfWork userData,
        ISender sender,
        IReportAgentToolGate gate,
        IReportContentRule reportContent,
        ILogger<ReportAgentToolCalls> logger)
    {
        _userData = userData;
        _sender = sender;
        _gate = gate;
        _reportContent = reportContent;
        _logger = logger;
    }

    /// <summary>The tools the server lists, in a fixed order.</summary>
    public static IReadOnlyList<ReportAgentTool> Listed => ReportAgentTools.All;

    /// <summary>
    /// Runs <paramref name="tool"/> for <paramref name="caller"/>. A protocol error comes back as
    /// an error (<see cref="UNKNOWN_TOOL"/>, <see cref="MALFORMED_ARGUMENTS"/>); everything else,
    /// a refusal included, is an answer.
    /// </summary>
    public async Task<ErrorOr<ReportAgentToolAnswer>> CallAsync(
        ReportAgentToolCaller caller,
        string tool,
        JsonElement? arguments,
        CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        if (!Listed.Any(listed => listed.Name == tool))
        {
            _logger.LogWarning(
                "Inia called an unknown tool ({ToolNameLength} characters) in TurnId {TurnId}",
                tool.Length, caller.TurnId);
            return Error.Validation(UNKNOWN_TOOL, "This server has no such tool. Call one of the tools it lists.");
        }

        ToolArguments? proposal = tool switch
        {
            ReportAgentTools.PROPOSE_PARAGRAPH_EDIT => Parse<ProposeParagraphEditArguments>(arguments),
            ReportAgentTools.PROPOSE_WORKBOOK_EDIT => Parse<ProposeWorkbookEditArguments>(arguments),
            ReportAgentTools.FX_RATE => Parse<FxRateArguments>(arguments),
            ReportAgentTools.MARKET_DATA => Parse<MarketDataArguments>(arguments),
            _ => null,
        };
        if (proposal is null)
        {
            _logger.LogWarning("Inia called {Tool} with malformed arguments in TurnId {TurnId}", tool, caller.TurnId);
            return Error.Validation(MALFORMED_ARGUMENTS, "The arguments do not match the tool's input schema. Send them as the schema describes.");
        }

        var audit = new ReportAgentToolCall
        {
            WorkflowExecutionId = caller.ExecutionId,
            ConversationId = caller.ConversationId,
            TurnId = caller.TurnId,
            UserId = caller.UserId,
            Tool = tool,
            CalledAt = DateTime.UtcNow,
        };
        proposal.Describe(audit);

        TurnAccess access = await CheckAsync(caller, cancellationToken);
        ReportAgentToolAnswer answer;
        if (access.Refusal is Error refused)
        {
            answer = Refusal(audit, refused);
            if (access.OrganizationId is string refusedIn)
            {
                audit.OrganizationId = refusedIn;
                audit.DurationMs = ElapsedMs(started);
                await AddAsync(audit, cancellationToken);
            }
        }
        else
        {
            string organizationId = access.OrganizationId!;
            audit.OrganizationId = organizationId;
            Place place = await _gate.HoldAsync(organizationId, token => TakePlaceAsync(audit, token), cancellationToken);
            if (place.Refusal is Error limited)
            {
                answer = new ReportAgentToolAnswer(limited.Description, IsError: true);
            }
            else
            {
                answer = await RunAsync(caller, organizationId, proposal, place.RefuseNew, audit, started, cancellationToken);
            }
        }

        _logger.LogInformation(
            "Inia called {Tool} in TurnId {TurnId}, OrganizationId {OrganizationId}, WorkflowExecutionId {WorkflowExecutionId}: {OutcomeCode}, repeated {Repeated}, {ArgumentsLength} argument characters, {DurationMs} ms",
            tool,
            caller.TurnId,
            access.OrganizationId,
            caller.ExecutionId,
            audit.Outcome,
            audit.Repeated,
            arguments?.GetRawText().Length ?? 0,
            ElapsedMs(started));
        return answer;
    }

    /// <summary>
    /// The turn the token names, in one query: running and not stopped, the one of this
    /// conversation and run of the report purpose, the run completed with a report, and the
    /// analyst still an active member of the run's organization; then the rule that hides a
    /// report's content from its reader, as the send route applies it. The organization is the
    /// run's, never the token's.
    /// </summary>
    private async Task<TurnAccess> CheckAsync(ReportAgentToolCaller caller, CancellationToken cancellationToken)
    {
        IQueryable<WorkflowExecution> executions = _userData.Repository<WorkflowExecution>().GetAll();
        IQueryable<WorkflowReport> reports = _userData.Repository<WorkflowReport>().GetAll();
        IQueryable<UserOrganization> memberships = _userData.Repository<UserOrganization>().GetAll();
        var found = await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => turn.Id == caller.TurnId)
            .Select(turn => new
            {
                turn.Status,
                turn.DispatchedAt,
                turn.StopRequestedAt,
                turn.UserId,
                turn.ConversationId,
                turn.Conversation!.Purpose,
                turn.Conversation.SubjectId,
                ConversationOrganizationId = turn.Conversation.OrganizationId,
                Run = executions
                    .Where(execution => execution.Id == turn.Conversation.SubjectId)
                    .Select(static execution => new { execution.OrganizationId, execution.WorkflowState })
                    .FirstOrDefault(),
                HasReport = reports.Any(report => report.WorkflowExecutionId == turn.Conversation.SubjectId
                    && report.OrganizationId == turn.Conversation.OrganizationId),
                IsMember = memberships.Any(membership => membership.UserId == turn.UserId
                    && membership.OrganizationId == turn.Conversation.OrganizationId
                    && membership.IsActive
                    && membership.Organization.IsActive),
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (found is null)
        {
            return new TurnAccess(null, ReportAgentToolErrors.TurnClosed);
        }

        bool matches = found.ConversationId == caller.ConversationId
            && found.UserId == caller.UserId
            && found.SubjectId == caller.ExecutionId
            && found.Purpose == ReportAgentConversation.PURPOSE
            && found.Purpose == caller.Purpose;
        if (!matches)
        {
            return new TurnAccess(null, ReportAgentToolErrors.TurnClosed);
        }

        bool running = found.StopRequestedAt is null
            && (found.Status == AgentConversationTurnStatus.Running
                || (found.Status == AgentConversationTurnStatus.Queued && found.DispatchedAt is not null));
        if (!running)
        {
            return new TurnAccess(found.ConversationOrganizationId, ReportAgentToolErrors.TurnClosed);
        }

        if (found.Run is null || found.Run.OrganizationId != found.ConversationOrganizationId
            || !WorkflowExecution.CompletedStates.Contains(found.Run.WorkflowState)
            || !found.HasReport
            || await _reportContent.RefusalAsync(found.Run.OrganizationId, caller.ExecutionId, cancellationToken) is not null)
        {
            return new TurnAccess(found.ConversationOrganizationId, ReportAgentToolErrors.ReportUnavailable);
        }

        return found.IsMember
            ? new TurnAccess(found.Run.OrganizationId, null)
            : new TurnAccess(found.Run.OrganizationId, ReportAgentToolErrors.AccessEnded);
    }

    /// <summary>
    /// The call's place under the limits, taken while the organization's lock is held: the turn's
    /// and the organization's counts, then the call's audit row, pending, or with the refusal as
    /// its outcome. A pending call counts as a call the tool carried out until it ends. A refused
    /// call counts toward its turn's calls only, except a lookup that asked its outside service,
    /// which counts as carried out whatever the service answered. Over the tool's own per-turn limit the call still
    /// runs, to answer a repeat with the item it recorded, and any other call is refused then.
    /// </summary>
    private async Task<Place> TakePlaceAsync(ReportAgentToolCall audit, CancellationToken cancellationToken)
    {
        (Error? refusal, Error? refuseNew) = await LimitAsync(audit, cancellationToken);
        audit.Outcome = refusal is Error refused ? Outcome(refused) : ReportAgentToolCall.PENDING;
        await AddAsync(audit, cancellationToken);
        return new Place(refusal, refuseNew);
    }

    private async Task<(Error? Refusal, Error? RefuseNew)> LimitAsync(ReportAgentToolCall audit, CancellationToken cancellationToken)
    {
        string turnId = audit.TurnId;
        string organizationId = audit.OrganizationId;
        string tool = audit.Tool;
        DateTime since = audit.CalledAt - _rateWindow;
        // A lookup that asked its outside service counts whatever the service answered: a ticker it did not know,
        // a refused key, an error or a timeout each spent a call of the service. Written out, not as a list's
        // Contains, so SQL Server takes it inside the aggregate.
        var counted = await _userData.Repository<ReportAgentToolCall>()
            .GetAll()
            .AsNoTracking()
            .Where(call => call.TurnId == turnId || (call.OrganizationId == organizationId && call.CalledAt >= since))
            .GroupBy(static _ => 1)
            .Select(group => new
            {
                TurnCalls = group.Count(call => call.TurnId == turnId),
                TurnToolTaken = group.Count(call => call.TurnId == turnId && call.Tool == tool
                    && ((call.Outcome == ReportAgentToolCall.OK && !call.Repeated) || call.Outcome == ReportAgentToolCall.PENDING
                        || ((call.Tool == ReportAgentTools.FX_RATE || call.Tool == ReportAgentTools.MARKET_DATA)
                            && (call.Outcome == ReportLookupErrors.TICKER_NOT_FOUND || call.Outcome == ReportLookupErrors.KEY_REFUSED
                                || call.Outcome == ReportLookupErrors.SOURCE_UNAVAILABLE || call.Outcome == ReportAgentToolCall.FAILED)))),
                OrganizationCalls = group.Count(call => call.OrganizationId == organizationId && call.CalledAt >= since
                    && (call.Outcome == ReportAgentToolCall.OK || call.Outcome == ReportAgentToolCall.PENDING
                        || ((call.Tool == ReportAgentTools.FX_RATE || call.Tool == ReportAgentTools.MARKET_DATA)
                            && (call.Outcome == ReportLookupErrors.TICKER_NOT_FOUND || call.Outcome == ReportLookupErrors.KEY_REFUSED
                                || call.Outcome == ReportLookupErrors.SOURCE_UNAVAILABLE || call.Outcome == ReportAgentToolCall.FAILED)))),
                OrganizationToolCalls = group.Count(call => call.OrganizationId == organizationId && call.CalledAt >= since && call.Tool == tool
                    && (call.Outcome == ReportAgentToolCall.OK || call.Outcome == ReportAgentToolCall.PENDING
                        || ((call.Tool == ReportAgentTools.FX_RATE || call.Tool == ReportAgentTools.MARKET_DATA)
                            && (call.Outcome == ReportLookupErrors.TICKER_NOT_FOUND || call.Outcome == ReportLookupErrors.KEY_REFUSED
                                || call.Outcome == ReportLookupErrors.SOURCE_UNAVAILABLE || call.Outcome == ReportAgentToolCall.FAILED)))),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (counted is null)
        {
            return (null, null);
        }

        if (counted.TurnCalls >= ReportAgentToolLimits.CALLS_PER_TURN)
        {
            return (ReportAgentToolErrors.BudgetUsed(ReportAgentToolLimits.CALLS_PER_TURN, "tool calls"), null);
        }

        if (counted.OrganizationCalls >= ReportAgentToolLimits.CALLS_PER_ORGANIZATION_PER_MINUTE)
        {
            return (ReportAgentToolErrors.RateLimited(ReportAgentToolLimits.CALLS_PER_ORGANIZATION_PER_MINUTE, "tool calls"), null);
        }

        bool limitedPerTurn = ReportAgentToolLimits.PerTurn.TryGetValue(tool, out (int Limit, string What) perTurn);
        if (ReportAgentToolLimits.PerOrganizationPerMinute.TryGetValue(tool, out int perMinute) && counted.OrganizationToolCalls >= perMinute)
        {
            return (ReportAgentToolErrors.RateLimited(perMinute, limitedPerTurn ? perTurn.What : tool), null);
        }

        return limitedPerTurn && counted.TurnToolTaken >= perTurn.Limit
            ? (null, ReportAgentToolErrors.BudgetUsed(perTurn.Limit, perTurn.What))
            : (null, null);
    }

    /// <summary>
    /// Runs the tool on a call that holds its place, and sets its audit row's outcome, even when the
    /// tool throws. The outcome is written without the request's token: a request cancelled after
    /// the tool recorded its proposal (the runtime's tool timeout) still leaves the row as it ended.
    /// </summary>
    private async Task<ReportAgentToolAnswer> RunAsync(
        ReportAgentToolCaller caller,
        string organizationId,
        ToolArguments proposal,
        Error? refuseNew,
        ReportAgentToolCall audit,
        long started,
        CancellationToken cancellationToken)
    {
        ReportAgentToolAnswer answer;
        try
        {
            answer = await ProposeAsync(caller, organizationId, proposal, refuseNew, audit, cancellationToken);
        }
        catch
        {
            audit.Outcome = ReportAgentToolCall.FAILED;
            audit.DurationMs = ElapsedMs(started);
            await SettleAsync(audit);
            throw;
        }

        audit.DurationMs = ElapsedMs(started);
        await SettleAsync(audit);
        return answer;
    }

    private async Task AddAsync(ReportAgentToolCall audit, CancellationToken cancellationToken)
    {
        _userData.ClearChangeTracker();
        _userData.Repository<ReportAgentToolCall>().Add(audit);
        _ = await _userData.CompleteAsync(cancellationToken);
        _userData.ClearChangeTracker();
    }

    private Task<int> SettleAsync(ReportAgentToolCall audit)
    {
        _userData.ClearChangeTracker();
        return _userData.Repository<ReportAgentToolCall>()
            .GetAll()
            .Where(call => call.Id == audit.Id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(call => call.Outcome, audit.Outcome)
                    .SetProperty(call => call.Repeated, audit.Repeated)
                    .SetProperty(call => call.ArgumentsSha256, audit.ArgumentsSha256)
                    .SetProperty(call => call.ProposalItemId, audit.ProposalItemId)
                    .SetProperty(call => call.DurationMs, audit.DurationMs),
                CancellationToken.None);
    }

    private async Task<ReportAgentToolAnswer> ProposeAsync(
        ReportAgentToolCaller caller,
        string organizationId,
        ToolArguments proposal,
        Error? refuseNew,
        ReportAgentToolCall audit,
        CancellationToken cancellationToken)
    {
        if (proposal is FxRateArguments or MarketDataArguments)
        {
            return await LookUpAsync(caller, organizationId, proposal, refuseNew, audit, cancellationToken);
        }

        ErrorOr<Recorded> recorded = proposal switch
        {
            ProposeParagraphEditArguments paragraph => (await _sender.Send(
                new ProposeParagraphEditCommand(
                    organizationId,
                    caller.ExecutionId,
                    caller.TurnId,
                    paragraph.ParagraphId,
                    paragraph.BaseSha256,
                    paragraph.NewText,
                    paragraph.Explanation,
                    paragraph.Sources?.Select(static source => new ProposedFigureSource(source.Figure, source.From, source.Document, source.Page)).ToList(),
                    refuseNew),
                cancellationToken)).Then(static result => new Recorded(result.ItemId, result.Message, result.ArgumentsSha256, result.Repeated)),
            ProposeWorkbookEditArguments workbook => (await _sender.Send(
                new ProposeWorkbookEditCommand(
                    organizationId,
                    caller.ExecutionId,
                    caller.TurnId,
                    workbook.WorkbookId,
                    workbook.BaseSha256,
                    workbook.OutPath,
                    workbook.Cells,
                    workbook.Explanation,
                    workbook.ParagraphIds,
                    refuseNew,
                    workbook.WithdrawnCells),
                cancellationToken)).Then(static result => new Recorded(result.ItemId, result.Message, result.ArgumentsSha256, result.Repeated)),
            _ => throw new InvalidOperationException("A tool's arguments have no command."),
        };
        if (recorded.IsError)
        {
            return Refusal(audit, recorded.FirstError);
        }

        audit.Outcome = ReportAgentToolCall.OK;
        audit.Repeated = recorded.Value.Repeated;
        audit.ArgumentsSha256 = recorded.Value.ArgumentsSha256;
        audit.ProposalItemId = recorded.Value.ItemId;
        return new ReportAgentToolAnswer(recorded.Value.Message, IsError: false);
    }

    /// <summary>Answers <c>fx_rate</c> or <c>market_data</c>, which record nothing but their audit row.</summary>
    private async Task<ReportAgentToolAnswer> LookUpAsync(
        ReportAgentToolCaller caller,
        string organizationId,
        ToolArguments lookup,
        Error? refuseNew,
        ReportAgentToolCall audit,
        CancellationToken cancellationToken)
    {
        ErrorOr<string> answered = lookup switch
        {
            FxRateArguments rate => await _sender.Send(
                new LookUpExchangeRateQuery(organizationId, caller.ExecutionId, rate.From, rate.To, rate.Date, refuseNew),
                cancellationToken),
            MarketDataArguments market => await _sender.Send(
                new LookUpMarketDataQuery(organizationId, market.Ticker, market.Kind, market.Period, market.Periods, refuseNew),
                cancellationToken),
            _ => throw new InvalidOperationException("A lookup's arguments have no query."),
        };
        if (answered.IsError)
        {
            return Refusal(audit, answered.FirstError);
        }

        audit.Outcome = ReportAgentToolCall.OK;
        return new ReportAgentToolAnswer(answered.Value, IsError: false);
    }

    private static ReportAgentToolAnswer Refusal(ReportAgentToolCall audit, Error error)
    {
        audit.Outcome = Outcome(error);
        return new ReportAgentToolAnswer(error.Description, IsError: true);
    }

    private static string Outcome(Error error)
    {
        return error.Code.Length <= ReportAgentToolCall.OUTCOME_MAX_LENGTH ? error.Code : error.Code[..ReportAgentToolCall.OUTCOME_MAX_LENGTH];
    }

    private static int ElapsedMs(long started)
    {
        return (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private static T? Parse<T>(JsonElement? arguments)
        where T : class
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } value)
        {
            return null;
        }

        try
        {
            return value.Deserialize<T>(_strict);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record TurnAccess(string? OrganizationId, Error? Refusal);

    /// <param name="Refusal">The limit the call is over, which its audit row already records; null when it holds a place.</param>
    /// <param name="RefuseNew">The refusal for anything but a repeat, when the turn has used the tool's own limit.</param>
    private sealed record Place(Error? Refusal, Error? RefuseNew);

    /// <summary>A tool's parsed arguments, which name in the audit row what the call is about.</summary>
    private abstract record ToolArguments
    {
        public abstract void Describe(ReportAgentToolCall audit);
    }

    /// <summary>The arguments of <c>propose_paragraph_edit</c>, with the JSON shape its schema gives.</summary>
    private sealed record ProposeParagraphEditArguments(
        string ParagraphId,
        string BaseSha256,
        string NewText,
        string Explanation,
        IReadOnlyList<FigureSourceArgument>? Sources = null) : ToolArguments
    {
        public override void Describe(ReportAgentToolCall audit)
        {
            audit.ParagraphId = ReportAgentTools.IsParagraphId(ParagraphId) ? ParagraphId : null;
            audit.BaseSha256 = ReportAgentTools.IsSha256(BaseSha256) ? BaseSha256 : null;
        }
    }

    /// <summary>The arguments of <c>propose_workbook_edit</c>, with the JSON shape its schema gives.</summary>
    private sealed record ProposeWorkbookEditArguments(
        string WorkbookId,
        string BaseSha256,
        string OutPath,
        IReadOnlyList<string> Cells,
        string Explanation,
        IReadOnlyList<string>? ParagraphIds = null,
        IReadOnlyList<string>? WithdrawnCells = null) : ToolArguments
    {
        public override void Describe(ReportAgentToolCall audit)
        {
            audit.WorkbookId = ReportAgentTools.IsWorkbookId(WorkbookId) ? WorkbookId : null;
            audit.BaseSha256 = ReportAgentTools.IsSha256(BaseSha256) ? BaseSha256 : null;
        }
    }

    /// <summary>The arguments of <c>fx_rate</c>, with the JSON shape its schema gives.</summary>
    private sealed record FxRateArguments(string From, string To, string Date) : ToolArguments
    {
        public override void Describe(ReportAgentToolCall audit)
        {
            audit.FromCurrency = ReportAgentTools.IsCurrencyShape(From) ? From : null;
            audit.ToCurrency = ReportAgentTools.IsCurrencyShape(To) ? To : null;
            audit.RateDate = ReportAgentTools.DateOf(Date);
        }
    }

    /// <summary>The arguments of <c>market_data</c>, with the JSON shape its schema gives.</summary>
    private sealed record MarketDataArguments(string Ticker, string Kind, string? Period = null, int? Periods = null) : ToolArguments
    {
        public override void Describe(ReportAgentToolCall audit)
        {
            audit.Ticker = ReportAgentTools.IsTicker(Ticker) ? Ticker : null;
            audit.Kind = ReportAgentTools.MarketDataKinds.ContainsKey(Kind) ? Kind : null;
        }
    }

    private sealed record Recorded(string ItemId, string Message, string ArgumentsSha256, bool Repeated);

    private sealed record FigureSourceArgument(string Figure, string From, string? Document = null, int? Page = null);
}

/// <summary>Who a call is for, as the checked token names it.</summary>
public sealed record ReportAgentToolCaller(string UserId, string ExecutionId, string ConversationId, string TurnId, string Purpose);

/// <param name="Text">What Inia reads: the tool's answer, or a refusal written <c>CODE: problem. Next step.</c></param>
/// <param name="IsError">True for a refusal.</param>
public sealed record ReportAgentToolAnswer(string Text, bool IsError);
