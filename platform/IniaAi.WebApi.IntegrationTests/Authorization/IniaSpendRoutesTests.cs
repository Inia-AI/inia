using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;
using IniaAi.WebApi.IntegrationTests.Builders;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// The Inia spend routes on the real API: a User is refused, an Admin sets the monthly cap and
/// reads it back, and an admin of another organization neither reaches this organization's cap
/// nor sees it on their own.
/// </summary>
public sealed class IniaSpendRoutesTests : IAsyncLifetime
{
    private const string SPEND = "api/v1/token-usage/inia-spend";
    private const string MONTHLY_CAP = "api/v1/token-usage/inia-spend/monthly-cap";
    private const string TENANT_HEADER = "X-Tenant-Id";
    private const decimal CAP = 10m;

    private readonly ClientBuilder _api = new();
    private TestAccount _user = default!;
    private TestAccount _admin = default!;
    private TestAccount _otherAdmin = default!;

    public async ValueTask InitializeAsync()
    {
        _user = await TestAccount.CreateAsync(_api);
        _admin = await TestAccount.CreateAsync(_api);
        _otherAdmin = await TestAccount.CreateAsync(_api);
        await MakeAdminAsync(_admin);
        await MakeAdminAsync(_otherAdmin);
    }

    public async ValueTask DisposeAsync()
    {
        await _user.DisposeAsync();
        await _admin.DisposeAsync();
        await _otherAdmin.DisposeAsync();
    }

    [Fact]
    public async Task AUser_IsRefusedOnBothRoutes()
    {
        (string token, _) = await _user.SignInAsync();

        using HttpResponseMessage read = await SendAsync(HttpMethod.Get, SPEND, token, _user.OrganizationId);
        using HttpResponseMessage set = await SendAsync(HttpMethod.Put, MONTHLY_CAP, token, _user.OrganizationId, new { monthlyCapUsd = CAP });

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, set.StatusCode);
    }

    [Fact]
    public async Task AnAdmin_SetsTheMonthlyCap_AndReadsItBack()
    {
        (string token, _) = await _admin.SignInAsync();

        using HttpResponseMessage set = await SendAsync(HttpMethod.Put, MONTHLY_CAP, token, _admin.OrganizationId, new { monthlyCapUsd = CAP });
        using HttpResponseMessage read = await SendAsync(HttpMethod.Get, SPEND, token, _admin.OrganizationId);
        using HttpResponseMessage tooPrecise = await SendAsync(HttpMethod.Put, MONTHLY_CAP, token, _admin.OrganizationId, new { monthlyCapUsd = 10.005m });

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        ReportAgentSpendDto spend = (await read.Content.ReadFromJsonAsync<ReportAgentSpendDto>(TestContext.Current.CancellationToken))!;
        Assert.Equal(CAP, spend.MonthlyCapUsd);
        Assert.Equal(0m, spend.MonthSpentUsd);
        Assert.NotNull(spend.MonthlyCapSetAt);
        Assert.Equal(HttpStatusCode.BadRequest, tooPrecise.StatusCode);
    }

    [Fact]
    public async Task AnotherOrganizationsAdmin_CannotReachTheCap_AndDoesNotSeeItOnTheirOwn()
    {
        (string adminToken, _) = await _admin.SignInAsync();
        using HttpResponseMessage set = await SendAsync(HttpMethod.Put, MONTHLY_CAP, adminToken, _admin.OrganizationId, new { monthlyCapUsd = CAP });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        (string otherToken, _) = await _otherAdmin.SignInAsync();

        using HttpResponseMessage theirs = await SendAsync(HttpMethod.Get, SPEND, otherToken, _admin.OrganizationId);
        using HttpResponseMessage overwrite = await SendAsync(HttpMethod.Put, MONTHLY_CAP, otherToken, _admin.OrganizationId, new { monthlyCapUsd = (decimal?)null });
        using HttpResponseMessage own = await SendAsync(HttpMethod.Get, SPEND, otherToken, _otherAdmin.OrganizationId);
        using HttpResponseMessage after = await SendAsync(HttpMethod.Get, SPEND, adminToken, _admin.OrganizationId);

        Assert.Equal(HttpStatusCode.Forbidden, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, overwrite.StatusCode);
        Assert.Null((await own.Content.ReadFromJsonAsync<ReportAgentSpendDto>(TestContext.Current.CancellationToken))!.MonthlyCapUsd);
        Assert.Equal(CAP, (await after.Content.ReadFromJsonAsync<ReportAgentSpendDto>(TestContext.Current.CancellationToken))!.MonthlyCapUsd);
    }

    private async Task MakeAdminAsync(TestAccount account)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(account.User.Id))!;
        _ = await users.AddToRoleAsync(user, Roles.ADMIN);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, string organizationId, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add(TENANT_HEADER, organizationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
