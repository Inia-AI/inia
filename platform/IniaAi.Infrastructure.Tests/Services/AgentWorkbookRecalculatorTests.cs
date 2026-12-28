using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.Infrastructure.Tests.Services;

/// <summary>
/// The client of the runtime's <c>POST /v1/recalc</c> at the HTTP boundary: it sends both workbooks
/// with their digests, reads the runtime's reply as the wire fixture records it, and turns every
/// other answer, a runtime without the route included, into "recalculation unavailable".
/// </summary>
public sealed class AgentWorkbookRecalculatorTests : IDisposable
{
    private const string BASE_URL = "http://agent-runtime.test:8130";
    private const string AUTH_TOKEN = "static-service-token";

    // The runtime's recorded reply, from its wire fixture's recalc.recalculated case.
    private const string RECALCULATED = """
        {"outcome": "recalculated", "engine": "LibreOffice 25.2.3.2", "formulaCells": 12, "changed": 2,
         "changes": [{"cell": "Ratios!C7", "before": 0.18394, "after": 0.19021, "stored": 0.18394, "formula": "C5/C6", "format": "0.0%"},
                     {"cell": "Ratios!C9", "before": 3, "after": 2, "stored": 2, "formula": "IF(C7>0.19,2,3)", "format": "General"}],
         "errorCells": 1, "newErrors": [{"cell": "Ratios!D4", "value": "#REF!", "format": "#,##0"}],
         "uncalculatedCells": 1, "uncalculated": [{"cell": "Ratios!E2", "value": 0.25, "calculated": "#NAME?", "format": "0%"}],
         "volatileCells": 1, "volatile": ["Ratios!B1"],
         "watched": [{"cell": "Ratios!C9", "before": 3, "after": 2, "stored": 2, "formula": "IF(C7>0.19,2,3)", "format": "General"},
                     {"cell": "Ratios!C10", "before": "BB", "after": "B", "stored": "BB", "formula": "IF(B1-C2>365,\"B\",\"BB\")", "format": "General", "volatile": true}],
         "writeBack": {"sha256": "ccc0e8da6b80e08e80d75a89afe11e8f2d5cd0f29a10f782104ca5f2648e8903", "sizeBytes": 7},
         "totalSeconds": 0.94, "poolWaitSeconds": 0, "memoryLimitMb": 768}
        """;

    private static readonly byte[] _original = "the original workbook's bytes"u8.ToArray();
    private static readonly byte[] _edited = "the edited workbook's bytes"u8.ToArray();

    private readonly AgentRuntimeClientTests.StubHttpHandler _handler = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _handler.Dispose();
    }

    [Fact]
    public async Task ARecalculation_SendsBothWorkbooksWithTheirDigests_AndReadsTheRuntimesLists()
    {
        _handler.ResponseBody = RECALCULATED;

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: true, ["Ratios!C9", "Ratios!C9"], _ct);

        AgentRuntimeClientTests.RecordedRequest request = Assert.Single(_handler.Requests);
        Assert.Equal((HttpMethod.Post, $"{BASE_URL}/v1/recalc", AUTH_TOKEN), (request.Method, request.Uri, request.AuthParameter));
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("xlsm", body.RootElement.GetProperty("format").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(_original)), body.RootElement.GetProperty("original").GetProperty("sha256").GetString());
        Assert.Equal(Convert.ToBase64String(_edited), body.RootElement.GetProperty("edited").GetProperty("bytesBase64").GetString());
        Assert.Equal(["Ratios!C9"], body.RootElement.GetProperty("watch").EnumerateArray().Select(static cell => cell.GetString()));

        Assert.True(result.Recalculated);
        Assert.Equal(2, result.ChangedCount);
        Assert.Equal(
            new RecalculatedChange("Ratios!C7", new RecalculatedValue(Number: 0.18394), new RecalculatedValue(Number: 0.19021), new RecalculatedValue(Number: 0.18394), "C5/C6", "0.0%"),
            result.Changes[0]);
        Assert.Equal(new RecalculatedError("Ratios!D4", "#REF!", "#,##0"), Assert.Single(result.NewErrors));
        Assert.Equal(new UncalculatedCell("Ratios!E2", new RecalculatedValue(Number: 0.25), "#NAME?", "0%"), Assert.Single(result.Uncalculated));
        Assert.Equal([("Ratios!C9", false), ("Ratios!C10", true)], result.Watched.Select(static watched => (watched.Cell, watched.Volatile)));
        Assert.Equal(["Ratios!B1"], result.Volatile);
        Assert.Equal(1, result.VolatileCount);
        Assert.Empty(result.VolatileChanges);
        Assert.Empty(result.Unconfirmed);
        Assert.Equal((0, 0), (result.VolatileChangedCount, result.UnconfirmedCount));
    }

    [Fact]
    public async Task AReplyThatNamesVolatileAndUnconfirmedResults_IsReadWhole()
    {
        _handler.ResponseBody = RECALCULATED.Replace(
            "\"writeBack\"",
            """
            "volatileChanged": 1200,
            "volatileChanges": [{"cell": "Ratios!B3", "before": 400, "after": 500, "stored": 500, "formula": "IF(B2>TODAY(),C2,0)", "format": "#,##0", "clock": "date"}],
            "unconfirmedCells": 4,
            "unconfirmed": [{"cells": "Ratios!F2:F4", "count": 3, "reason": "data_table"}, {"cells": "Ratios!G2", "count": 1, "reason": "a later reason"}],
            "writeBack"
            """,
            StringComparison.Ordinal);

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: true, [], _ct);

        Assert.Equal(
            new RecalculatedChange("Ratios!B3", new RecalculatedValue(Number: 400), new RecalculatedValue(Number: 500), new RecalculatedValue(Number: 500), "IF(B2>TODAY(),C2,0)", "#,##0") { Clock = RecalculationClocks.DATE },
            Assert.Single(result.VolatileChanges));
        Assert.Equal((1200, true), (result.VolatileChangedCount, result.ChangesCut));
        Assert.Equal([new UnconfirmedCells("Ratios!F2:F4", 3), new UnconfirmedCells("Ratios!G2", 1)], result.Unconfirmed);
        Assert.Equal(4, result.UnconfirmedCount);
    }

    [Fact]
    public async Task AnUnconfirmedEntryThatNamesNoCell_RefusesTheReply()
    {
        _handler.ResponseBody = RECALCULATED.Replace(
            "\"writeBack\"",
            """
            "unconfirmedCells": 1, "unconfirmed": [{"cells": null, "count": 1, "reason": "random"}], "writeBack"
            """,
            StringComparison.Ordinal);

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: true, [], _ct);

        Assert.Equal((false, WorkbookRecalculationReasons.INVALID_REPLY), (result.Recalculated, result.UnavailableReason));
    }

    [Fact]
    public async Task TheRuntimesOwnUnavailableOutcome_CarriesItsReason()
    {
        _handler.ResponseBody = """{"outcome": "unavailable", "reason": "timeout", "message": "the recalculation did not finish in 60 seconds and was stopped"}""";

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: false, [], _ct);

        Assert.Equal((false, WorkbookRecalculationReasons.TIMEOUT), (result.Recalculated, result.UnavailableReason));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"not found\"}", WorkbookRecalculationReasons.NOT_SERVED)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"error\":\"capacity\",\"reason\":\"chat_disabled\"}", WorkbookRecalculationReasons.REFUSED)]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"edited.sha256 does not match the bytes sent\"}", WorkbookRecalculationReasons.REFUSED)]
    [InlineData(HttpStatusCode.OK, "{\"outcome\":\"recalculated\"}", WorkbookRecalculationReasons.INVALID_REPLY)]
    public async Task AnyOtherAnswer_IsRecalculationUnavailable_NeverAnEmptyList(HttpStatusCode status, string body, string reason)
    {
        _handler.StatusCode = status;
        _handler.ResponseBody = body;

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: false, [], _ct);

        Assert.Equal((false, reason), (result.Recalculated, result.UnavailableReason));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task ARuntimeThatCannotBeReached_IsRecalculationUnavailable()
    {
        _handler.ThrowOnSend = new HttpRequestException("connection refused");

        WorkbookRecalculation result = await Client().RecalculateAsync(_original, _edited, macroEnabled: false, [], _ct);

        Assert.Equal(WorkbookRecalculationReasons.UNREACHABLE, result.UnavailableReason);
    }

    private AgentWorkbookRecalculator Client()
    {
        var http = new HttpClient(_handler) { BaseAddress = new Uri(BASE_URL + "/"), Timeout = AgentWorkbookRecalculator.Timeout };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AUTH_TOKEN);
        return new AgentWorkbookRecalculator(http, NullLogger<AgentWorkbookRecalculator>.Instance);
    }
}
