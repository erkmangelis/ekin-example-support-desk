using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SupportDesk.Api.IntegrationTests.Desk;

/// <summary>
/// The desk end to end: customers without accounts open and follow tickets through their link, agents
/// work them, and roles, files and internal notes keep to their side.
/// </summary>
public sealed class DeskTests(ApiFactory api) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private TestUser _owner = null!;
    private TestDesk _desk = null!;

    public async ValueTask InitializeAsync()
    {
        _owner = await TestUsers.SignInNewUserAsync(api);
        _desk = await _owner.Client.CreateDeskAsync("Acme Support");
    }

    public ValueTask DisposeAsync()
    {
        _owner.Client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_help_page_is_public_and_an_unknown_one_answers_404()
    {
        using var anonymous = api.CreateClient();

        var page = await anonymous.GetFromJsonAsync<HelpPageResponse>($"/v1/help/{_desk.Slug}", Token);
        var unknown = await anonymous.GetAsync("/v1/help/no-such-desk-here", Token);

        Assert.Equal("Acme Support", page!.Name);
        Assert.True(page.MaxFiles > 0);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("desk_not_found", (await unknown.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_invalid_form_answers_400_with_the_fields_that_are_wrong()
    {
        using var anonymous = api.CreateClient();

        var response = await anonymous.OpenTicketRawAsync(_desk.Slug, [("name", "Casey"), ("email", "not-an-email"), ("subject", "Hi"), ("message", "")]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("subject", out _));
        Assert.True(errors.TryGetProperty("message", out _));
    }

    [Fact]
    public async Task The_customer_follows_the_ticket_by_its_link_and_never_sees_internal_notes()
    {
        var opened = await api.OpenTicketAsync(_desk.Slug, "Cannot sign in");
        (await _owner.Client.ReplyAsync(opened.Number, "Customer is on the old plan", isInternal: true)).EnsureSuccessStatusCode();
        (await _owner.Client.ReplyAsync(opened.Number, "Try resetting your password")).EnsureSuccessStatusCode();
        using var anonymous = api.CreateClient();

        var seen = await anonymous.GetFromJsonAsync<CustomerTicketResponse>($"/v1/portal/{DeskClient.TokenOf(opened)}", Token);
        var agentView = await _owner.Client.TicketAsync(opened.Number);
        var unknown = await anonymous.GetAsync($"/v1/portal/{new string('a', 43)}", Token);
        var malformed = await anonymous.GetAsync("/v1/portal/short", Token);

        Assert.Equal("Acme Support", seen!.Desk);
        Assert.Equal(["It does not work.", "Try resetting your password"], seen.Messages.Select(message => message.Body));
        Assert.Equal(3, agentView.Messages.Count);
        Assert.Contains(agentView.Messages, message => message.Internal && message.Body == "Customer is on the old plan");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    [Fact]
    public async Task A_public_reply_waits_for_the_customer_assigns_the_agent_and_emails_the_customer()
    {
        var customer = $"casey-{Guid.NewGuid():N}@example.com";
        var opened = await api.OpenTicketAsync(_desk.Slug, "Billing question", customer);

        (await _owner.Client.ReplyAsync(opened.Number, "Here is your invoice")).EnsureSuccessStatusCode();

        var ticket = await _owner.Client.TicketAsync(opened.Number);
        Assert.Equal("pending", ticket.Status);
        Assert.Equal(await UserIdAsync(_owner.Client), ticket.Assignee?.UserId);
        await Eventually.HoldsAsync(() => Task.FromResult(api.Emails.Received(customer, $"[#{opened.Number}] New reply: Billing question")), sent => sent);
        Assert.Contains("Here is your invoice", api.Emails.LastMessageTo(customer).TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_customer_reply_reopens_a_solved_ticket_but_a_closed_one_stays_closed()
    {
        var solved = await api.OpenTicketAsync(_desk.Slug);
        var closed = await api.OpenTicketAsync(_desk.Slug);
        (await _owner.Client.PatchTicketAsync(solved.Number, new { status = "solved" })).EnsureSuccessStatusCode();
        (await _owner.Client.PatchTicketAsync(closed.Number, new { status = "closed" })).EnsureSuccessStatusCode();
        using var anonymous = api.CreateClient();

        var reopened = await anonymous.CustomerReplyAsync(DeskClient.TokenOf(solved), "Still broken");
        var refused = await anonymous.CustomerReplyAsync(DeskClient.TokenOf(closed), "Hello?");

        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal("open", (await _owner.Client.TicketAsync(solved.Number)).Status);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("ticket_closed", (await refused.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Agents_work_tickets_but_only_owners_and_admins_change_the_desk()
    {
        var agent = await api.AddMemberAsync(_desk);
        var admin = await api.AddMemberAsync(_desk, OrganizationRoles.Admin);
        var outsider = await TestUsers.SignInNewUserAsync(api);
        var opened = await api.OpenTicketAsync(_desk.Slug);
        var settings = new { name = "Acme Help", slug = _desk.Slug, greeting = "Hi" };

        var worked = await agent.Client.PatchTicketAsync(opened.Number, new { priority = "high", assigneeId = await UserIdAsync(agent.Client) });
        var byAgent = await agent.Client.PutAsJsonAsync("/v1/desk", settings, Token);
        var byAdmin = await admin.Client.PutAsJsonAsync("/v1/desk", settings, Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/tickets");
        request.Headers.Add(TenantResolution.HeaderName, _desk.Id.ToString());
        var byOutsider = await outsider.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.OK, worked.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byAgent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byOutsider.StatusCode);
        var team = await _owner.Client.GetFromJsonAsync<List<TeamMemberResponse>>("/v1/desk/team", Token);
        Assert.Equal(3, team!.Count);
        agent.Client.Dispose();
        admin.Client.Dispose();
        outsider.Client.Dispose();
    }

    [Fact]
    public async Task A_ticket_is_only_assigned_to_members_of_the_desk()
    {
        var outsider = await TestUsers.SignInNewUserAsync(api);
        var opened = await api.OpenTicketAsync(_desk.Slug);

        var response = await _owner.Client.PatchTicketAsync(opened.Number, new { assigneeId = await UserIdAsync(outsider.Client) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("assignee_not_member", (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("code").GetString());
        outsider.Client.Dispose();
    }

    [Fact]
    public async Task Attachments_download_as_files_and_internal_ones_stay_with_the_agents()
    {
        var opened = await api.OpenTicketAsync(_desk.Slug, files: ("screen.png", TestFiles.Png()));
        (await _owner.Client.ReplyAsync(opened.Number, "Log from our side", isInternal: true, files: ("server.txt", "trace"u8.ToArray()))).EnsureSuccessStatusCode();
        var ticket = await _owner.Client.TicketAsync(opened.Number);
        var screenshot = Assert.Single(ticket.Messages[0].Attachments);
        var log = Assert.Single(ticket.Messages.Single(message => message.Internal).Attachments);
        using var anonymous = api.CreateClient();
        var token = DeskClient.TokenOf(opened);

        var byAgent = await _owner.Client.GetAsync($"/v1/tickets/{opened.Number}/files/{screenshot.Id}", Token);
        var byCustomer = await anonymous.GetAsync($"/v1/portal/{token}/files/{screenshot.Id}", Token);
        var internalByCustomer = await anonymous.GetAsync($"/v1/portal/{token}/files/{log.Id}", Token);

        Assert.Equal(("screen.png", "image/png"), (screenshot.FileName, screenshot.ContentType));
        Assert.Equal(HttpStatusCode.OK, byAgent.StatusCode);
        Assert.Equal("attachment", byAgent.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(TestFiles.Png(), await byAgent.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(HttpStatusCode.OK, byCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, internalByCustomer.StatusCode);
    }

    [Fact]
    public async Task The_queue_filters_by_status_assignee_and_text_and_counts_the_tickets()
    {
        var subject = $"Refund {Guid.NewGuid():N}";
        var mine = await api.OpenTicketAsync(_desk.Slug, subject);
        await api.OpenTicketAsync(_desk.Slug);
        (await _owner.Client.PatchTicketAsync(mine.Number, new { assigneeId = await UserIdAsync(_owner.Client) })).EnsureSuccessStatusCode();

        var assigned = await _owner.Client.GetFromJsonAsync<PagedResult<TicketSummaryResponse>>("/v1/tickets?assignee=me", Token);
        var unassigned = await _owner.Client.GetFromJsonAsync<PagedResult<TicketSummaryResponse>>("/v1/tickets?assignee=unassigned", Token);
        var found = await _owner.Client.GetFromJsonAsync<PagedResult<TicketSummaryResponse>>($"/v1/tickets?q={subject[..12].ToUpperInvariant()}", Token);
        var counts = await _owner.Client.GetFromJsonAsync<JsonElement>("/v1/tickets/counts", Token);

        Assert.Equal(mine.Number, Assert.Single(assigned!.Items).Number);
        Assert.Single(unassigned!.Items);
        Assert.Equal(subject, Assert.Single(found!.Items).Subject);
        Assert.Equal(2, counts.GetProperty("open").GetInt32());
    }

    [Fact]
    public async Task The_export_writes_cells_a_spreadsheet_will_not_run()
    {
        await api.OpenTicketAsync(_desk.Slug, "=HYPERLINK(\"https://evil.example\")");

        var csv = await _owner.Client.GetStringAsync("/v1/tickets/export", Token);

        Assert.StartsWith("number,", csv, StringComparison.Ordinal);
        Assert.Contains("'=HYPERLINK", csv, StringComparison.Ordinal);
    }

    private static async Task<string> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MeResponse>("/v1/me", Token))!.Id;
}
