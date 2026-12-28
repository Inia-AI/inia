using IniaAi.Application;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Interfaces.Persistence;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Common.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Security;
using IniaAi.Configuration.Storage;
using IniaAi.Core.Documents;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.FileFormats;
using IniaAi.Infrastructure;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.Infrastructure.Persistence.Services;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Services;
using IniaAi.Services.Jobs;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.ReportAgent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The platform as a report turn runs in it, over a SQLite database file and the test file store,
/// for one eval case. A replay host has no runtime: its final recalculation goes through the
/// platform's real client to the case's recorded replies (<see cref="RecordedRecalculations"/>),
/// and the replay calls the tools and the gate itself. A live host adds the conversation stack and
/// the real runtime client, and serves the report agent's MCP route on a real port, so the runtime
/// in Docker calls this host's tools against this host's database. The model's replies come from
/// the runtime; nothing here stands in for them.
/// </summary>
internal sealed class ReportAgentEvalHost : IAsyncDisposable
{
    public const string ORG_ID = "org-report-agent-evals";
    public const string USER_ID = "user-report-agent-evals";
    public const string REPLAY_MODEL = "replay";

    private const string REPLAY_MCP_URL = "http://api/mcp/report-agent";
    private const string MCP_SIGNING_KEY = "report-agent-evals-mcp-token-signing-key-for-tests-only";
    private const string MCP_ISSUER = "https://report-agent-evals.invalid";
    private const string DATABASE_PROVIDER = "Database";

    // A cancelled live turn winds down within AgentRunExecutor's own limits, as the editor agent's eval host notes.
    private static readonly TimeSpan _stopJobsTimeout = TimeSpan.FromMinutes(2);

    private readonly string _databasePath;
    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider? _provider;
    private readonly WebApplication? _app;

    private ReportAgentEvalHost(Microsoft.Extensions.DependencyInjection.ServiceProvider provider, string databasePath, RecordedRecalculations recalculations)
    {
        _provider = provider;
        _databasePath = databasePath;
        Services = provider;
        Recalculations = recalculations;
        Model = REPLAY_MODEL;
    }

    private ReportAgentEvalHost(WebApplication app, string databasePath, string model)
    {
        _app = app;
        _databasePath = databasePath;
        Services = app.Services;
        Model = model;
    }

    public IServiceProvider Services { get; }

    public TestFileStorageService Storage => Services.GetRequiredService<TestFileStorageService>();

    /// <summary>The replay's recorded recalculations; null on a live host.</summary>
    public RecordedRecalculations? Recalculations { get; }

    public string Model { get; }

    public bool IsLive => _app is not null;

    /// <summary>The port a live host serves Inia's tools on, as it is bound.</summary>
    public int McpPort => new Uri(_app!.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First()).Port;

    /// <summary>A host for replaying <paramref name="evalCase"/>, its recalculations served from the case's folder.</summary>
    public static ReportAgentEvalHost ForReplay(ReportAgentEvalCase evalCase)
    {
        var recalculations = new RecordedRecalculations(evalCase.Folder);
        var services = new ServiceCollection();
        string databasePath = Path.Combine(Path.GetTempPath(), $"report-agent-eval-{Guid.NewGuid():N}.db");
        Register(services, databasePath, ReplayRuntime(), new ReportAgentSettings { Enabled = true, Model = REPLAY_MODEL });
        _ = services.AddSingleton<IAgentWorkbookRecalculator>(new AgentWorkbookRecalculator(
            new HttpClient(recalculations) { BaseAddress = new Uri(RecordedRecalculations.BASE_ADDRESS) },
            NullLogger<AgentWorkbookRecalculator>.Instance));
        var host = new ReportAgentEvalHost(services.BuildServiceProvider(), databasePath, recalculations);
        host.SeedOrganization();
        return host;
    }

    /// <summary>
    /// A host for a live run against the runtime at <paramref name="runtimeUrl"/>, serving Inia's
    /// tools at <c>http://{mcpHost}:{mcpPort}/mcp/report-agent</c>, the address the runtime calls.
    /// With <paramref name="onEveryAddress"/> the host listens on every address, so a runtime in
    /// Docker reaches it through <c>host.docker.internal</c>; otherwise on loopback only, where port
    /// 0 takes a free port that <see cref="McpPort"/> reads back.
    /// </summary>
    public static async Task<ReportAgentEvalHost> StartLiveAsync(
        string runtimeUrl,
        string model,
        string mcpHost,
        int mcpPort,
        bool onEveryAddress,
        CancellationToken cancellationToken)
    {
        string mcpUrl = $"http://{mcpHost}:{mcpPort}{ReportAgentMcp.ROUTE}";
        AgentRuntimeSettings runtime = new()
        {
            Enabled = true,
            AllowedModels = [model],
            MaxRunPasses = 1,
            McpServerUrl = mcpUrl,
            McpTokenSigningKey = MCP_SIGNING_KEY,
        };
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        _ = builder.WebHost.UseKestrel(options =>
        {
            if (onEveryAddress)
            {
                options.ListenAnyIP(mcpPort);
            }
            else
            {
                options.Listen(IPAddress.Loopback, mcpPort);
            }
        });
        _ = builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.Enabled)}"] = bool.TrueString,
            [$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.McpServerUrl)}"] = mcpUrl,
            [$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.McpTokenSigningKey)}"] = MCP_SIGNING_KEY,
            [$"{JwtSettings.SectionName}:{nameof(JwtSettings.Issuer)}"] = MCP_ISSUER,
        });
        _ = builder.Services.AddRouting();
        string databasePath = Path.Combine(Path.GetTempPath(), $"report-agent-eval-{Guid.NewGuid():N}.db");
        Register(builder.Services, databasePath, runtime, new ReportAgentSettings { Enabled = true, Model = model });
        var http = new HttpClient { BaseAddress = new Uri(runtimeUrl.TrimEnd('/') + "/"), Timeout = AgentWorkbookRecalculator.Timeout };
        _ = builder.Services.AddSingleton<IAgentRuntimeClient>(new AgentRuntimeClient(http, NullLogger<AgentRuntimeClient>.Instance));
        _ = builder.Services.AddSingleton<IAgentWorkbookRecalculator>(new AgentWorkbookRecalculator(http, NullLogger<AgentWorkbookRecalculator>.Instance));
        RegisterConversations(builder.Services);
        _ = builder.Services.AddReportAgentMcp(builder.Configuration);

        WebApplication app = builder.Build();
        _ = app.UseRouting();
        _ = app.UseReportAgentMcpGuard();
        _ = app.UseAuthentication();
        _ = app.UseAuthorization();
        _ = app.MapReportAgentMcp();
        await app.StartAsync(cancellationToken);
        var host = new ReportAgentEvalHost(app, databasePath, model);
        host.SeedOrganization();
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (IsLive)
            {
                await Services.GetRequiredService<IJobsService>().StopEveryJobAsync(_stopJobsTimeout);
            }
        }
        finally
        {
            try
            {
                if (_app is not null)
                {
                    await _app.StopAsync();
                    await _app.DisposeAsync();
                }

                if (_provider is not null)
                {
                    await _provider.DisposeAsync();
                }
            }
            finally
            {
                SqliteTestDatabaseFile.Delete(_databasePath);
            }
        }
    }

    /// <summary>Writes <paramref name="snapshot"/>'s run into the database.</summary>
    public async Task ImportAsync(ReportAgentEvalSnapshot snapshot, CancellationToken cancellationToken)
    {
        using IServiceScope scope = Services.CreateScope();
        await snapshot.ImportAsync(scope.ServiceProvider.GetRequiredService<UserDataDbContext>(), Storage, cancellationToken);
    }

    private void SeedOrganization()
    {
        using IServiceScope scope = Services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.Organizations.Add(new Organization("Report agent evals", ORG_ID));
        _ = context.Users.Add(new User { Id = USER_ID, OrganizationId = ORG_ID, UserName = USER_ID, FirstName = "Eval", LastName = "Analyst" });
        _ = context.UserOrganizations.Add(new UserOrganization { UserId = USER_ID, OrganizationId = ORG_ID, IsActive = true, IsDefault = true });
        _ = context.SaveChanges();
    }

    /// <summary>The settings a replay needs: the MCP server named, so a turn may propose workbook changes, as in a deployment that serves the tools.</summary>
    private static AgentRuntimeSettings ReplayRuntime()
    {
        return new AgentRuntimeSettings
        {
            Enabled = true,
            AllowedModels = [REPLAY_MODEL],
            MaxRunPasses = 1,
            McpServerUrl = REPLAY_MCP_URL,
            McpTokenSigningKey = MCP_SIGNING_KEY,
        };
    }

    private static void Register(IServiceCollection services, string databasePath, AgentRuntimeSettings runtime, ReportAgentSettings settings)
    {
        _ = services.AddLogging();
        string connectionString = $"DataSource={databasePath};Pooling=False";
        SqliteUserDataSchema.CreateFileDatabase(connectionString);
        DbContextOptions<UserDataDbContext> userDataOptions = new DbContextOptionsBuilder<UserDataDbContext>().UseSqlite(connectionString).Options;
        _ = services.AddScoped<UserDataDbContext>(_ => new SqliteUserDataDbContext(userDataOptions));
        _ = services.AddSingleton(userDataOptions);
        _ = services.AddSingleton<IDbContextFactory<UserDataDbContext>>(new SqliteUserDataDbContextFactory(userDataOptions));
        _ = services.AddTestDatabaseServicesWithoutDbContext();
        _ = services.AddScoped<IUserDataDbContext>(provider => provider.GetRequiredService<UserDataDbContext>());
        DbContextOptions<CoreDbContext> coreOptions = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"report-agent-eval-core-{Guid.NewGuid()}").Options;
        _ = services.AddScoped(_ => new CoreDbContext(coreOptions));
        _ = services.AddScoped<ICoreDbContext>(provider => provider.GetRequiredService<CoreDbContext>());
        _ = services.AddIdentityCore<User>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<UserDataDbContext>();
        _ = services.AddApplication();
        _ = services.AddOpenFileFormats();
        _ = services.AddSingleton(Options.Create(runtime));
        _ = services.AddSingleton(Options.Create(settings));
        _ = services.AddSingleton(Options.Create(new JwtSettings { Issuer = MCP_ISSUER }));
        _ = services.AddSingleton(Options.Create(new AgentConversationSettings()));
        _ = services.AddSingleton(Options.Create(new PlatformSettings()));
        _ = services.AddSingleton(TimeProvider.System);
        _ = services.AddSingleton<IPlatformMcpTokens, PlatformMcpTokens>();
        _ = services.AddTransient(provider => new IniaCapability(
            provider.GetRequiredService<IOptions<ReportAgentSettings>>(), provider.GetRequiredService<IOptions<AgentRuntimeSettings>>()));
        _ = services.AddSingleton<IReportNotice, NoReportNotice>();
        _ = services.AddScoped<ITokenUsageService, TokenUsageService>();
        _ = services.AddSingleton<InProcessReportAgentToolLocks>();
        _ = services.AddScoped<IReportAgentToolGate, ReportAgentToolGate>();
        _ = services.AddSingleton<TestFileStorageService>();
        _ = services.AddSingleton<IFileStorageManager>(provider => new FileStorageManager(
            new TestFileStorageResolver(provider.GetRequiredService<TestFileStorageService>()),
            Options.Create(new FileStorageSettings { DefaultProvider = DATABASE_PROVIDER })));
        _ = services.AddSingleton<IDbExceptionAnalyzer, DbExceptionAnalyzer>();
    }

    /// <summary>The conversation stack a live turn runs through: the runner, the executor and the job that runs a turn.</summary>
    private static void RegisterConversations(IServiceCollection services)
    {
        _ = services.AddSingleton<IAgentRunActivityFeed, AgentRunActivityFeed>();
        _ = services.AddSingleton<AgentRunPollGate>();
        _ = services.AddTransient<IAgentRunTraceCollector, AgentRunTraceCollector>();
        _ = services.AddTransient<IAgentRunTracePersister, AgentRunTracePersister>();
        _ = services.AddTransient<IAgentRunSessionBundleCustodian, AgentRunSessionBundleCustodian>();
        _ = services.AddTransient<IAgentRunSessionBundleReaper, AgentRunSessionBundleReaper>();
        _ = services.AddTransient<IAgentRunExecutor>(provider => new AgentRunExecutor(
            provider.GetRequiredService<IAgentRuntimeClient>(),
            provider.GetRequiredService<AgentRunPollGate>(),
            provider.GetRequiredService<ILogger<AgentRunExecutor>>(),
            provider.GetRequiredService<IAgentRunTraceCollector>(),
            provider.GetRequiredService<IAgentRunTracePersister>(),
            timeProvider: null,
            activityFeed: provider.GetRequiredService<IAgentRunActivityFeed>(),
            narrationTidier: null,
            bundleCustodian: provider.GetRequiredService<IAgentRunSessionBundleCustodian>()));
        _ = services.AddSingleton(new AgentConversationHostPurposes([ReportAgentConversation.PURPOSE]));
        _ = services.AddAgentConversations();
        _ = services.AddTransient<IAgentConversationRunner, AgentConversationRunner>();
        _ = services.AddTransient<IJobExecutor>(provider => new JobExecutor(
            NullLogger<JobExecutor>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>(),
            documentProcessing: null!,
            workflowOutputService: null!,
            emailIntakeJobStage: null!,
            runInputStage: null!,
            runContentCheck: new PassRunContentCheck()));
        _ = services.AddSingleton<IJobsService>(provider => new JobsService(
            provider, NullLogger<JobsService>.Instance, Options.Create(new PlatformSettings())));
    }
}
