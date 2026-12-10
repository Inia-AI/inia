using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Services.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace IniaAi.Infrastructure.Tests.Services;

/// <summary>
/// A host that serves a purpose with no consumer refuses to start: retention would read the
/// purpose as ending when idle and delete its conversations.
/// </summary>
public sealed class AgentConversationHostServiceTests
{
    private const string PURPOSE = "report";

    [Fact]
    public async Task AServedPurposeWithNoConsumer_StopsTheHostFromStarting()
    {
        await using ServiceProvider provider = Build(withConsumer: false);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.GetServices<IHostedService>().Single().StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(PURPOSE, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AServedPurposeWithItsConsumer_Starts()
    {
        await using ServiceProvider provider = Build(withConsumer: true);
        IHostedService host = provider.GetServices<IHostedService>().Single();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static ServiceProvider Build(bool withConsumer)
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSingleton(Options.Create(new AgentConversationSettings { TurnSweepIntervalMinutes = 60 }));
        _ = services.AddAgentConversationHost(PURPOSE);
        if (withConsumer)
        {
            _ = services.AddTransient<IAgentConversationConsumer>(static _ => new IdleConsumer());
        }

        return services.BuildServiceProvider();
    }

    private sealed class IdleConsumer : IAgentConversationConsumer
    {
        public string Purpose => PURPOSE;

        public AgentConversationPolicy Policy => new(7, null, TimeSpan.FromMinutes(10));

        public AgentConversationBilling Billing(AgentConversation conversation)
        {
            return new AgentConversationBilling(Domain.Entities.TokenUsage.Enums.UsageType.LlmReportAgentChat, Domain.Entities.TokenUsage.Enums.ExecutionContext.ReportAgent, "test");
        }

        public Task<AgentConversationTurnRequest> StageTurnAsync(AgentConversationTurn turn, AgentConversation conversation, CancellationToken cancellationToken)
        {
            return Task.FromResult(new AgentConversationTurnRequest(turn.Id, turn.UserMessage));
        }
    }
}
