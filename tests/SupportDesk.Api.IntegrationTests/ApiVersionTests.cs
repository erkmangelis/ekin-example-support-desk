using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SupportDesk.Api.IntegrationTests;

// The desk has one API version. Ekin's v2 notes sample went with the notes example.
public sealed class ApiVersionTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Responses_list_the_versions_an_endpoint_supports()
    {
        var response = await _client.GetAsync("/v1/desks", TestContext.Current.CancellationToken);

        Assert.Equal("1", string.Join(", ", response.Headers.GetValues("api-supported-versions")));
    }

    [Theory]
    [InlineData("/v2/desks")]
    [InlineData("/v2/me")]
    public async Task A_version_an_endpoint_does_not_serve_is_not_found(string url)
    {
        var response = await _client.GetAsync(url, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_OpenAPI_document_lists_the_desk()
    {
        using var factory = api.WithWebHostBuilder(builder => builder.UseSetting("Api:ExposeOpenApi", "true"));
        using var client = factory.CreateClient();

        var v1 = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.True(v1.GetProperty("paths").TryGetProperty("/v1/tickets", out _));
        Assert.True(v1.GetProperty("paths").TryGetProperty("/v1/help/{slug}/tickets", out _));
    }
}
