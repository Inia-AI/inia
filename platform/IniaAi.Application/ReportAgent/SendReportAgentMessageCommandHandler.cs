using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Core.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Records a message as the next turn of one of the sender's conversations about the report. Anyone
/// who may read the report may send, to a conversation of their own only. Refused while Inia is
/// off, while the run has not completed, and while another message of any of the sender's
/// conversations about the report waits or runs. A message over the deployment's running cap is
/// recorded and waits for a slot. While the conversation has an open set of proposals, its draft,
/// the message's proposals join it, so a conversation keeps one draft and one Accept.
/// </summary>
public sealed class SendReportAgentMessageCommandHandler : IRequestHandler<SendReportAgentMessageCommand, ErrorOr<ReportAgentTurnDto>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;
    private readonly ReportAgentTurnViews _views;
    private readonly ReportAgentSettings _settings;
    private readonly AgentRuntimeSettings _runtime;
    private readonly IniaCapability _inia;
    private readonly RunDocumentStager _documents;

    public SendReportAgentMessageCommandHandler(
        IUserDataUnitOfWork userData,
        IAgentConversationTurns turns,
        ReportAgentTurnViews views,
        IOptions<ReportAgentSettings> settings,
        IOptions<AgentRuntimeSettings> runtime,
        IniaCapability inia,
        RunDocumentStager documents)
    {
        _userData = userData;
        _turns = turns;
        _views = views;
        _settings = settings.Value;
        _runtime = runtime.Value;
        _inia = inia;
        _documents = documents;
    }

    public async Task<ErrorOr<ReportAgentTurnDto>> Handle(SendReportAgentMessageCommand request, CancellationToken cancellationToken)
    {
        if (!_inia.IsOn)
        {
            return ReportAgentErrors.Off;
        }

        WorkflowExecution? execution = await _userData.Repository<WorkflowExecution>()
            .GetAll()
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == request.ExecutionId && row.OrganizationId == request.OrganizationId, cancellationToken);
        if (execution is null || !await ReportAgentReports.ExistsAsync(_userData, request.OrganizationId, request.ExecutionId, cancellationToken))
        {
            return ReportAgentErrors.ReportNotFound;
        }

        if (!execution.HasCompleted())
        {
            return ReportAgentErrors.NotCompleted;
        }

        ErrorOr<ReportAgentPlaceDto?> place = await PlaceAsync(request, cancellationToken);
        if (place.IsError)
        {
            return place.Errors;
        }

        AgentConversation? conversation = await _turns.FindAsync(
            ReportAgentConversation.Scope(request.OrganizationId, request.UserId, request.ExecutionId), request.ConversationId, cancellationToken);
        if (conversation is null)
        {
            return AgentConversationErrors.NotFound;
        }

        string? setId = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.OrganizationId == request.OrganizationId
                && row.WorkflowExecutionId == request.ExecutionId
                && row.ConversationId == conversation.Id
                && row.State == ReportProposalSetState.Open)
            .OrderByDescending(static row => row.CreatedAt)
            .Select(static row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (request.Request.ProposalSetId is string named && !string.Equals(named, setId, StringComparison.Ordinal))
        {
            return ReportAgentErrors.SetNotOpen;
        }

        string turnId = Guid.NewGuid().ToString();
        if (place.Value is not null || setId is not null)
        {
            _userData.Repository<ReportAgentTurn>().Add(new ReportAgentTurn
            {
                TurnId = turnId,
                ConversationId = conversation.Id,
                PlaceJson = place.Value is ReportAgentPlaceDto pointed ? JsonSerializer.Serialize(pointed, JsonSerializerOptions.Web) : null,
                ProposalSetId = setId,
            });
            _ = await _userData.CompleteAsync(cancellationToken);
        }

        ErrorOr<AgentConversationTurn> turn = await _turns.SubmitAsync(
            new AgentConversationSubmission(
                request.OrganizationId,
                request.UserId,
                ReportAgentConversation.PURPOSE,
                conversation.Id,
                request.Request.Message.Trim(),
                AgentRuntimeModels.RuntimeIdFor(_runtime, _settings.Model) ?? _settings.Model,
                ContextRef: null)
            {
                TurnId = turnId,
            },
            cancellationToken);
        if (turn.IsError)
        {
            _ = await _userData.Repository<ReportAgentTurn>().GetAll().Where(row => row.TurnId == turnId).ExecuteDeleteAsync(cancellationToken);
            return turn.Errors;
        }

        return (await _views.ViewsAsync(conversation, [turn.Value], cancellationToken))[0];
    }

    /// <summary>
    /// The place the message points at, checked to be this report's paragraph or a page of a
    /// document the report's reader sees. The page is the file's page, as a citation names it.
    /// </summary>
    private async Task<ErrorOr<ReportAgentPlaceDto?>> PlaceAsync(SendReportAgentMessageCommand request, CancellationToken cancellationToken)
    {
        if (request.Request.Place is not ReportAgentPlaceRequest place)
        {
            return (ReportAgentPlaceDto?)null;
        }

        string quote = place.Quote.Trim();
        if (place.ParagraphId is string paragraphId)
        {
            var paragraph = await _userData.Repository<ReportParagraph>()
                .GetAll(new ReportParagraphByIdSpec(paragraphId, request.ExecutionId, request.OrganizationId))
                .AsNoTracking()
                .Select(static row => new { row.Subtitle, row.Section.Title })
                .SingleOrDefaultAsync(cancellationToken);
            return paragraph is null
                ? ReportAgentErrors.ParagraphNotFound
                : new ReportAgentPlaceDto { ParagraphId = paragraphId, Section = paragraph.Title, Subheading = paragraph.Subtitle, Quote = quote };
        }

        string documentId = place.DocumentId!;
        int page = place.Page!.Value;
        List<RunDocument> documents = await _documents.ReportDocumentsAsync(
            request.OrganizationId, request.ExecutionId, document => document.Id == documentId, cancellationToken) ?? [];
        if (documents.FirstOrDefault(document => document.Id == documentId) is not RunDocument document)
        {
            return ReportAgentErrors.DocumentNotFound;
        }

        return document.Pages.Any(row => row.FilePage == page)
            ? new ReportAgentPlaceDto { DocumentId = documentId, Document = document.Name, Page = page, Quote = quote }
            : ReportAgentErrors.PageNotFound(document.Name, page);
    }
}
