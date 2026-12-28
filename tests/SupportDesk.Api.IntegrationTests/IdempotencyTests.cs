using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace SupportDesk.Api.IntegrationTests;

public sealed class IdempotencyTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_retry_with_the_same_key_replays_the_first_response_and_creates_nothing()
    {
        var key = Guid.NewGuid().ToString();
        var slug = UniqueSlug();

        var first = await PostAsync(key, new { name = "Desk", slug });
        var retry = await PostAsync(key, new { name = "Desk", slug });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("true", retry.Headers.GetValues(IdempotencyMiddleware.ReplayedHeaderName).Single());
        Assert.False(first.Headers.Contains(IdempotencyMiddleware.ReplayedHeaderName));
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal(
            await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var desks = await _client.GetFromJsonAsync<List<DeskResponse>>("/v1/desks", TestContext.Current.CancellationToken);
        Assert.Single(desks!, desk => desk.Slug == slug);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_request_answers_422()
    {
        var key = Guid.NewGuid().ToString();
        await PostAsync(key, new { name = "Desk", slug = UniqueSlug() });

        var response = await PostAsync(key, new { name = "Desk", slug = UniqueSlug() });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_retry_while_the_first_request_runs_answers_409()
    {
        var key = Guid.NewGuid().ToString();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().TryReserveAsync(
                new IdempotencyRecord { Scope = await ScopeAsync(), Key = key, RequestHash = "running", CreatedAt = now, ExpiresAt = now.AddHours(1) },
                TestContext.Current.CancellationToken);
        }

        var response = await PostAsync(key, new { name = "Desk", slug = UniqueSlug() });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("too-long")]
    public async Task An_invalid_key_answers_400(string key)
    {
        if (key == "too-long")
        {
            key = new string('k', IdempotencyRecord.KeyMaxLength + 1);
        }

        var response = await PostAsync(key, new { name = "Desk", slug = UniqueSlug() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Keys_belong_to_the_caller_who_sent_them()
    {
        var key = Guid.NewGuid().ToString();
        var other = await TestUsers.SignInNewUserAsync(api);
        await PostAsync(key, new { name = "Desk", slug = UniqueSlug() });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/desks") { Content = JsonContent.Create(new { name = "Desk", slug = UniqueSlug() }) };
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        var response = await other.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.Headers.Contains(IdempotencyMiddleware.ReplayedHeaderName));
    }

    [Fact]
    public async Task Starting_a_desk_is_outside_any_organization_so_its_keys_are_the_callers_alone()
    {
        // Ekin scopes keys to the caller and the organization the request works in. Creating a desk
        // works in none (the desk is the new organization), so a header naming one changes nothing.
        var key = Guid.NewGuid().ToString();
        var slug = UniqueSlug();
        var organization = await _client.CreateOrganizationAsync();
        await PostAsync(key, new { name = "Desk", slug });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/desks") { Content = JsonContent.Create(new { name = "Desk", slug }) };
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        request.Headers.Add(TenantResolution.HeaderName, organization.Id.ToString());
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("true", response.Headers.GetValues(IdempotencyMiddleware.ReplayedHeaderName).Single());
    }

    // Creating a desk works in no organization, so the scope is the caller alone.
    private async Task<string> ScopeAsync() =>
        (await _client.GetFromJsonAsync<MeResponse>("/v1/me", TestContext.Current.CancellationToken))!.Id;

    private async Task<HttpResponseMessage> PostAsync(string key, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/desks") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyMiddleware.HeaderName, key);
        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string UniqueSlug() => $"desk-{Guid.NewGuid():N}"[..30];
}
