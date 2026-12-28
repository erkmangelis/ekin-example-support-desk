using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc.Testing;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class FeatureFlagTests(ApiFactory api)
{
    [Fact]
    public async Task The_export_is_on_by_default()
    {
        using var client = await ClientAsync(api);

        var response = await client.GetAsync("/v1/tickets/export", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Turning_the_flag_off_hides_the_export()
    {
        await using var factory = api.WithWebHostBuilder(builder => builder.UseSetting($"FeatureManagement:{FeatureFlags.TicketExport}", "false"));
        using var client = await ClientAsync(factory);

        var response = await client.GetAsync("/v1/tickets/export", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A signed-in client of <paramref name="app"/>; its token comes from the shared test app.</summary>
    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> app)
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        var desk = await user.Client.CreateDeskAsync();
        user.Client.Dispose();
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.AccessToken);
        client.DefaultRequestHeaders.Add(TenantResolution.HeaderName, desk.Id.ToString());
        return client;
    }
}
