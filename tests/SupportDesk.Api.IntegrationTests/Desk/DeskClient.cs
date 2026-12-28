using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace SupportDesk.Api.IntegrationTests.Desk;

/// <summary>A test desk: its organization, its help page address, and its owner's client already naming it.</summary>
internal sealed record TestDesk(Guid Id, string Slug, HttpClient Owner)
{
    public Guid OrganizationId => Id;
}

/// <summary>Requests the desk tests share: making a desk, opening tickets as a customer, working them as an agent.</summary>
internal static class DeskClient
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A new desk owned by <paramref name="owner"/>. Every later request of that client names it.</summary>
    public static async Task<TestDesk> CreateDeskAsync(this HttpClient owner, string? name = null)
    {
        var slug = $"desk-{Guid.NewGuid():N}"[..30];
        var response = await owner.PostAsJsonAsync("/v1/desks", new { name = name ?? $"Desk {slug}", slug }, Token);
        response.EnsureSuccessStatusCode();
        var desk = (await response.Content.ReadFromJsonAsync<DeskResponse>(Token))!;
        owner.DefaultRequestHeaders.Remove(TenantResolution.HeaderName);
        owner.DefaultRequestHeaders.Add(TenantResolution.HeaderName, desk.OrganizationId.ToString());
        return new TestDesk(desk.OrganizationId, slug, owner);
    }

    /// <summary>Opens a ticket through the desk's public help page, as an anonymous customer.</summary>
    public static async Task<OpenedTicketResponse> OpenTicketAsync(this ApiFactory api, string slug, string? subject = null, string? email = null, params (string Name, byte[] Content)[] files)
    {
        using var client = api.CreateClient();
        var response = await client.PostAsync($"/v1/help/{slug}/tickets", Form(
            [("name", "Casey Customer"), ("email", email ?? $"casey-{Guid.NewGuid():N}@example.com"), ("subject", subject ?? $"Help {Guid.NewGuid():N}"), ("message", "It does not work.")],
            files), Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OpenedTicketResponse>(Token))!;
    }

    public static Task<HttpResponseMessage> OpenTicketRawAsync(this HttpClient client, string slug, (string Key, string Value)[] fields, params (string Name, byte[] Content)[] files) =>
        client.PostAsync($"/v1/help/{slug}/tickets", Form(fields, files), Token);

    /// <summary>The customer link's secret, from the link the help page answered with.</summary>
    public static string TokenOf(OpenedTicketResponse opened) => opened.Link["/t/".Length..];

    public static Task<HttpResponseMessage> ReplyAsync(this HttpClient agent, int number, string body, bool isInternal = false, string? status = null, params (string Name, byte[] Content)[] files)
    {
        List<(string, string)> fields = [("body", body), ("internal", isInternal ? "true" : "false")];
        if (status is not null)
        {
            fields.Add(("status", status));
        }

        return agent.PostAsync($"/v1/tickets/{number}/messages", Form([.. fields], files), Token);
    }

    public static Task<HttpResponseMessage> CustomerReplyAsync(this HttpClient client, string token, string body, params (string Name, byte[] Content)[] files) =>
        client.PostAsync($"/v1/portal/{token}/messages", Form([("body", body)], files), Token);

    public static async Task<TicketResponse> TicketAsync(this HttpClient agent, int number) =>
        (await agent.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{number}", Token))!;

    public static Task<HttpResponseMessage> PatchTicketAsync(this HttpClient agent, int number, object change) =>
        agent.PatchAsJsonAsync($"/v1/tickets/{number}", change, Token);

    /// <summary>Signs in a new user and adds them to the desk with <paramref name="role"/>, through an invitation.</summary>
    public static async Task<TestUser> AddMemberAsync(this ApiFactory api, TestDesk desk, string role = OrganizationRoles.Member)
    {
        var member = await TestUsers.SignInNewUserAsync(api);
        var invitation = await desk.Owner.PostAsJsonAsync($"/v1/organizations/{desk.Id}/invitations", new { email = member.Email, role }, Token);
        invitation.EnsureSuccessStatusCode();
        var token = (await invitation.Content.ReadFromJsonAsync<CreatedInvitationResponse>(Token))!.Token;
        (await member.Client.PostAsJsonAsync("/v1/invitations/accept", new { token }, Token)).EnsureSuccessStatusCode();
        member.Client.DefaultRequestHeaders.Add(TenantResolution.HeaderName, desk.Id.ToString());
        return member;
    }

    private static MultipartFormDataContent Form((string Key, string Value)[] fields, (string Name, byte[] Content)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
        {
            form.Add(new StringContent(value), key);
        }

        foreach (var (name, content) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "files", name);
        }

        return form;
    }
}
