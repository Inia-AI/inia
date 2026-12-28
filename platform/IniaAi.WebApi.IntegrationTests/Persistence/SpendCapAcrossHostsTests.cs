using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using IniaAi.Infrastructure.Services;
using IniaAi.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using TokenExecutionContext = IniaAi.Domain.Entities.TokenUsage.Enums.ExecutionContext;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Two API hosts on one database, each with its own process-wide lock, take a message of one
/// organization at the same moment with room under the daily cap for one. The first host's
/// admission is held after its check until the second host waits for the organization's database
/// lock, so without that lock both would pass. Skips a provider whose server is not set or not reachable.
/// </summary>
public abstract class SpendCapAcrossHostsTests : IAsyncDisposable
{
    private const string TEST_DB_PREFIX = "iniaai_spend_cap_";
    private const string GUARD_NAME = "the spend cap across hosts guard";
    private const string ORG = "org-two-hosts";
    private const string MODEL = "claude-sonnet-5-5";
    private const decimal CEILING = 3m;
    private const int SEND_TIMEOUT_SECONDS = 20;

    private readonly string _provider;
    private readonly string _waitingForTheLock;
    private DbContextOptions<UserDataDbContext>? _options;

    /// <param name="waitingForTheLock">The query that counts the sessions of this database that wait for an application lock.</param>
    protected SpendCapAcrossHostsTests(string provider, string waitingForTheLock)
    {
        _provider = provider;
        _waitingForTheLock = waitingForTheLock;
    }

    public async ValueTask DisposeAsync()
    {
        if (_options is not null)
        {
            await using UserDataDbContext cleanup = new(_options);
            _ = await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task TwoHostsTakeAMessageAtOnce_WithRoomForOne_OneIsRefused()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await CreateDatabaseAsync(ct);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ServiceProvider firstHost = Host(async () =>
        {
            _ = admitted.TrySetResult();
            await goOn.Task;
        });
        await using ServiceProvider secondHost = Host(static () => Task.CompletedTask);

        Task<ErrorOr<AgentConversationTurn>> first = SendAsync(firstHost, "analyst-one", "run-1", ct);
        await admitted.Task.WaitAsync(TimeSpan.FromSeconds(SEND_TIMEOUT_SECONDS), ct);
        Task<ErrorOr<AgentConversationTurn>> second = SendAsync(secondHost, "analyst-two", "run-2", ct);
        await using (UserDataDbContext watch = new(_options!))
        {
            await Eventually.UntilAsync(
                () => second.IsCompleted || watch.Database.SqlQueryRaw<int>(_waitingForTheLock).AsEnumerable().Single() > 0,
                "the second host to wait for the lock",
                TimeSpan.FromSeconds(SEND_TIMEOUT_SECONDS),
                cancellationToken: ct);
        }

        _ = goOn.TrySetResult();

        Assert.False((await first).IsError);
        Assert.Equal(ReportAgentErrors.DAILY_SPEND_CAP_CODE, (await second).FirstError.Code);
    }

    /// <summary>A send that cannot get the organization's lock in time is refused and records nothing.</summary>
    [Fact]
    public async Task TheOrganizationsLockIsHeldElsewhereForTooLong_TheMessageIsRefusedAsBusy()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await CreateDatabaseAsync(ct);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ServiceProvider firstHost = Host(async () =>
        {
            _ = admitted.TrySetResult();
            await goOn.Task;
        });
        await using ServiceProvider secondHost = Host(static () => Task.CompletedTask);
        secondHost.GetRequiredService<AgentConversationTurns>().AdmissionLockTimeout = TimeSpan.FromMilliseconds(100);

        Task<ErrorOr<AgentConversationTurn>> first = SendAsync(firstHost, "analyst-one", "run-1", ct);
        await admitted.Task.WaitAsync(TimeSpan.FromSeconds(SEND_TIMEOUT_SECONDS), ct);
        ErrorOr<AgentConversationTurn> second = await SendAsync(secondHost, "analyst-two", "run-2", ct)
            .WaitAsync(TimeSpan.FromSeconds(SEND_TIMEOUT_SECONDS), ct);
        _ = goOn.TrySetResult();

        Assert.Equal(AgentConversationErrors.BUSY_CODE, second.FirstError.Code);
        Assert.False((await first).IsError);
        await using UserDataDbContext context = new(_options!);
        _ = Assert.Single(await context.AgentConversationTurns.ToListAsync(ct));
    }

    private async Task CreateDatabaseAsync(CancellationToken ct)
    {
        _options = await BothProvidersUserDataDatabase.OptionsOrSkipAsync(_provider, TEST_DB_PREFIX, GUARD_NAME, ct, retryOnFailure: true);
        await using UserDataDbContext setup = new(_options);
        await setup.Database.MigrateAsync(ct);
        _ = setup.Organizations.Add(new Organization("Two hosts", ORG));
        _ = await setup.SaveChangesAsync(ct);
    }

    private static async Task<ErrorOr<AgentConversationTurn>> SendAsync(ServiceProvider host, string userId, string runId, CancellationToken ct)
    {
        IAgentConversationTurns turns = host.GetRequiredService<IAgentConversationTurns>();
        AgentConversation conversation = (await turns.StartNewAsync(new AgentConversationScope(ORG, userId, ReportAgentConversation.PURPOSE, runId), ct)).Value;
        return await turns.SubmitAsync(
            new AgentConversationSubmission(ORG, userId, ReportAgentConversation.PURPOSE, conversation.Id, "message", MODEL, null), ct);
    }

    /// <summary>One API host that takes messages and runs none: it serves no purpose.</summary>
    private ServiceProvider Host(Func<Task> afterAdmission)
    {
        var settings = new ReportAgentSettings { DailySpendCapUsd = CEILING, MaxBudgetUsdPerMessage = CEILING };
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddScoped(_ => new UserDataDbContext(_options!));
        _ = services.AddScoped<IUserDataDbContext>(static provider => provider.GetRequiredService<UserDataDbContext>());
        _ = services.AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>));
        _ = services.AddScoped<IUserDataUnitOfWork, UserDataUnitOfWork>();
        _ = services.AddSingleton(Options.Create(settings));
        _ = services.AddSingleton(Options.Create(new AgentConversationSettings()));
        _ = services.AddScoped<ReportAgentSpendCaps>();
        _ = services.AddSingleton(Substitute.For<IJobsService>());
        _ = services.AddAgentConversations();
        _ = services.AddScoped<IAgentConversationConsumer>(provider => new CappedConsumer(
            provider.GetRequiredService<ReportAgentSpendCaps>(), ReportAgentConversation.Policy(settings), afterAdmission));
        return services.BuildServiceProvider();
    }

    private sealed class CappedConsumer(ReportAgentSpendCaps spend, AgentConversationPolicy policy, Func<Task> afterAdmission) : IAgentConversationConsumer
    {
        public string Purpose => ReportAgentConversation.PURPOSE;

        public AgentConversationPolicy Policy => policy;

        public async Task<ErrorOr<Success>> AdmitAsync(AgentConversationSubmission submission, AgentConversation conversation, CancellationToken cancellationToken)
        {
            ErrorOr<Success> admitted = await spend.ReserveAsync(conversation.OrganizationId, conversation.SubjectId!, cancellationToken);
            await afterAdmission();
            return admitted;
        }

        public AgentConversationBilling Billing(AgentConversation conversation)
        {
            return new AgentConversationBilling(UsageType.LlmReportAgentChat, TokenExecutionContext.ReportAgent, "Test message");
        }

        public Task<AgentConversationTurnRequest> StageTurnAsync(AgentConversationTurn turn, AgentConversation conversation, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("No turn runs in this test.");
        }
    }
}

public sealed class SpendCapAcrossHostsOnPostgresTests()
    : SpendCapAcrossHostsTests(
        BothProvidersUserDataDatabase.POSTGRESQL,
        "SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");

public sealed class SpendCapAcrossHostsOnSqlServerTests()
    : SpendCapAcrossHostsTests(
        BothProvidersUserDataDatabase.MSSQL,
        "SELECT COUNT(*) AS [Value] FROM sys.dm_tran_locks WHERE resource_type = 'APPLICATION' AND request_status = 'WAIT' AND resource_database_id = DB_ID()");
