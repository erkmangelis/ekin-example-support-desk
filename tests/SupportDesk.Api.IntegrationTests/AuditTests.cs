using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class AuditTests(ApiFactory api) : IAsyncLifetime
{
    private TestUser _user = null!;
    private TestDesk _desk = null!;

    public async ValueTask InitializeAsync()
    {
        _user = await TestUsers.SignInNewUserAsync(api);
        _desk = await _user.Client.CreateDeskAsync();
    }

    public ValueTask DisposeAsync()
    {
        _user.Client.Dispose();
        return ValueTask.CompletedTask;
    }

    private HttpClient Client => _user.Client;

    [Fact]
    public async Task A_tickets_history_records_each_change_with_its_values_before_and_after()
    {
        var opened = await api.OpenTicketAsync(_desk.Slug);
        (await Client.PatchTicketAsync(opened.Number, new { priority = "high" })).EnsureSuccessStatusCode();
        // Saving the same values again changes nothing, so it is not recorded.
        (await Client.PatchTicketAsync(opened.Number, new { priority = "high" })).EnsureSuccessStatusCode();
        (await Client.PatchTicketAsync(opened.Number, new { status = "solved" })).EnsureSuccessStatusCode();

        var ticket = await Client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{opened.Number}", TestContext.Current.CancellationToken);

        Assert.Equal(
            [("priority", "normal", "high"), ("status", "open", "solved")],
            ticket!.History.Select(entry => (entry.Field, entry.From, entry.To)));
        Assert.All(ticket.History, entry => Assert.NotNull(entry.ActorName));
    }

    [Fact]
    public async Task The_customer_links_secret_never_reaches_the_audit_log()
    {
        var opened = await api.OpenTicketAsync(_desk.Slug);
        var ticket = await Client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{opened.Number}", TestContext.Current.CancellationToken);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var created = await db.AuditEntries.IgnoreQueryFilters()
            .SingleAsync(entry => entry.EntityType == nameof(Ticket) && entry.EntityId == ticket!.Id.ToString() && entry.Action == AuditAction.Created, TestContext.Current.CancellationToken);
        Assert.Contains(nameof(Ticket.Subject), created.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("AccessToken", created.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auditors_read_the_whole_history_and_other_users_cannot()
    {
        var opened = await api.OpenTicketAsync(_desk.Slug);
        var ticket = await Client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{opened.Number}", TestContext.Current.CancellationToken);
        (await Client.PatchTicketAsync(opened.Number, new { status = "pending" })).EnsureSuccessStatusCode();
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);

        var entries = await auditor.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>(
            $"/v1/admin/audit?entityType=Ticket&entityId={ticket!.Id}",
            TestContext.Current.CancellationToken);
        var forbidden = await Client.GetAsync("/v1/admin/audit", TestContext.Current.CancellationToken);
        using var other = new HttpRequestMessage(HttpMethod.Get, $"/v1/tickets/{opened.Number}");
        other.Headers.Add(TenantResolution.HeaderName, _desk.OrganizationId.ToString());
        var otherTicket = await auditor.Client.SendAsync(other, TestContext.Current.CancellationToken);

        Assert.NotNull(entries);
        Assert.Equal(["Updated", "Created"], entries.Items.Select(entry => entry.Action));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        // Ekin's tenant resolution answers 403 "Not a member" for someone else's organization header.
        Assert.Equal(HttpStatusCode.Forbidden, otherTicket.StatusCode);
        auditor.Client.Dispose();
    }
}
