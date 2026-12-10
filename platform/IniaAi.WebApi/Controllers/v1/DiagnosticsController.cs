using ErrorOr;
using IniaAi.AiConnection.Abstractions;
using IniaAi.AiConnection.Common.ChatConnector;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Common.Enums;
using IniaAi.Common.Text;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.WebApi.Contracts.Responses.Diagnostics;
using IniaAi.WebApi.Controllers.v1.Base;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;
using System.IO.Compression;

namespace IniaAi.WebApi.Controllers.v1;

/// <summary>
/// Operator checks of a deployment: today's log files, and one real model call after a deploy.
/// </summary>
[Route("api/v{version:apiVersion}/diagnostics")]
public class DiagnosticsController : ApiController
{
    /// <summary>The fixed message the model check sends. It carries no customer data.</summary>
    public const string MODEL_CHECK_MESSAGE = "Reply with the single word: ready";

    /// <summary>Room for a model that always thinks to think a little and still answer.</summary>
    private const int MODEL_CHECK_MAX_TOKENS = 256;

    private const string MODEL_CHECK_NEXT_STEP = "Check the deployment's model access, then run the check again.";

    private readonly IConfiguration _configuration;
    private readonly IChatConnector _chatConnector;
    private readonly ILogger<DiagnosticsController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticsController"/> class.
    /// </summary>
    /// <param name="requestContext">The request context containing organization and user information.</param>
    /// <param name="configuration">Application configuration instance, used to locate log file settings.</param>
    /// <param name="chatConnector">The deployment's model connection, which the model check calls.</param>
    /// <param name="logger">The logger.</param>
    public DiagnosticsController(
        IRequestContext requestContext,
        IConfiguration configuration,
        IChatConnector chatConnector,
        ILogger<DiagnosticsController> logger)
        : base(requestContext)
    {
        _configuration = configuration;
        _chatConnector = chatConnector;
        _logger = logger;
    }

    /// <summary>
    /// Sends one fixed short message to the deployment's advanced model through its model connection,
    /// to confirm after a deploy that the platform reaches the model. One real, paid model call.
    /// </summary>
    /// <response code="200">The model answered; the body names the connector and model, the tokens and the time.</response>
    /// <response code="401">Authentication is required to access this resource.</response>
    /// <response code="403">The caller is not an Operator or SuperAdmin.</response>
    /// <response code="502">The model call failed; the body gives the provider's reason.</response>
    [HttpPost("model-check")]
    [Authorize(Roles = Roles.OPERATOR_ROLES)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ModelCheckResponse))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status502BadGateway, Type = typeof(ProblemDetails))]
    public async Task<ActionResult<ModelCheckResponse>> CheckModel(CancellationToken cancellationToken)
    {
        string connector = _chatConnector.GetType().Name;
        long started = Stopwatch.GetTimestamp();
        ResponseContentSequence response = await _chatConnector.GetResponseAsync(
            MODEL_CHECK_MESSAGE,
            maxTokens: MODEL_CHECK_MAX_TOKENS,
            shouldUseAdvancedModel: true,
            effort: ModelEffort.Low,
            cancellationToken: cancellationToken);
        long durationMilliseconds = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        string modelId = response.EndpointModelId ?? _chatConnector.GetModelId(shouldUseAdvancedModel: true);
        string answer = response.GetPlainText() ?? string.Empty;
        bool failed = response.OutputTokens == 0 || answer.StartsWith(IChatConnector.ERROR_PREFIX, StringComparison.Ordinal);

        _logger.LogInformation(
            "Model check by user {UserId} of organization {OrganizationId}: {Connector} {ModelId}, {InputTokens} input and {OutputTokens} output tokens in {DurationMilliseconds} ms, failed {Failed}",
            LogSanitizer.ForLog(RequestContext.UserId),
            LogSanitizer.ForLog(RequestContext.OrganizationId),
            connector,
            modelId,
            response.InputTokens,
            response.OutputTokens,
            durationMilliseconds,
            failed);

        if (failed)
        {
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "The model call failed",
                detail: answer.StartsWith(IChatConnector.ERROR_PREFIX, StringComparison.Ordinal)
                    ? $"{modelId} failed: {answer[IChatConnector.ERROR_PREFIX.Length..]} {MODEL_CHECK_NEXT_STEP}"
                    : $"{modelId} gave no answer. {MODEL_CHECK_NEXT_STEP}");
        }

        return Ok(new ModelCheckResponse(connector, modelId, response.InputTokens, response.OutputTokens, durationMilliseconds));
    }

    /// <summary>
    /// Downloads the latest application log file.
    /// </summary>
    /// <remarks>
    /// This endpoint reads the Serilog configuration to determine the log file
    /// path and retrieves the log files for the current day, compressing them
    /// into a ZIP archive and returning it as a file stream.
    /// </remarks>
    /// <returns>The latest log file as a plain text stream or ZIP archive.</returns>
    /// <response code="200">Returns the log file or compressed ZIP stream successfully.</response>
    /// <response code="400">The request is invalid or misconfigured.</response>
    /// <response code="401">Authentication is required to access this resource.</response>
    /// <response code="404">No log files were found based on the Serilog configuration.</response>
    /// <response code="500">An unexpected error occurred while processing the request.</response>
    [HttpGet("logs/download")]
    [Authorize(Roles = Roles.OPERATOR_ROLES)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileStreamResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(List<Error>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(List<Error>))]
    public IActionResult DownloadLog()
    {
        IEnumerable<IConfigurationSection> writeTos = _configuration.GetSection("Serilog:WriteTo").GetChildren();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        foreach (IConfigurationSection writeTo in writeTos)
        {
            if (writeTo["Name"] != "File")
            {
                continue;
            }

            string path = writeTos.FirstOrDefault(w => w["Name"] == "File")?["Args:path"] ?? "logs/log-.log";
            string fileNamePattern = Path.GetFileName(path)?.Replace("log-", "*") ?? "*";
            string logDirectory = Path.GetDirectoryName(path) ?? "logs";

            string todayString = today.ToString("yyyyMMdd");
            var logFiles = Directory.GetFiles(logDirectory, fileNamePattern)
                .Where(file => file.Contains(todayString))
                .ToList();

            if (logFiles.Count == 0)
            {
                return NotFound("No log files found.");
            }

            try
            {
                var zipStream = new MemoryStream();
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
                {
                    foreach (string? logFile in logFiles)
                    {
                        ZipArchiveEntry entry = archive.CreateEntry(Path.GetFileName(logFile));
                        using Stream entryStream = entry.Open();
                        using var fileStream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        fileStream.CopyTo(entryStream);
                    }
                }

                zipStream.Position = 0;
                string zipFileName = $"logs-{todayString}.zip";
                return File(zipStream, "application/zip", zipFileName);
            }
            catch (Exception ex)
            {
                // Log the error if logging is available
                return StatusCode(StatusCodes.Status500InternalServerError, $"Error retrieving log files: {ex.Message}");
            }
        }

        return NotFound("No log file configuration found.");
    }
}
