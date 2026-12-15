using Bunit;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Services.Models.Jobs;
using IniaAi.Services.Models.Jobs.Enums;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.WebApp.Components.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.Shared;

/// <summary>
/// The dashboard's Active Jobs card lists the organization's report jobs, from a workflow editor or
/// from emailed documents. It says so in words when there are none, names the job each row action acts
/// on, and asks before it cancels or deletes a job with focus on the answer that keeps it.
/// </summary>
public class JobsCardTests : SignedInRenderTest
{
    private const string NO_JOBS = "No active jobs. Reports run for this organization, from a workflow editor or from emailed documents, are listed here with their status.";
    private const string JOB_NAME = "Hedge Funds Monitoring - Fund A";

    private readonly RecordingJobsService _jobs = new();

    public JobsCardTests()
    {
        _ = Services.AddSingleton<IJobsService>(_jobs);
    }

    [Fact]
    public void WithNoJobs_TheTableSaysSo_AndWhatItWouldList()
    {
        IRenderedComponent<CascadingValue<List<Job>>> card = RenderCard([]);

        Assert.Equal(NO_JOBS, card.Find("tbody").TextContent.Trim());
        Assert.Empty(card.FindAll(".mud-table-pagination"));
    }

    [Fact]
    public void WithAJob_TheTableListsIt_AndTheEmptySentenceIsGone()
    {
        IRenderedComponent<CascadingValue<List<Job>>> card = RenderCard([Job(JobState.Done)]);

        Assert.Contains(JOB_NAME, card.Find("tbody").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(NO_JOBS, card.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EachRowAction_NamesItsJob()
    {
        IRenderedComponent<CascadingValue<List<Job>>> card = RenderCard([Job(JobState.Done), Job(JobState.Processing, "Fund B")]);

        Assert.Single(card.FindAll($"button[aria-label='Delete job: {JOB_NAME}']"));
        Assert.Single(card.FindAll("button[aria-label='Cancel job: Fund B']"));
    }

    [Fact]
    public async Task TheCancelQuestion_OpensOnKeepRunning_AndNeitherEnterNorEscapeCancelsTheJob()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<CascadingValue<List<Job>>> card = RenderCard([Job(JobState.Processing)]);

        await card.PressAsync(() => card.Find($"button[aria-label='Cancel job: {JOB_NAME}']"));
        await SafeFirstPrompt.PressEnterAsync(dialogs, JobsCard.KEEP_RUNNING);
        await card.PressAsync(() => card.Find($"button[aria-label='Cancel job: {JOB_NAME}']"));
        await SafeFirstPrompt.CloseWithoutAChoiceAsync(dialogs);

        Assert.Empty(_jobs.CancelledJobIds);

        await card.PressAsync(() => card.Find($"button[aria-label='Cancel job: {JOB_NAME}']"));
        await dialogs.PressAsync(() => Button(dialogs, JobsCard.CANCEL_JOB));

        Assert.Single(_jobs.CancelledJobIds);
    }

    [Fact]
    public async Task TheDeleteQuestion_OpensOnCancel_AndNeitherEnterNorEscapeDeletesTheJob()
    {
        Job job = Job(JobState.Done);
        int deletions = 0;
        job.DeleteRequested += (_, _) => deletions++;
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<CascadingValue<List<Job>>> card = RenderCard([job]);

        await card.PressAsync(() => card.Find($"button[aria-label='Delete job: {JOB_NAME}']"));
        await SafeFirstPrompt.PressEnterAsync(dialogs, "Cancel");
        await card.PressAsync(() => card.Find($"button[aria-label='Delete job: {JOB_NAME}']"));
        await SafeFirstPrompt.CloseWithoutAChoiceAsync(dialogs);

        Assert.Equal(0, deletions);

        await card.PressAsync(() => card.Find($"button[aria-label='Delete job: {JOB_NAME}']"));
        await dialogs.PressAsync(() => Button(dialogs, JobsCard.DELETE_JOB));

        Assert.Equal(1, deletions);
    }

    private IRenderedComponent<CascadingValue<List<Job>>> RenderCard(List<Job> jobs)
    {
        _ = Render<MudPopoverProvider>();

        return Render<CascadingValue<List<Job>>>(parameters => parameters
            .Add(p => p.Value, jobs)
            .AddChildContent<JobsCard>());
    }

    private static Job Job(JobState state, string name = JOB_NAME)
    {
        Job job = new(ORGANIZATION_ID, workflowTypeId: null) { Name = name };
        job.SetState(state);

        return job;
    }
}
