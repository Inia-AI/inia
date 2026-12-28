using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// A snapshot imported into a fresh database and exported again through the product's stager is
/// the same snapshot with the same files, and the stager stages every document's original.
/// </summary>
public sealed class ReportAgentEvalSnapshotTests
{
    public static TheoryData<string> Snapshots => ["fund", "broker"];

    [Theory]
    [MemberData(nameof(Snapshots))]
    public async Task ASnapshot_ImportedAndExported_IsTheSameSnapshot(string name)
    {
        ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(name);
        ReportAgentEvalCase anyCase = ReportAgentEvalData.Cases().First(evalCase => evalCase.Snapshot == name);
        await using ReportAgentEvalHost host = ReportAgentEvalHost.ForReplay(anyCase);
        await host.ImportAsync(snapshot, TestContext.Current.CancellationToken);

        ReportAgentEvalExport export;
        using (IServiceScope scope = host.Services.CreateScope())
        {
            export = await ReportAgentEvalSnapshot.ExportAsync(
                scope.ServiceProvider, name, snapshot.OrganizationId, snapshot.ExecutionId, snapshot.Watch, TestContext.Current.CancellationToken);
        }

        Assert.Equal(ReportAgentEvalSnapshot.RunningPlatformVersion(), export.Snapshot.PlatformVersion);
        Assert.NotEmpty(export.Snapshot.PlatformVersion!);
        Assert.Equal(
            JsonSerializer.Serialize(snapshot.Canonical(), ReportAgentEvalData.Json),
            JsonSerializer.Serialize(export.Snapshot.Canonical(), ReportAgentEvalData.Json));
        Assert.All(export.Snapshot.Documents, document => Assert.Equal(snapshot.Bytes(snapshot.Documents.Single(row => row.Id == document.Id)), export.Files[document.File]));
        Assert.All(snapshot.Documents, document => Assert.Contains(
            export.Staged.Values,
            staged => staged.Span.SequenceEqual(snapshot.Bytes(document))));
    }
}
