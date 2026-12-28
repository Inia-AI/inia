using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IniaAi.Infrastructure.Services;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The agent runtime's <c>POST /v1/recalc</c> for the replay, from recordings beside a case. The
/// platform's real recalculation client (<see cref="AgentWorkbookRecalculator"/>) sends its request
/// here. The request's workbooks are rewritten as their digests, and the whole body must equal a
/// recorded request; the answer is that recording's reply. <c>make_fixtures.py</c> made each reply
/// by running the runtime's toolbelt (<c>xlsx-recalc</c>) on the two workbooks and rebuilding the
/// endpoint's reply from its report and written file, field by field: the endpoint itself never ran.
/// Any other request, method or path is refused and kept in <see cref="Unmatched"/>, and the replay
/// fails on it, so a workbook, a watch list or a request shape that changed since the recording
/// shows at once instead of replaying a stale result.
/// </summary>
internal sealed class RecordedRecalculations : HttpMessageHandler
{
    public const string BASE_ADDRESS = "http://recorded-runtime.invalid/";

    private const string PATTERN = "recalc-*.json";
    private const string JSON_MEDIA_TYPE = "application/json";
    private const string BLOB = "bytesBase64";
    private const string BLOB_PREFIX = "sha256:";

    private static readonly string _path = "/" + AgentWorkbookRecalculator.RECALC_PATH;

    private readonly IReadOnlyList<RecordedRecalculation> _recordings;

    public RecordedRecalculations(string folder)
    {
        _recordings = Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, PATTERN).Order(StringComparer.Ordinal).Select(static file =>
                JsonSerializer.Deserialize<RecordedRecalculation>(File.ReadAllText(file), ReportAgentEvalData.Json)!)]
            : [];
    }

    /// <summary>How many requests a recording answered.</summary>
    public int Answered { get; private set; }

    /// <summary>Why each request no recording matched was refused. The platform's client reads the refusal as an unreachable runtime.</summary>
    public List<string> Unmatched { get; } = [];

    public int Recorded => _recordings.Count;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsolutePath != _path)
        {
            return Refuse($"The platform called {request.Method} {request.RequestUri?.AbsolutePath}, and only POST {_path} is recorded.");
        }

        JsonNode asked = Digested(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
        RecordedRecalculation? recorded = _recordings.FirstOrDefault(recording => JsonNode.DeepEquals(recording.Request, asked));
        if (recorded is null)
        {
            return Refuse($"No recalculation is recorded for this request: {asked.ToJsonString()}. Record it again with make_fixtures.py.");
        }

        Answered++;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(recorded.Reply.GetRawText(), Encoding.UTF8, JSON_MEDIA_TYPE),
        };
    }

    /// <summary>The request with each workbook's bytes replaced by <c>sha256:</c> and their digest, as a recording holds it.</summary>
    private static JsonNode Digested(JsonNode body)
    {
        foreach (JsonObject workbook in body.AsObject().Select(static member => member.Value).OfType<JsonObject>())
        {
            if (workbook[BLOB] is JsonValue blob && blob.TryGetValue(out string? base64))
            {
                workbook[BLOB] = BLOB_PREFIX + Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(base64)));
            }
        }

        return body;
    }

    private HttpResponseMessage Refuse(string reason)
    {
        Unmatched.Add(reason);
        throw new HttpRequestException(reason);
    }
}

#pragma warning disable CA1812 // Instantiated by System.Text.Json when a recording is read
/// <param name="Request">The request body as the platform sends it, each workbook's bytes as <c>sha256:</c> and their digest.</param>
internal sealed record RecordedRecalculation(JsonObject Request, JsonElement Reply);
#pragma warning restore CA1812
