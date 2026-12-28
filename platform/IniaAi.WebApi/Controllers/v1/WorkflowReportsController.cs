using ErrorOr;
using IniaAi.Application.Commands.ReportFeedback.CreateReportFeedback;
using IniaAi.Application.Commands.ReportFeedback.DeleteReportFeedback;
using IniaAi.Application.Commands.ReportFeedback.UpdateReportFeedbackStatus;
using IniaAi.Application.Commands.WorkflowExecutions.ExportWorkflowExecution;
using IniaAi.Application.Commands.WorkflowExecutions.ExportWorkflowExecution.Models;
using IniaAi.Application.Commands.WorkflowReports.DeleteReportParagraph;
using IniaAi.Application.Commands.WorkflowReports.DeleteReportSection;
using IniaAi.Application.Commands.WorkflowReports.UpdateReportParagraph;
using IniaAi.Application.Commands.WorkflowReports.UpdateReportSection;
using IniaAi.Application.Commands.WorkflowReports.DeleteWorkflowReport;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Queries.WorkflowExecutions.GetWorkflowExecution;
using IniaAi.Application.Queries.WorkflowExecutions.ListWorkflowExecutions;
using IniaAi.Application.Queries.ReportFeedback.ListReportFeedback;
using IniaAi.Application.Queries.TokenUsage.GetExecutionCost;
using IniaAi.Application.Queries.WorkflowReports.ListReportDataOutputs;
using IniaAi.Application.Queries.WorkflowReports.ListReportSections;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Text;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.WebApi.Attributes;
using IniaAi.WebApi.Contracts.Requests.ReportFeedback;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using IniaAi.WebApi.Contracts.Responses;
using IniaAi.WebApi.Contracts.Responses.ReportFeedback;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;
using IniaAi.WebApi.Contracts.Responses.WorkflowOutput;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using IniaAi.WebApi.Controllers.v1.Base;
using IniaAi.WebApi.ExampleProviders;
using IniaAi.WebApi.Models.Enums;
using IniaAi.WebApi.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OData.Query;

namespace IniaAi.WebApi.Controllers.v1;

/// <summary>
/// Provides endpoints for managing workflows and launching workflow jobs.
/// </summary>
[Route("api/v{version:apiVersion}/workflow-reports")]
public sealed class WorkflowReportsController : ApiController
{
    private readonly ILogger<WorkflowReportsController> _logger;
    private readonly ISender _sender;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkflowReportsController"/> class.
    /// </summary>
    /// <param name="requestContext">The request context containing organization and user information.</param>
    /// <param name="logger">Logger for recording operational events.</param>
    /// <param name="sender">Sends each request to its handler.</param>
    public WorkflowReportsController(
        IRequestContext requestContext,
        ILogger<WorkflowReportsController> logger,
        ISender sender)
        : base(requestContext)
    {
        _logger = logger;
        _sender = sender;
    }

    /// <summary>
    /// Retrieves a workflow output by its ID.
    /// </summary>
    /// <remarks>
    /// Returns a single workflow execution if found.
    /// Otherwise, returns a 404 error.
    /// </remarks>
    /// <param name="id">The unique identifier of the workflow execution.</param>
    /// <returns>The workflow output if found.</returns>
    /// <response code="200">Workflow execution found and returned successfully.</response>
    /// <response code="400">Invalid request format.</response>
    /// <response code="401">Unauthorized access.</response>
    /// <response code="403">Forbidden request.</response>
    /// <response code="404">Workflow output not found.</response>
    /// <response code="500">Server error occurred while processing the request.</response>
    [HttpGet("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WorkflowExecutionDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetById(string id)
    {
        ErrorOr<WorkflowExecutionDto> result = await _sender.Send(new GetWorkflowExecutionQuery(OrganizationId, UserId, id));

        _logger.LogInformation(
            "Get workflow execution by ID request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Retrieves all available workflow outputs for the current user's organization. (filtered)
    /// </summary>
    /// <remarks>
    /// Supports OData filtering, ordering, and pagination.
    /// <br/><br/>
    /// You can apply OData query parameters like:
    /// <ul>
    /// <li><c>$filter</c> � filter by properties (e.g. <c>type eq 'workflow'</c>)</li>
    /// <li><c>$orderby</c> � sort results (e.g. <c>createdAt desc</c>)</li>
    /// <li><c>$top</c> � limit number of results</li>
    /// <li><c>$count=true</c> � include total count</li>
    /// </ul>
    /// </remarks>
    /// <param name="queryOptions">The OData query options (filter, order, skip, top, etc.).</param>
    /// <returns>A paged and filterable list of workflow outputs with OData metadata.</returns>
    /// <response code="200">Workflow outputs retrieved successfully.</response>
    /// <response code="400">User organization is missing or invalid.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="500">Internal server error occurred.</response>
    [HttpGet]
    [EnableCustomQuery]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ODataPaginatedResponse<WorkflowExecutionSummaryDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ODataPaginatedResponse<WorkflowExecutionSummaryDto>>> Get(ODataQueryOptions<WorkflowExecutionSummaryDto> queryOptions)
    {
        var query = new ListWorkflowExecutionsQuery(OrganizationId, UserId, queryOptions);
        ErrorOr<ODataPaginatedResponse<WorkflowExecutionSummaryDto>> result = await _sender.Send(query);

        _logger.LogInformation(
            "Get workflow executions request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, Query: {Query}, Success: {Success}",
            OrganizationId,
            UserId,
            queryOptions.RawValues,
            result.IsError ? "No" : "Yes");

        return result.Match<ActionResult<ODataPaginatedResponse<WorkflowExecutionSummaryDto>>>(
            pageResult => { return pageResult; },
            error => Problem());
    }

    /// <summary>
    /// Retrieves workflow report elements by execution ID.
    /// </summary>
    /// <remarks>
    /// Returns a list of workflow report elements if found.
    /// Otherwise, returns a 404 error.
    /// </remarks>
    /// <param name="id">The unique identifier of the workflow execution.</param>
    /// <returns>The workflow report elements if found.</returns>
    /// <response code="200">Workflow report elements found and returned successfully.</response>
    /// <response code="400">Invalid request format.</response>
    /// <response code="401">Unauthorized access.</response>
    /// <response code="403">Forbidden request.</response>
    /// <response code="404">Workflow report elements not found.</response>
    /// <response code="500">Server error occurred while processing the request.</response>
    [HttpGet("{id}/elements")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ListResponse<ReportSectionDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetReportSections(string id)
    {
        ErrorOr<List<ReportSectionDto>> result = await _sender.Send(
            new ListReportSectionsQuery(
                id,
                OrganizationId));

        _logger.LogInformation(
            "Get workflow report elements request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(
             value => Ok(new ListResponse<ReportSectionDto>(value)),
             Problem);
    }

    /// <summary>
    /// Retrieves the JSON data outputs a run returned beside its report.
    /// </summary>
    /// <remarks>
    /// Each output is one block's JSON, named by the workflow, returned as a JSON value. Its
    /// citations name the value each cited figure sits in by JSON Pointer. An execution with no
    /// report, or one of another organization, returns an empty list.
    /// </remarks>
    /// <param name="id">The unique identifier of the workflow execution.</param>
    /// <returns>The run's data outputs, ordered by name.</returns>
    /// <response code="200">Data outputs returned.</response>
    /// <response code="400">Invalid request format.</response>
    /// <response code="401">Unauthorized access.</response>
    /// <response code="403">Forbidden request.</response>
    /// <response code="500">Server error occurred while processing the request.</response>
    [HttpGet("{id}/data")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ListResponse<ReportDataOutputDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetReportDataOutputs(string id)
    {
        ErrorOr<List<ReportDataOutputDto>> result = await _sender.Send(
            new ListReportDataOutputsQuery(
                id,
                OrganizationId));

        _logger.LogInformation(
            "Get workflow report data outputs request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(
             value => Ok(new ListResponse<ReportDataOutputDto>(value)),
             Problem);
    }

    /// <summary>
    /// Returns what one report's run cost: the total and a line per block (name, models, tokens,
    /// cost), read from the run's stored usage rows.
    /// </summary>
    /// <remarks>
    /// A super admin reads any report in the organization. The organization's service user reads
    /// the reports it started, so a scripted test run can report its own cost. Any other caller
    /// gets 403, and a report in another organization answers 404.
    /// </remarks>
    /// <param name="id">The unique identifier of the workflow execution.</param>
    /// <returns>The run's cost.</returns>
    /// <response code="200">Cost returned.</response>
    /// <response code="401">Unauthorized access.</response>
    /// <response code="403">The caller may not read this run's cost.</response>
    /// <response code="404">Workflow execution not found.</response>
    [HttpGet("{id}/cost")]
    [RequiresCapability(OrganizationCapabilities.RUN_EVIDENCE)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExecutionCostDto))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    public async Task<IActionResult> GetCost(string id)
    {
        ErrorOr<ExecutionCostDto> result = await _sender.Send(
            new GetExecutionCostQuery(OrganizationId, UserId, id)
            {
                CallerIsSuperAdmin = User.IsInRole(Roles.SUPER_ADMIN),
            });

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Updates the editable fields of a report section.
    /// </summary>
    /// <param name="id">The ID of the workflow execution.</param>
    /// <param name="sectionId">The ID of the report section to update.</param>
    /// <param name="request">The updated section fields.</param>
    /// <returns>No content if the update is successful.</returns>
    /// <response code="204">Successfully updated.</response>
    /// <response code="400">Invalid request body.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not have permission to update.</response>
    /// <response code="404">Report section not found.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpPut("{id}/sections/{sectionId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> UpdateReportSection(string id, string sectionId, [FromBody] UpdateReportSectionRequest request)
    {
        var command = new UpdateReportSectionCommand(OrganizationId, UserId, id, sectionId, request);

        ErrorOr<Success> result = await _sender.Send(command);

        _logger.LogInformation(
            "Update report section request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, SectionId: {SectionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(sectionId),
            result.IsError ? "No" : "Yes");

        return result.Match(
         _ => NoContent(),
         Problem);
    }

    /// <summary>
    /// Updates the editable fields of a report paragraph.
    /// </summary>
    /// <param name="id">The ID of the workflow execution.</param>
    /// <param name="paragraphId">The ID of the report paragraph to update.</param>
    /// <param name="request">The updated paragraph fields.</param>
    /// <returns>No content if the update is successful.</returns>
    /// <response code="204">Successfully updated.</response>
    /// <response code="400">Invalid request body.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not have permission to update.</response>
    /// <response code="404">Report paragraph not found.</response>
    /// <response code="409">The paragraph's content changed since the base the request names; nothing was written.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpPut("{id}/paragraphs/{paragraphId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> UpdateReportParagraph(string id, string paragraphId, [FromBody] UpdateReportParagraphRequest request)
    {
        var command = new UpdateReportParagraphCommand(OrganizationId, UserId, id, paragraphId, request);

        ErrorOr<Success> result = await _sender.Send(command);

        _logger.LogInformation(
            "Update report paragraph request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ParagraphId: {ParagraphId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(paragraphId),
            result.IsError ? "No" : "Yes");

        return result.Match(
         _ => NoContent(),
         Problem);
    }

    /// <summary>
    /// Deletes a report section and its paragraphs.
    /// </summary>
    /// <param name="id">The ID of the workflow execution.</param>
    /// <param name="sectionId">The ID of the report section to delete.</param>
    /// <returns>No content if deletion is successful.</returns>
    /// <response code="204">Deleted successfully.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not have permission to delete.</response>
    /// <response code="404">Report section not found.</response>
    /// <response code="500">Unexpected server error occurred.</response>
    [HttpDelete("{id}/sections/{sectionId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    [SwaggerResponseExample(StatusCodes.Status400BadRequest, typeof(BadRequestErrorExample))]
    [SwaggerResponseExample(StatusCodes.Status404NotFound, typeof(NotFoundErrorExample))]
    public async Task<IActionResult> DeleteReportSection(string id, string sectionId)
    {
        var command = new DeleteReportSectionCommand(OrganizationId, UserId, id, sectionId);

        ErrorOr<Success> result = await _sender.Send(command);

        _logger.LogInformation(
            "Delete report section request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, SectionId: {SectionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(sectionId),
            result.IsError ? "No" : "Yes");

        return result.Match(
         _ => NoContent(),
         Problem);
    }

    /// <summary>
    /// Deletes a report paragraph.
    /// </summary>
    /// <param name="id">The ID of the workflow execution.</param>
    /// <param name="paragraphId">The ID of the report paragraph to delete.</param>
    /// <param name="baseSha256">The paragraph's base from the report read; when set, the delete is refused if the content changed since.</param>
    /// <returns>No content if deletion is successful.</returns>
    /// <response code="204">Deleted successfully.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not have permission to delete.</response>
    /// <response code="404">Report paragraph not found.</response>
    /// <response code="409">The paragraph's content changed since the base the request names; nothing was deleted.</response>
    /// <response code="500">Unexpected server error occurred.</response>
    [HttpDelete("{id}/paragraphs/{paragraphId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    [SwaggerResponseExample(StatusCodes.Status400BadRequest, typeof(BadRequestErrorExample))]
    [SwaggerResponseExample(StatusCodes.Status404NotFound, typeof(NotFoundErrorExample))]
    public async Task<IActionResult> DeleteReportParagraph(string id, string paragraphId, [FromQuery] string? baseSha256 = null)
    {
        var command = new DeleteReportParagraphCommand(OrganizationId, UserId, id, paragraphId, baseSha256);

        ErrorOr<Success> result = await _sender.Send(command);

        _logger.LogInformation(
            "Delete report paragraph request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ParagraphId: {ParagraphId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(paragraphId),
            result.IsError ? "No" : "Yes");

        return result.Match(
         _ => NoContent(),
         Problem);
    }

    /// <summary>
    /// Lists the versions of a report paragraph's text, newest first.
    /// </summary>
    /// <remarks>
    /// Version 1 is the original text, and every hand edit, accepted set, Undo and restore that
    /// changed the text adds the next version. Each says what made it, who and when; the newest is
    /// the current text.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="paragraphId">The paragraph.</param>
    /// <response code="200">The versions, newest first.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The paragraph is not in this report.</response>
    [HttpGet("{id}/paragraphs/{paragraphId}/versions")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ReportParagraphVersionDto>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListReportParagraphVersions(string id, string paragraphId)
    {
        ErrorOr<List<ReportParagraphVersionDto>> result = await _sender.Send(new ListReportParagraphVersionsQuery(OrganizationId, id, paragraphId));

        _logger.LogInformation(
            "Paragraph versions request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ParagraphId: {ParagraphId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(paragraphId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Makes an earlier version of a report paragraph its current text.
    /// </summary>
    /// <remarks>
    /// Writes the version's text back with a restore revision that names the version, so the
    /// restore becomes the newest version and nothing is lost. A citation whose marker the text
    /// brings back comes back too. Another open set of Inia's that changes the paragraph goes stale.
    /// Restoring the text the paragraph already has writes nothing.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="paragraphId">The paragraph.</param>
    /// <param name="number">The version's number, from the paragraph's versions.</param>
    /// <param name="request">Optional: the paragraph's base from the report read, so a newer text is not replaced unseen. An empty body restores without the check.</param>
    /// <response code="204">The version is the current text.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The paragraph is not in this report, or has no such version.</response>
    /// <response code="409">The paragraph's text changed since the base the request names; nothing was written.</response>
    [HttpPost("{id}/paragraphs/{paragraphId}/versions/{number:int}/restore")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RestoreReportParagraphVersion(string id, string paragraphId, int number, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RestoreReportParagraphVersionRequest? request)
    {
        ErrorOr<Success> result = await _sender.Send(new RestoreReportParagraphVersionCommand(OrganizationId, UserId, id, paragraphId, number, request?.BaseSha256));

        _logger.LogInformation(
            "Paragraph version restore request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ParagraphId: {ParagraphId}, Version: {Version}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(paragraphId),
            number,
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }

    /// <summary>
    /// Lists the versions of an output workbook of a report.
    /// </summary>
    /// <remarks>
    /// Name the workbook by any of its versions' files. Version 1 is the workbook the run made, and
    /// each accepted set of Inia's that changed it, each Undo of one and each restore adds the next
    /// version; no version is ever deleted. Each says what made it, who and when, the input cells it
    /// changed from the version before, and its file and Word copy, which the file route downloads.
    /// The newest is the current version, the only one the run's documents and the next workflows hold.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="fileId">A file of the workbook: its current version or an earlier one.</param>
    /// <response code="200">The versions, newest first.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The file is not an output workbook of this report.</response>
    [HttpGet("{id}/workbooks/{fileId}/versions")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ReportWorkbookVersionDto>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListReportWorkbookVersions(string id, string fileId)
    {
        ErrorOr<List<ReportWorkbookVersionDto>> result = await _sender.Send(new ListReportWorkbookVersionsQuery(OrganizationId, id, fileId));

        _logger.LogInformation(
            "Workbook versions request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, FileId: {FileId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(fileId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Shows what differs between two files of an output workbook of a report, as the sheets show it.
    /// </summary>
    /// <remarks>
    /// Compares a version of the workbook with a workbook Inia proposed for that version, or with
    /// another version, and answers a read-only window of each sheet that differs: the rows and
    /// columns around the changed cells with their values as the cells show them, their formulas and
    /// their look. Each changed cell carries its value before. A window holds at most 80 rows and 30
    /// columns, at most 10 sheets have one, and all windows together hold at most a million characters;
    /// what is left out is counted. The files are read when asked for, a few at once, and nothing is
    /// stored.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="fileId">The file before: a version of the workbook.</param>
    /// <param name="changedFileId">The file after: the file of an open draft of Inia's for that version, or another version of the workbook.</param>
    /// <response code="200">The preview.</response>
    /// <response code="400">The two files are the same one, or one is not named.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The first file is not an output workbook of this report, or the second was not made from it.</response>
    /// <response code="409">A file cannot be read as a workbook.</response>
    /// <response code="503">As many previews as the platform prepares at once were still being prepared after a wait of 15 seconds. <c>Retry-After</c> says when to try again.</response>
    [HttpGet("{id}/workbooks/{fileId}/preview")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ReportWorkbookPreviewDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetReportWorkbookPreview(string id, string fileId, [FromQuery] string changedFileId)
    {
        ErrorOr<ReportWorkbookPreviewDto> result = await _sender.Send(new GetReportWorkbookPreviewQuery(OrganizationId, id, fileId, changedFileId), HttpContext.RequestAborted);

        _logger.LogInformation(
            "Workbook preview request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, FileId: {FileId}, ChangedFileId: {ChangedFileId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(fileId),
            LogSanitizer.ForLog(changedFileId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Makes an earlier version of an output workbook of a report current again.
    /// </summary>
    /// <remarks>
    /// The version becomes the workbook's next version, in one transaction: the current version and
    /// its Word copy leave the run's documents, and the restored version and its Word copy come back,
    /// so the next workflows take only the restored file. Nothing is deleted. An open set of Inia's
    /// that changes the workbook goes stale. Restoring the current version writes nothing.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="fileId">A file of the workbook: its current version or an earlier one.</param>
    /// <param name="number">The version's number, from the workbook's versions.</param>
    /// <param name="request">Optional: the version the analyst saw as current, so a newer version is not replaced unseen. An empty body restores without the check.</param>
    /// <response code="204">The version is current.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The file is not an output workbook of this report, or the workbook has no such version.</response>
    /// <response code="409">The workbook got a newer version since the one the request names, or the version can no longer be opened; nothing was written.</response>
    [HttpPost("{id}/workbooks/{fileId}/versions/{number:int}/restore")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RestoreReportWorkbookVersion(string id, string fileId, int number, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RestoreReportWorkbookVersionRequest? request)
    {
        ErrorOr<Success> result = await _sender.Send(new RestoreReportWorkbookVersionCommand(OrganizationId, UserId, id, fileId, number, request?.CurrentVersion));

        _logger.LogInformation(
            "Workbook version restore request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, FileId: {FileId}, Version: {Version}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(fileId),
            number,
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }

    /// <summary>
    /// Deletes a workflow report by ID.
    /// </summary>
    /// <param name="id">The ID of the workflow report to delete.</param>
    /// <returns>No content if deletion is successful.</returns>
    /// <response code="204">Deleted successfully.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not have permission to delete.</response>
    /// <response code="404">Workflow report not found.</response>
    /// <response code="500">Unexpected server error occurred.</response>
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    [SwaggerResponseExample(StatusCodes.Status400BadRequest, typeof(BadRequestErrorExample))]
    [SwaggerResponseExample(StatusCodes.Status404NotFound, typeof(NotFoundErrorExample))]
    public async Task<IActionResult> DeleteById(string id)
    {
        var command = new DeleteWorkflowReportCommand(OrganizationId, UserId, id);

        ErrorOr<Success> result = await _sender.Send(command);

        _logger.LogInformation(
            "Delete workflow report request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            result.IsError ? "No" : "Yes");

        return result.Match(
         _ => NoContent(),
         Problem);
    }

    /// <summary>
    /// Records a reader's feedback on a report. The item belongs to the report as a whole; the
    /// reader's text selection, when any, is kept as quoted text. Any reader of the report may
    /// leave feedback.
    /// </summary>
    /// <param name="reportId">The ID of the workflow execution whose report is being commented on.</param>
    /// <param name="request">The feedback content.</param>
    /// <returns>The created feedback item.</returns>
    /// <response code="201">Feedback recorded.</response>
    /// <response code="400">Invalid request body.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="404">Workflow report not found in the caller's organization.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpPost("{reportId}/feedback")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ReportFeedbackDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> CreateFeedback(string reportId, [FromBody] CreateReportFeedbackRequest request)
    {
        var command = new CreateReportFeedbackCommand(OrganizationId, UserId, reportId, request);

        ErrorOr<ReportFeedbackDto> result = await _sender.Send(command);

        _logger.LogInformation(
            "Create report feedback request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(reportId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(
            created => CreatedAtAction(nameof(ListFeedback), new { reportId }, created),
            Problem);
    }

    /// <summary>
    /// Lists the feedback left on a report. Org-scoped: a reader sees only the items of their own
    /// organization, with the status an editor gave each one.
    /// </summary>
    /// <param name="reportId">The ID of the workflow execution.</param>
    /// <returns>The feedback items on the report, oldest first.</returns>
    /// <response code="200">Feedback items returned.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpGet("{reportId}/feedback")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ListResponse<ReportFeedbackDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> ListFeedback(string reportId)
    {
        ErrorOr<List<ReportFeedbackDto>> result = await _sender.Send(
            new ListReportFeedbackQuery(OrganizationId, UserId, reportId));

        _logger.LogInformation(
            "List report feedback request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(reportId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(
            items => Ok(new ListResponse<ReportFeedbackDto>(items)),
            Problem);
    }

    /// <summary>
    /// Moves a feedback item to a new status. Editor roles only; a dismissal carries its reason.
    /// </summary>
    /// <param name="reportId">The ID of the workflow execution.</param>
    /// <param name="feedbackId">The ID of the feedback item.</param>
    /// <param name="request">The new status and, when dismissing, the reason.</param>
    /// <returns>The updated feedback item.</returns>
    /// <response code="200">Status updated.</response>
    /// <response code="400">Invalid request body, or a dismissal without a reason.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="403">User does not hold an editor role.</response>
    /// <response code="404">Feedback item not found in the caller's organization.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpPatch("{reportId}/feedback/{feedbackId}/status")]
    [Authorize(Roles = Roles.EDITOR_ROLES)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ReportFeedbackDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> UpdateFeedbackStatus(string reportId, string feedbackId, [FromBody] UpdateReportFeedbackStatusRequest request)
    {
        var command = new UpdateReportFeedbackStatusCommand(OrganizationId, UserId, reportId, feedbackId, request);

        ErrorOr<ReportFeedbackDto> result = await _sender.Send(command);

        _logger.LogInformation(
            "Update report feedback status request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, FeedbackId: {FeedbackId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(reportId),
            LogSanitizer.ForLog(feedbackId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Deletes a feedback item for good, whatever its status. Any reader of the report may delete
    /// it. Org-scoped like the list: an item of another organization is not found.
    /// </summary>
    /// <param name="reportId">The ID of the workflow execution.</param>
    /// <param name="feedbackId">The ID of the feedback item.</param>
    /// <returns>No content when the item is deleted.</returns>
    /// <response code="204">Feedback item deleted.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="401">User is unauthorized.</response>
    /// <response code="404">Feedback item not found in the caller's organization.</response>
    /// <response code="500">Unexpected server error.</response>
    [HttpDelete("{reportId}/feedback/{feedbackId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> DeleteFeedback(string reportId, string feedbackId)
    {
        ErrorOr<Deleted> result = await _sender.Send(
            new DeleteReportFeedbackCommand(OrganizationId, UserId, reportId, feedbackId));

        _logger.LogInformation(
            "Delete report feedback request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, FeedbackId: {FeedbackId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(reportId),
            LogSanitizer.ForLog(feedbackId),
            result.IsError ? "No" : "Yes");

        return result.Match(
            _ => NoContent(),
            Problem);
    }

    /// <summary>
    /// Exports a workflow output by ID in the specified format.
    /// </summary>
    /// <remarks>
    /// The formats are <c>Word</c> (.docx) and <c>Markdown</c> (.md). Any other format is refused with 400.
    /// The file is returned with appropriate content headers and streamed directly to the client.
    /// </remarks>
    /// <param name="id">The workflow output ID.</param>
    /// <param name="format">The desired export format.</param>
    /// <returns>The exported document file, or an error response.</returns>
    /// <response code="200">Export successful. Returns the .docx or .md file as a stream.</response>
    /// <response code="400">Bad request. The ID format may be invalid or missing required input.</response>
    /// <response code="401">Unauthorized. The request is missing valid authentication credentials.</response>
    /// <response code="404">Not found. No workflow output was found for the specified ID, or it belongs to another organization.</response>
    /// <response code="500">Internal server error. An unexpected error occurred during export.</response>
    [HttpGet("{id}/export/{format}")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public async Task<IActionResult> Export(string id, ExportFormat format)
    {
        var command = new ExportWorkflowExecutionCommand(
            id,
            (Domain.Enums.ExportFormat)format,
            UserId,
            OrganizationId);

        ErrorOr<WorkflowExecutionExportResult> result = await _sender.Send(command);

        _logger.LogInformation(
            "Export workflow execution request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ExportFormat: {ExportFormat}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            format,
            result.IsError ? "No" : "Yes");

        return result.Match(
            exportResult => File(
                exportResult.Content.BinaryData.ToArray(),
                exportResult.ContentType,
                exportResult.FileName),
            Problem);
    }

    /// <summary>
    /// Lists the caller's conversations with Inia about the report.
    /// </summary>
    /// <remarks>
    /// Newest first, each with its first message, how many messages it holds, when it started and
    /// whether a message of it waits or runs. Only the caller's own conversations are listed:
    /// nobody else reads them, an admin included. Empty before the caller's first conversation.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <returns>The caller's conversations.</returns>
    /// <response code="200">The conversations; empty when there are none.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The report does not exist in the caller's organization.</response>
    [HttpGet("{id}/conversations")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ReportAgentConversationSummaryDto>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListReportAgentConversations(string id)
    {
        ErrorOr<List<ReportAgentConversationSummaryDto>> result = await _sender.Send(new ListReportAgentConversationsQuery(OrganizationId, UserId, id));
        LogIniaRequest("conversations", id, null, result.IsError);
        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Starts a new conversation with Inia about the report.
    /// </summary>
    /// <remarks>
    /// Opens a new, empty conversation for the caller and returns it; when their newest has no
    /// message yet, returns that one instead. Every conversation they already hold stays, and they
    /// can go back to it and continue it.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <returns>The new conversation.</returns>
    /// <response code="201">The new conversation, or the newest when it has no message yet.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The report does not exist in the caller's organization.</response>
    /// <response code="409">A message of any of the caller's conversations about the report waits or runs.</response>
    [HttpPost("{id}/conversations")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ReportAgentConversationSummaryDto))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartReportAgentConversation(string id)
    {
        ErrorOr<ReportAgentConversationSummaryDto> result = await _sender.Send(new StartReportAgentConversationCommand(OrganizationId, UserId, id));
        LogIniaRequest("new conversation", id, null, result.IsError);
        return result.Match<IActionResult>(conversation => StatusCode(StatusCodes.Status201Created, conversation), Problem);
    }

    /// <summary>
    /// Retrieves one of the caller's conversations with Inia about the report.
    /// </summary>
    /// <remarks>
    /// Every message in order, with how it stands or how it ended (completed, failed, cancelled,
    /// stopped at its spending or time limit, or refused) with a plain reason, Inia's answer with
    /// no link, image or HTML, its page citations, the step Inia is on or took last, and, once it
    /// settled, the set of changes Inia proposed: each change's section, subheading, text before
    /// and after, explanation and sources, and the set's state with the reason it went stale. Empty
    /// before its first message. Readable while Inia is off.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="conversationId">The conversation, one of the caller's about this report.</param>
    /// <returns>The conversation.</returns>
    /// <response code="200">The conversation.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The report does not exist in the caller's organization, or the conversation is not one of the caller's about it.</response>
    [HttpGet("{id}/conversations/{conversationId}")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ReportAgentConversationDto))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetReportAgentConversation(string id, string conversationId)
    {
        ErrorOr<ReportAgentConversationDto> result = await _sender.Send(new GetReportAgentConversationQuery(OrganizationId, UserId, id, conversationId));
        LogIniaRequest("conversation", id, conversationId, result.IsError);
        return result.Match<IActionResult>(Ok, Problem);
    }

    /// <summary>
    /// Asks Inia about a completed report.
    /// </summary>
    /// <remarks>
    /// The message becomes the next turn of the named conversation, one of the caller's about the
    /// report, which nobody else reads. Inia reads the report and the run's documents, read only,
    /// with no internet, and answers with page citations. The answer arrives on the conversation
    /// route. A message may point at a paragraph of the report or a page of one of the run's
    /// documents, with the words the analyst selected there. A message sent while the
    /// deployment's running messages are at their cap is recorded and waits for a slot. A message
    /// is refused, with the cap and when it resets, while the organization's spend today or this
    /// month, counting each waiting or running message at its per-message ceiling, leaves no room
    /// for one more. A message may name an earlier request's open set of proposed changes in the
    /// same conversation, so the changes it brings join that set and the request keeps one Accept.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="conversationId">The conversation, one of the caller's about this report.</param>
    /// <param name="request">The message and the place it points at.</param>
    /// <returns>The recorded message.</returns>
    /// <response code="202">The message is recorded and runs, or waits for a slot.</response>
    /// <response code="400">The message is empty or too long, the place is not in this report, or the named set is not open.</response>
    /// <response code="403">Inia is off on this deployment, or the report's content is hidden.</response>
    /// <response code="404">The report does not exist in the caller's organization, or the conversation is not one of the caller's about it.</response>
    /// <response code="409">The run has not completed, a message of any of the caller's conversations about the report waits or runs, or the organization's Inia spend is at its daily or monthly cap.</response>
    [HttpPost("{id}/conversations/{conversationId}/messages")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status202Accepted, Type = typeof(ReportAgentTurnDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendReportAgentMessage(string id, string conversationId, [FromBody] SendReportAgentMessageRequest request)
    {
        ErrorOr<ReportAgentTurnDto> result = await _sender.Send(new SendReportAgentMessageCommand(OrganizationId, UserId, id, conversationId, request));
        LogIniaRequest("message", id, conversationId, result.IsError);
        return result.Match<IActionResult>(turn => StatusCode(StatusCodes.Status202Accepted, turn), Problem);
    }

    /// <summary>
    /// Stops a message to Inia that waits or runs.
    /// </summary>
    /// <remarks>
    /// The caller stops their own message in one of their conversations about the report. What the
    /// message spent so far is recorded. A message that already ended is left as it is.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="conversationId">The conversation, one of the caller's about this report.</param>
    /// <param name="messageId">The message.</param>
    /// <response code="204">The message is stopped, or had already ended.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The message is not one of the caller's in that conversation about this report.</response>
    /// <response code="409">The message runs on another server, and this one has no agent runtime to stop it with.</response>
    [HttpPost("{id}/conversations/{conversationId}/messages/{messageId}/cancel")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelReportAgentMessage(string id, string conversationId, string messageId)
    {
        ErrorOr<Success> result = await _sender.Send(new CancelReportAgentMessageCommand(OrganizationId, UserId, id, conversationId, messageId));
        LogIniaRequest("cancel", id, conversationId, result.IsError, messageId);
        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }

    private void LogIniaRequest(string request, string executionId, string? conversationId, bool failed, string? messageId = null)
    {
        _logger.LogInformation(
            "Inia {Request} request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, ConversationId: {ConversationId}, MessageId: {MessageId}, Success: {Success}",
            request,
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(executionId),
            LogSanitizer.ForLog(conversationId),
            LogSanitizer.ForLog(messageId),
            failed ? "No" : "Yes");
    }

    /// <summary>
    /// Accepts a set of Inia's proposed changes whole.
    /// </summary>
    /// <remarks>
    /// Send the set's version from the conversation. Every change is checked again against the
    /// report as it is now and written in one transaction, with a revision of each paragraph that
    /// records the request, Inia's explanation and the set as the analyst saw it; or nothing is
    /// written. Another open set that changes one of the same paragraphs goes stale. Accepting the
    /// same version again writes nothing and succeeds. A set with a headline warning needs
    /// <c>confirmed</c>. The Word export holds the new text at once. A workbook change makes the
    /// checked file the workbook's next version in the same transaction: the replaced version and its
    /// Word copy leave the run's documents, a new Word copy is made when the run made one, and the
    /// next workflows take only the new file. Only the analyst who sent the request that made the set
    /// may accept it.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="setId">The set, from the conversation.</param>
    /// <param name="request">The version the analyst saw, and the confirmation of a headline warning.</param>
    /// <response code="204">Every change is written, or was already.</response>
    /// <response code="400">No version, or the set has a headline warning and the request does not confirm it.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The set is not one of this report's, or another analyst sent the request that made it.</response>
    /// <response code="409">The report or the set changed since this was proposed, the set was discarded, or Inia is still working on it; nothing was written.</response>
    [HttpPost("{id}/proposal-sets/{setId}/accept")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AcceptReportProposalSet(string id, string setId, [FromBody] AcceptReportProposalSetRequest request)
    {
        ErrorOr<Success> result = await _sender.Send(new AcceptReportProposalSetCommand(OrganizationId, UserId, id, setId, request));

        _logger.LogInformation(
            "Inia set accept request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, SetId: {SetId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(setId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }

    /// <summary>
    /// Discards a set of Inia's proposed changes.
    /// </summary>
    /// <remarks>
    /// Closes an open or stale set and writes nothing to the report. Discarding a discarded set
    /// again succeeds. Only the analyst who sent the request that made the set may discard it.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="setId">The set, from the conversation.</param>
    /// <response code="204">The set is discarded, or already was.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The set is not one of this report's, or another analyst sent the request that made it.</response>
    /// <response code="409">The set was already accepted.</response>
    [HttpPost("{id}/proposal-sets/{setId}/discard")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DiscardReportProposalSet(string id, string setId)
    {
        ErrorOr<Success> result = await _sender.Send(new DiscardReportProposalSetCommand(OrganizationId, UserId, id, setId));

        _logger.LogInformation(
            "Inia set discard request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, SetId: {SetId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(setId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }

    /// <summary>
    /// Undoes an accepted set of Inia's proposed changes.
    /// </summary>
    /// <remarks>
    /// Writes back each paragraph's text from before the Accept, in one transaction, with a restore
    /// revision of each paragraph; no revision is deleted. Refused, writing nothing, when a paragraph
    /// changed after the Accept; the refusal names it by section and subheading. Another open set
    /// that changes one of the same paragraphs goes stale. A workbook the set changed gets the version
    /// before the Accept back as its next version; refused when the workbook got a newer version
    /// since. Undoing a restored set again succeeds. Only the analyst who sent the request that made
    /// the set may undo it.
    /// </remarks>
    /// <param name="id">The report's run.</param>
    /// <param name="setId">The set, from the conversation.</param>
    /// <response code="204">Every paragraph is back as it was before the Accept, or already was.</response>
    /// <response code="403">The report's content is hidden.</response>
    /// <response code="404">The set is not one of this report's, or another analyst sent the request that made it.</response>
    /// <response code="409">The set was not accepted, or a paragraph or workbook changed after the Accept; nothing was written.</response>
    [HttpPost("{id}/proposal-sets/{setId}/restore")]
    [ReportContent]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RestoreReportProposalSet(string id, string setId)
    {
        ErrorOr<Success> result = await _sender.Send(new RestoreReportProposalSetCommand(OrganizationId, UserId, id, setId));

        _logger.LogInformation(
            "Inia set restore request processed for OrganizationId: {OrganizationId}, UserId: {UserId}, WorkflowExecutionId: {WorkflowExecutionId}, SetId: {SetId}, Success: {Success}",
            OrganizationId,
            UserId,
            LogSanitizer.ForLog(id),
            LogSanitizer.ForLog(setId),
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(_ => NoContent(), Problem);
    }
}
