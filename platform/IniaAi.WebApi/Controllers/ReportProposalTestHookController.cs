using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Text;
using IniaAi.WebApi.Attributes;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using IniaAi.WebApi.Controllers.v1.Base;
using Microsoft.AspNetCore.Mvc;

namespace IniaAi.WebApi.Controllers;

/// <summary>
/// A test hook on a developer machine only: seeds a set of Inia's proposed changes on a completed
/// report with no model call, so Accept, Discard and a stale set can be tried by hand. Any other
/// host answers 404 (<see cref="LocalDevelopmentOnlyAttribute"/>), before any other check.
/// </summary>
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/v{version:apiVersion}/test-hooks/workflow-reports")]
public sealed class ReportProposalTestHookController : ApiController
{
    private readonly ISender _sender;
    private readonly ILogger<ReportProposalTestHookController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReportProposalTestHookController"/> class.
    /// </summary>
    /// <param name="requestContext">The request context containing organization and user information.</param>
    /// <param name="sender">Sends each request to its handler.</param>
    /// <param name="logger">The logger.</param>
    public ReportProposalTestHookController(
        IRequestContext requestContext,
        ISender sender,
        ILogger<ReportProposalTestHookController> logger)
        : base(requestContext)
    {
        _sender = sender;
        _logger = logger;
    }

    /// <summary>Seeds a request to Inia and the set of changes it proposes, with no model call.</summary>
    /// <param name="id">The report's run, which must have completed.</param>
    /// <param name="request">The request's words and the changes.</param>
    /// <returns>The seeded message with its set.</returns>
    [HttpPost("{id}/proposal-sets")]
    [LocalDevelopmentOnly]
    [ReportContent]
    public async Task<IActionResult> SeedProposalSet(string id, [FromBody] SeedReportProposalSetRequest request)
    {
        ErrorOr<ReportAgentTurnDto> result = await _sender.Send(new SeedReportProposalSetCommand(OrganizationId, UserId, id, request));

        _logger.LogInformation(
            "Test hook seeded an Inia set for OrganizationId: {OrganizationId}, WorkflowExecutionId: {WorkflowExecutionId}, Items: {Items}, Workbooks: {Workbooks}, Success: {Success}",
            OrganizationId,
            LogSanitizer.ForLog(id),
            request.Items.Count,
            request.Workbooks.Count,
            result.IsError ? "No" : "Yes");

        return result.Match<IActionResult>(Ok, Problem);
    }
}
