using System.Net.Http.Json;

namespace SupportDesk.Api.IntegrationTests.Tenancy;

/// <summary>Requests made in one organization, by naming it in the organization header.</summary>
internal static class OrganizationClient
{
    /// <summary>A new organization with a help desk, so the desk's endpoints work in it; the caller owns it.</summary>
    public static async Task<OrganizationResponse> CreateOrganizationAsync(this HttpClient client, string? name = null)
    {
        var slug = $"org-{Guid.NewGuid():N}"[..30];
        var response = await client.PostAsJsonAsync("/v1/desks", new { name = name ?? $"Org {slug}", slug }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var desk = (await response.Content.ReadFromJsonAsync<DeskResponse>(TestContext.Current.CancellationToken))!;
        return (await client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{desk.OrganizationId}", TestContext.Current.CancellationToken))!;
    }

    public static async Task<HttpResponseMessage> SendInAsync(this HttpClient client, Guid organizationId, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add(TenantResolution.HeaderName, organizationId.ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static Task<HttpResponseMessage> GetInAsync(this HttpClient client, Guid organizationId, string url) =>
        client.SendInAsync(organizationId, HttpMethod.Get, url);

    public static Task<HttpResponseMessage> PostInAsync(this HttpClient client, Guid organizationId, string url, object body) =>
        client.SendInAsync(organizationId, HttpMethod.Post, url, body);

    /// <summary>Invites <paramref name="email"/> and returns the invitation's token.</summary>
    public static async Task<string> InviteAsync(this HttpClient client, Guid organizationId, string email, string role = OrganizationRoles.Member)
    {
        var response = await client.PostAsJsonAsync($"/v1/organizations/{organizationId}/invitations", new { email, role }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedInvitationResponse>(TestContext.Current.CancellationToken))!.Token;
    }

    /// <summary>The caller's personal organization, which requests that name none work in.</summary>
    public static async Task<Guid> PersonalOrganizationIdAsync(this HttpClient client)
    {
        // The first request that needs an organization makes it. It is not a desk, so the answer is 404.
        await client.GetAsync("/v1/desk", TestContext.Current.CancellationToken);
        var organizations = await client.GetFromJsonAsync<OrganizationResponse[]>("/v1/organizations", TestContext.Current.CancellationToken);
        return organizations!.Single(organization => organization.Personal).Id;
    }

    public static Task<HttpResponseMessage> AcceptAsync(this HttpClient client, string token) =>
        client.PostAsJsonAsync("/v1/invitations/accept", new { token }, TestContext.Current.CancellationToken);

    /// <summary>The members of an organization, as a member sees them.</summary>
    public static async Task<MemberResponse[]> MembersAsync(this HttpClient client, Guid organizationId) =>
        (await client.GetFromJsonAsync<MemberResponse[]>($"/v1/organizations/{organizationId}/members", TestContext.Current.CancellationToken))!;
}
