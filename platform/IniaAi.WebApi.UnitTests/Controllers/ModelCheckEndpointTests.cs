using System.Net;
using System.Net.Http.Json;
using IniaAi.AiConnection.Abstractions;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.WebApi.Contracts.Responses.Diagnostics;
using IniaAi.WebApi.Controllers.v1;
using IniaAi.WebApi.Services;
using IniaAi.WebApi.UnitTests.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IniaAi.WebApi.UnitTests.Controllers;

/// <summary>
/// The post-deploy model check: an operator gets one model call through the deployment's connector
/// back as its connector, model, tokens and time, with Inia on; anyone else is refused before the
/// call. Its log line names the model and tokens, never the text either way. A scripted connector
/// stands in for the model.
/// </summary>
public sealed class ModelCheckEndpointTests : IAsyncDisposable
{
    private const string PATH = "api/v1/diagnostics/model-check";
    private const string ANSWER = "ready";

    private readonly CapturingLoggerProvider _logs = new();
    private RoleGateHost? _host;

    [Fact]
    public async Task AnOperator_GetsTheConnectorTheModelTheTokensAndTheTime_WithIniaOn_AndTheLogHoldsNoText()
    {
        var model = ScriptedChatConnector.Answering(ANSWER);
        RoleGateHost host = await StartAsync(model);

        using HttpResponseMessage response = await host.SendAsync(HttpMethod.Post, PATH, Roles.OPERATOR);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ModelCheckResponse check = (await response.Content.ReadFromJsonAsync<ModelCheckResponse>(TestContext.Current.CancellationToken))!;
        Assert.Equal(nameof(ScriptedChatConnector), check.Connector);
        Assert.Equal(ScriptedChatConnector.MODEL_ID, check.ModelId);
        Assert.True(check.InputTokens > 0);
        Assert.True(check.OutputTokens > 0);
        Assert.Equal(DiagnosticsController.MODEL_CHECK_MESSAGE, Assert.Single(model.Calls).Text);
        CapturedLogEntry line = Assert.Single(_logs.Entries, entry => entry.Message.StartsWith("Model check", StringComparison.Ordinal));
        Assert.Contains(ScriptedChatConnector.MODEL_ID, line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ANSWER, line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(DiagnosticsController.MODEL_CHECK_MESSAGE, line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUser_IsRefused_WithoutAModelCall()
    {
        var model = ScriptedChatConnector.Answering(ANSWER);
        RoleGateHost host = await StartAsync(model);

        Assert.Equal(HttpStatusCode.Forbidden, await host.SendAsAsync(HttpMethod.Post, PATH, Roles.USER));
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task AFailedModelCall_Answers502_WithTheProvidersReasonAndTheNextStep()
    {
        RoleGateHost host = await StartAsync(ScriptedChatConnector.Answering($"{IChatConnector.ERROR_PREFIX}AccessDenied: not authorized"));

        using HttpResponseMessage response = await host.SendAsync(HttpMethod.Post, PATH, Roles.OPERATOR);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        ProblemDetails problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))!;
        Assert.Equal($"{ScriptedChatConnector.MODEL_ID} failed: AccessDenied: not authorized Check the deployment's model access, then run the check again.", problem.Detail);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("AccessDenied", StringComparison.Ordinal));
    }

    private async Task<RoleGateHost> StartAsync(IChatConnector model)
    {
        _host = await RoleGateHost.StartAsync(services => services
            .AddLogging(logging => logging.AddProvider(_logs))
            .AddSingleton(model)
            .AddSingleton<IOrganizationCapabilities>(new EveryCapability(IniaCapability.On))
            .AddScoped<IRequestContext>(_ => new RequestContext()));
        return _host;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _logs.Dispose();
    }
}
