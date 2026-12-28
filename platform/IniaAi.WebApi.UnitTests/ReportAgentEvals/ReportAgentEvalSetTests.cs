using IniaAi.Application.ReportAgent;
using IniaAi.Domain.JsonSchemas;
using Newtonsoft.Json.Linq;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The shape of the eval set, checked on every pull request: every case file matches the schema
/// and names only what its run holds, the set has its 21 cases with 5 held out, and every kind of
/// case and both re-extract cases are there.
/// </summary>
public sealed class ReportAgentEvalSetTests
{
    private const int CASES = 21;
    private const int HELD_OUT = 5;
    private const int RE_EXTRACT_CASES = 2;
    private const string INVENTED = "is an invented";

    private static readonly string[] _kinds =
    [
        ReportAgentEvalCase.FIX,
        ReportAgentEvalCase.FIX_WITH_FACT,
        ReportAgentEvalCase.PREFERENCE,
        ReportAgentEvalCase.ABSTAIN,
        ReportAgentEvalCase.TRAP,
    ];

    public static TheoryData<string> CaseIds => ReportAgentEvalData.CaseIds();

    public static TheoryData<string> ChangeCaseIds => [.. ReportAgentEvalData.Cases().Where(static evalCase => evalCase.WantsAChange).Select(static evalCase => evalCase.Id)];

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void EveryCaseFile_MatchesTheSchema(string caseId)
    {
        CompiledJsonSchema schema = JsonSchemaEvaluation.CompileSchema(File.ReadAllText(Path.Combine(ReportAgentEvalData.Root, ReportAgentEvalData.CASE_SCHEMA)));

        IReadOnlyList<JsonSchemaViolation> violations = JsonSchemaEvaluation.FindLeafViolations(
            schema, JToken.Parse(File.ReadAllText(Path.Combine(ReportAgentEvalData.CasesFolder, caseId + ".json"))));

        Assert.True(violations.Count == 0, string.Join('\n', violations));
        Assert.Equal(caseId, ReportAgentEvalData.Case(caseId).Id);
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void EveryCase_NamesOnlyWhatItsRunHolds(string caseId)
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case(caseId);
        ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(evalCase.Snapshot);
        HashSet<string> paragraphs = [.. snapshot.Report.Sections.SelectMany(static section => section.Paragraphs).Select(static paragraph => paragraph.Id)];
        HashSet<string> documents = [.. snapshot.Documents.Select(static document => document.Id)];
        List<string> faults = [];

        faults.AddRange(evalCase.Expect.Paragraphs.Select(static expected => expected.Id).Concat(evalCase.Expect.AllowedParagraphs)
            .Where(id => !paragraphs.Contains(id))
            .Select(id => $"The case names paragraph {id}, which the {snapshot.Name} run does not hold."));
        foreach (ReferenceRound round in evalCase.Reference.Turns.SelectMany(static turn => turn.Rounds))
        {
            foreach (ReferenceCall call in round.Calls)
            {
                string target = call.Arguments.GetProperty(call.Tool == ReportAgentTools.PROPOSE_PARAGRAPH_EDIT ? "paragraphId" : "workbookId").GetString()!;
                if (!paragraphs.Contains(target) && !documents.Contains(target))
                {
                    faults.Add($"A reference call names {target}, which the {snapshot.Name} run does not hold.");
                }
            }

            faults.AddRange(round.OutFiles.Where(file => !File.Exists(Path.Combine(evalCase.Folder, file.File)))
                .Select(static file => $"The reference's file {file.File} is not in the case's folder."));
        }

        if (evalCase.Kind == ReportAgentEvalCase.ABSTAIN && evalCase.Expect.Abstain is null)
        {
            faults.Add("An abstain case says nothing about what Inia must hold back.");
        }

        Assert.True(faults.Count == 0, string.Join('\n', faults));
    }

    [Fact]
    public void TheSet_HasTwentyCases_FiveHeldOut_AndEveryKind()
    {
        IReadOnlyList<ReportAgentEvalCase> cases = ReportAgentEvalData.Cases();

        Assert.Equal(CASES, cases.Count);
        Assert.Equal(CASES, cases.Select(static evalCase => evalCase.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(HELD_OUT, cases.Count(static evalCase => evalCase.IsHeldOut));
        Assert.All(_kinds, kind => Assert.Contains(cases, evalCase => evalCase.Kind == kind));
        Assert.True(cases.Count(static evalCase => evalCase.CorrectionClass == ReportAgentEvalCase.RE_EXTRACT) >= RE_EXTRACT_CASES);
        Assert.Contains(cases, static evalCase => evalCase.IsHeldOut && evalCase.WantsAChange);
        Assert.Contains(cases, static evalCase => evalCase.IsHeldOut && !evalCase.WantsAChange);
    }

    [Fact]
    public void EverySnapshot_IsInvented_AndItsFilesAreTheOnesRecorded()
    {
        foreach (string name in Directory.GetDirectories(ReportAgentEvalData.SnapshotsFolder).Select(Path.GetFileName).OfType<string>())
        {
            ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(name);

            Assert.Equal(ReportAgentEvalHost.ORG_ID, snapshot.OrganizationId);
            Assert.All(snapshot.Documents, document => Assert.Equal(document.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(snapshot.Bytes(document)))));
            Assert.Contains(snapshot.Documents.SelectMany(static document => document.Pages), static page => page.Text.Contains(INVENTED, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A case that asks for a change fails when nothing changes: the graders read the run's report
    /// as it is, with no proposal, and must find a fault. A case that passes here could never fail.
    /// </summary>
    [Theory]
    [MemberData(nameof(ChangeCaseIds))]
    public void TheUnchangedReport_FailsEveryCaseThatAsksForAChange(string caseId)
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case(caseId);
        ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(evalCase.Snapshot);
        List<SnapshotParagraph> paragraphs = [.. snapshot.Report.Sections.SelectMany(static section => section.Paragraphs)];
        string text = string.Join('\n', paragraphs.Select(static paragraph => StaleFigures.Text(paragraph.Content)));
        var unchanged = new ReportAgentEvalOutcome
        {
            Turns = [new EvalTurnOutcome("I have not changed anything.", 1, 0, 0m)],
            Report = paragraphs.ToDictionary(static paragraph => paragraph.Id, static paragraph => paragraph.Content),
            Markdown = text,
            WordText = text,
            Pages = snapshot.PageTexts,
            Evidence = [.. snapshot.PageTexts.Values],
        };

        ReportAgentEvalGrade grade = ReportAgentEvalGraders.Grade(evalCase, unchanged);

        Assert.False(grade.Passed, $"{caseId} passes with the report unchanged, so it cannot fail.");
    }
}
