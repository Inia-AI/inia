using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.ReportAgent;
using IniaAi.Common;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// An admin reads the organization's Inia spend this month and sets or clears its monthly cap,
/// through the dispatcher, the validator, the handlers and the open spend caps against a SQLite
/// database.
/// </summary>
public sealed class ReportAgentMonthlyCapTests : IDisposable
{
    private const string ORG = "org-caps";
    private const string OTHER_ORG = "org-caps-other";
    private const string ADMIN_ID = "admin-caps";
    private const string ADMIN_NAME = "Ada Admin";
    private const string MODEL = "claude-sonnet-5-5";
    private const decimal CAP = 10m;

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _provider;

    public ReportAgentMonthlyCapTests()
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSqliteTestDatabaseServices();
        _ = services.AddApplication();
        _ = services.AddSingleton(Options.Create(new ReportAgentSettings()));
        _provider = services.BuildServiceProvider();

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.Organizations.Add(new Organization("Caps organization", ORG));
        _ = context.Organizations.Add(new Organization("Other organization", OTHER_ORG));
        _ = context.Users.Add(new User { Id = ADMIN_ID, OrganizationId = ORG, FirstName = "Ada", LastName = "Admin", UserName = "ada@test.com", Email = "ada@test.com" });
        _ = context.SaveChanges();
    }

    public void Dispose()
    {
        _provider.Dispose();
    }

    [Fact]
    public async Task AnAdminSetsTheMonthlyCap_AndReadsItBackWithTheMonthsSettledSpendAndWhoSetIt()
    {
        DateTime monthStart = DateTime.UtcNow.ToMonthStart();
        await SeedSettledTurnAsync(ORG, ReportAgentConversation.PURPOSE, 2.5m, monthStart);
        await SeedSettledTurnAsync(ORG, ReportAgentConversation.PURPOSE, 7m, monthStart.AddSeconds(-1));
        await SeedSettledTurnAsync(ORG, "edchat", 4m, monthStart);
        await SeedSettledTurnAsync(OTHER_ORG, ReportAgentConversation.PURPOSE, 9m, monthStart);

        ErrorOr<ReportAgentSpendDto> set = await SendAsync(new SetReportAgentMonthlyCapCommand(ORG, ADMIN_ID, CAP));
        ErrorOr<ReportAgentSpendDto> read = await SendAsync(new GetReportAgentSpendQuery(ORG, ADMIN_ID));

        Assert.Equal(set.Value, read.Value);
        Assert.Equal(CAP, read.Value.MonthlyCapUsd);
        Assert.Equal(2.5m, read.Value.MonthSpentUsd);
        Assert.Equal(50m, read.Value.DailyCapUsd);
        Assert.Equal(ADMIN_NAME, read.Value.MonthlyCapSetBy);
        Assert.NotNull(read.Value.MonthlyCapSetAt);
        Assert.Null((await SendAsync(new GetReportAgentSpendQuery(OTHER_ORG, ADMIN_ID))).Value.MonthlyCapUsd);
    }

    [Fact]
    public async Task ClearingTheMonthlyCap_LeavesNoCap_AndRecordsWhoClearedIt()
    {
        _ = await SendAsync(new SetReportAgentMonthlyCapCommand(ORG, ADMIN_ID, CAP));

        ErrorOr<ReportAgentSpendDto> cleared = await SendAsync(new SetReportAgentMonthlyCapCommand(ORG, ADMIN_ID, null));

        Assert.Null(cleared.Value.MonthlyCapUsd);
        Assert.Equal(ADMIN_NAME, cleared.Value.MonthlyCapSetBy);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("3", true)]
    [InlineData("10.50", true)]
    [InlineData("1000000", true)]
    [InlineData("2.99", false)]
    [InlineData("0", false)]
    [InlineData("1000000.01", false)]
    [InlineData("10.005", false)]
    public async Task TheMonthlyCap_IsNullOrDollarsAndCentsFromOneMessagesBudget(string? cap, bool valid)
    {
        decimal? capUsd = cap is null ? null : decimal.Parse(cap, System.Globalization.CultureInfo.InvariantCulture);

        ErrorOr<ReportAgentSpendDto> result = await SendAsync(new SetReportAgentMonthlyCapCommand(ORG, ADMIN_ID, capUsd));

        Assert.Equal(valid, !result.IsError);
    }

    [Fact]
    public async Task ACapBelowOneMessagesBudget_SaysTheLowestCap()
    {
        ErrorOr<ReportAgentSpendDto> refused = await SendAsync(new SetReportAgentMonthlyCapCommand(ORG, ADMIN_ID, 1m));

        Assert.Equal("Enter a monthly cap from $3.00 to $1,000,000.00, or clear the field to set no monthly cap.", refused.FirstError.Description);
    }

    private async Task<ErrorOr<ReportAgentSpendDto>> SendAsync(IRequest<ErrorOr<ReportAgentSpendDto>> request)
    {
        using IServiceScope scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request, TestContext.Current.CancellationToken);
    }

    private async Task SeedSettledTurnAsync(string organizationId, string purpose, decimal costUsd, DateTime completedAt)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var conversation = new AgentConversation { OrganizationId = organizationId, UserId = ADMIN_ID, Purpose = purpose, ModelId = MODEL };
        _ = context.AgentConversations.Add(conversation);
        _ = context.AgentConversationTurns.Add(new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ADMIN_ID,
            Number = 1,
            UserMessage = "earlier",
            ModelId = MODEL,
            Status = AgentConversationTurnStatus.Completed,
            CostUsd = costUsd,
            CompletedAt = completedAt,
        });
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
