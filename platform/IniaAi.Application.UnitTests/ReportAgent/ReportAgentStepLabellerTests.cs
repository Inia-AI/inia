using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>Inia's steps read as plain lines naming the document and page, never a command or a path.</summary>
public sealed class ReportAgentStepLabellerTests
{
    private const string RUN = "run-1";
    private const string PAGES = "report-run-1.in.FOCUS Part II.pdf.pages.txt";
    private const string ORIGINAL = "report-run-1.out.Broker spread.xlsm";

    private readonly ReportAgentStepLabeller _labeller = new(RUN, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [PAGES] = "FOCUS Part II.pdf",
        ["report-run-1.in.FOCUS Part II.pdf"] = "FOCUS Part II.pdf",
        [ORIGINAL] = "Broker spread.xlsm",
    });

    [Theory]
    [InlineData(AgentTraceToolNames.BASH, "sed -n '/=== 9f2c page 14 ===/,/=== 9f2c page 15/p' \"" + PAGES + "\"", "Reading FOCUS Part II.pdf, page 14")]
    [InlineData(AgentTraceToolNames.BASH, "grep -n 'Net capital' \"" + PAGES + "\"", "Searching FOCUS Part II.pdf")]
    [InlineData(AgentTraceToolNames.READ, ORIGINAL, "Reading Broker spread.xlsm")]
    [InlineData(AgentTraceToolNames.READ, ReportTurnFiles.REPORT_FILE, "Reading the report")]
    [InlineData(AgentTraceToolNames.READ, "report-run-1.documents.json", "Reading the list of documents")]
    [InlineData(AgentTraceToolNames.BASH, "grep -rn 'capital' .", "Searching the documents")]
    [InlineData(AgentTraceToolNames.BASH, "python3 -c 'print(1)'", "Looking through the files")]
    public void AToolCall_IsNamedInPlainWords(string tool, string input, string label)
    {
        AgentActivityToolCall call = tool == AgentTraceToolNames.READ
            ? new AgentActivityToolCall(tool, null, input)
            : new AgentActivityToolCall(tool, input, null);

        Assert.Equal(label, _labeller.LabelToolCall(call)?.Label);
    }

    [Theory]
    [InlineData("Glob", "**/*.pdf")]
    [InlineData("Grep", "Net capital")]
    [InlineData("WebFetch", "https://example.com")]
    public void AnyOtherTool_IsLookingThroughTheFiles(string tool, string input)
    {
        AgentActivityStep? step = _labeller.LabelToolCall(new AgentActivityToolCall(tool, input, input));

        Assert.Equal(ReportAgentStepLabeller.LOOKING, step?.Label);
    }

    [Fact]
    public void ARemark_IsHidden()
    {
        Assert.Equal(AgentActivityStep.Hidden, _labeller.LabelRemark("Net capital is 412,618 on page 14."));
    }
}
