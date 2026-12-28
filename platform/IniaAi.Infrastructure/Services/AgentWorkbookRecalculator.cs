using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using Microsoft.Extensions.Logging;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The client of the runtime's <c>POST /v1/recalc</c>. Every answer other than a recalculation the
/// runtime ran is <see cref="WorkbookRecalculation.Unavailable"/>: the runtime's own
/// <c>unavailable</c> outcome, a <c>404</c> from a runtime without the route, a refusal, a reply
/// it cannot read, a connection failure and its own timeout. The HttpClient arrives configured
/// with the runtime's base address, bearer token and a timeout above the runtime's deadline.
/// Logs carry counts and reasons only.
/// </summary>
public sealed class AgentWorkbookRecalculator : IAgentWorkbookRecalculator
{
    public const string RECALC_PATH = "v1/recalc";

    /// <summary>Above the runtime's own route deadline: its 60-second recalculation, its 20-second admission wait and its handler budget.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(150);

    private const string XLSX = "xlsx";
    private const string XLSM = "xlsm";
    private const string OUTCOME = "outcome";
    private const string RECALCULATED = "recalculated";
    private const string UNAVAILABLE = "unavailable";
    private const string REASON = "reason";
    private const string ERROR = "error";
    private const string CELL = "cell";
    private const string FORMAT = "format";
    private const string VALUE = "value";
    private const string BEFORE = "before";
    private const string AFTER = "after";
    private const string STORED = "stored";
    private const string FORMULA = "formula";
    private const string CHANGED = "changed";
    private const string CHANGES = "changes";
    private const string NEW_ERRORS = "newErrors";
    private const string UNCALCULATED = "uncalculated";
    private const string UNCALCULATED_CELLS = "uncalculatedCells";
    private const string CALCULATED = "calculated";
    private const string WATCHED = "watched";
    private const string VOLATILE = "volatile";
    private const string VOLATILE_CELLS = "volatileCells";
    private const string VOLATILE_CHANGED = "volatileChanged";
    private const string VOLATILE_CHANGES = "volatileChanges";
    private const string UNCONFIRMED = "unconfirmed";
    private const string UNCONFIRMED_CELLS = "unconfirmedCells";
    private const string CELLS = "cells";
    private const string COUNT = "count";
    private const string CLOCK = "clock";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly ILogger<AgentWorkbookRecalculator> _logger;

    public AgentWorkbookRecalculator(HttpClient http, ILogger<AgentWorkbookRecalculator> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<WorkbookRecalculation> RecalculateAsync(ReadOnlyMemory<byte> original, ReadOnlyMemory<byte> edited, bool macroEnabled, IReadOnlyList<string> watch, CancellationToken cancellationToken)
    {
        var body = new RecalcRequest(Workbook(original), Workbook(edited), macroEnabled ? XLSM : XLSX, [.. watch.Distinct(StringComparer.Ordinal).Take(IAgentWorkbookRecalculator.MAX_WATCHED)]);
        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync(RECALC_PATH, body, _json, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("The final recalculation could not reach the agent runtime: {Error}", exception.GetType().Name);
            return WorkbookRecalculation.Unavailable(WorkbookRecalculationReasons.UNREACHABLE);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogWarning("The agent runtime does not serve the final recalculation");
                return WorkbookRecalculation.Unavailable(WorkbookRecalculationReasons.NOT_SERVED);
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("The agent runtime refused the final recalculation with status {Status}", (int)response.StatusCode);
                return WorkbookRecalculation.Unavailable(WorkbookRecalculationReasons.REFUSED);
            }

            try
            {
                using JsonDocument reply = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                WorkbookRecalculation recalculation = Read(reply.RootElement);
                if (recalculation.Recalculated)
                {
                    _logger.LogInformation(
                        "Final recalculation: {Changed} moved result(s), {VolatileChanged} moved volatile result(s), {Errors} new error(s), {Uncalculated} cell(s) not calculated, {Unconfirmed} cell(s) not confirmed",
                        recalculation.ChangedCount, recalculation.VolatileChangedCount, recalculation.NewErrors.Count, recalculation.UncalculatedCount, recalculation.UnconfirmedCount);
                }
                else
                {
                    _logger.LogWarning("Final recalculation unavailable: {Reason}", recalculation.UnavailableReason);
                }

                return recalculation;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                _logger.LogWarning("The agent runtime's final recalculation reply could not be read: {Error}", exception.GetType().Name);
                return WorkbookRecalculation.Unavailable(WorkbookRecalculationReasons.INVALID_REPLY);
            }
        }
    }

    private static RecalcWorkbook Workbook(ReadOnlyMemory<byte> bytes)
    {
        return new RecalcWorkbook(Convert.ToHexStringLower(SHA256.HashData(bytes.Span)), Convert.ToBase64String(bytes.Span));
    }

    private static WorkbookRecalculation Read(JsonElement reply)
    {
        string? outcome = reply.GetProperty(OUTCOME).GetString();
        if (outcome == UNAVAILABLE)
        {
            string reason = reply.TryGetProperty(REASON, out JsonElement given) && given.GetString() is { Length: > 0 } text
                ? text
                : WorkbookRecalculationReasons.ENGINE_FAILED;
            return WorkbookRecalculation.Unavailable(reason);
        }

        if (outcome != RECALCULATED)
        {
            throw new FormatException();
        }

        return new WorkbookRecalculation
        {
            Recalculated = true,
            ChangedCount = reply.GetProperty(CHANGED).GetInt32(),
            Changes = [.. reply.GetProperty(CHANGES).EnumerateArray().Select(Change)],
            NewErrors = [.. reply.GetProperty(NEW_ERRORS).EnumerateArray().Select(static error => new RecalculatedError(
                Text(error, CELL),
                Text(error, VALUE),
                Text(error, FORMAT)))],
            Uncalculated = [.. reply.GetProperty(UNCALCULATED).EnumerateArray().Select(static cell => new UncalculatedCell(
                Text(cell, CELL),
                Value(cell.GetProperty(VALUE)),
                Text(cell, CALCULATED),
                Text(cell, FORMAT)))],
            UncalculatedCount = reply.GetProperty(UNCALCULATED_CELLS).GetInt32(),
            Watched = reply.TryGetProperty(WATCHED, out JsonElement watched) ? [.. watched.EnumerateArray().Select(Change)] : [],
            Volatile = reply.TryGetProperty(VOLATILE, out JsonElement volatileCells) ? [.. volatileCells.EnumerateArray().Select(static cell => cell.GetString() ?? throw new FormatException())] : [],
            VolatileCount = reply.TryGetProperty(VOLATILE_CELLS, out JsonElement volatileCount) ? volatileCount.GetInt32() : 0,
            VolatileChanges = reply.TryGetProperty(VOLATILE_CHANGES, out JsonElement volatileChanges) ? [.. volatileChanges.EnumerateArray().Select(Change)] : [],
            VolatileChangedCount = reply.TryGetProperty(VOLATILE_CHANGED, out JsonElement volatileChanged) ? volatileChanged.GetInt32() : 0,
            Unconfirmed = reply.TryGetProperty(UNCONFIRMED, out JsonElement unconfirmed)
                ? [.. unconfirmed.EnumerateArray().Select(static entry => new UnconfirmedCells(Text(entry, CELLS), entry.GetProperty(COUNT).GetInt32()))]
                : [],
            UnconfirmedCount = reply.TryGetProperty(UNCONFIRMED_CELLS, out JsonElement unconfirmedCount) ? unconfirmedCount.GetInt32() : 0,
        };
    }

    private static RecalculatedChange Change(JsonElement change)
    {
        return new RecalculatedChange(
            Text(change, CELL),
            Value(change.GetProperty(BEFORE)),
            Value(change.GetProperty(AFTER)),
            Value(change.GetProperty(STORED)),
            change.GetProperty(FORMULA).GetString(),
            Text(change, FORMAT))
        {
            Volatile = change.TryGetProperty(VOLATILE, out JsonElement isVolatile) && isVolatile.ValueKind == JsonValueKind.True,
            Clock = change.TryGetProperty(CLOCK, out JsonElement clock) ? clock.GetString() : null,
        };
    }

    /// <summary>A text the reply must hold: a null would name no cell, so the whole reply is refused.</summary>
    private static string Text(JsonElement entry, string property)
    {
        return entry.GetProperty(property).GetString() ?? throw new FormatException();
    }

    private static RecalculatedValue Value(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Number => new RecalculatedValue(Number: value.GetDouble()),
            JsonValueKind.String => new RecalculatedValue(Text: value.GetString()),
            JsonValueKind.True => new RecalculatedValue(Boolean: true),
            JsonValueKind.False => new RecalculatedValue(Boolean: false),
            JsonValueKind.Object => new RecalculatedValue(Error: value.GetProperty(ERROR).GetString()),
            JsonValueKind.Null => RecalculatedValue.Empty,
            _ => throw new FormatException(),
        };
    }

    private sealed record RecalcWorkbook(string Sha256, string BytesBase64);

    private sealed record RecalcRequest(RecalcWorkbook Original, RecalcWorkbook Edited, string Format, IReadOnlyList<string> Watch);
}
