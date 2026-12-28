using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests.Tenancy;

/// <summary>
/// One organization's data must never reach another, through any path: queries, the cache, jobs,
/// files, or code that forgot to name an organization. The same user in two organizations is the
/// sharpest test, because owner checks alone would let it through.
/// </summary>
public sealed class TenantIsolationTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_ticket_in_one_desk_is_invisible_from_another()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateDeskAsync();
        var second = await alice.Client.CreateDeskAsync();
        var opened = await api.OpenTicketAsync(first.Slug, "Plans");

        // Desk numbers start at 1 in each desk, so the same number names a different ticket, or none.
        var fromSecond = await alice.Client.GetInAsync(second.Id, $"/v1/tickets/{opened.Number}");
        var listedInSecond = await (await alice.Client.GetInAsync(second.Id, "/v1/tickets?status=all")).Content.ReadFromJsonAsync<PagedResult<TicketSummaryResponse>>(Token);
        var fromFirst = await alice.Client.GetInAsync(first.Id, $"/v1/tickets/{opened.Number}");

        Assert.Equal(HttpStatusCode.NotFound, fromSecond.StatusCode);
        Assert.Empty(listedInSecond!.Items);
        Assert.Equal(HttpStatusCode.OK, fromFirst.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_ticket_cannot_be_changed_or_answered_from_another_desk()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateDeskAsync();
        var second = await alice.Client.CreateDeskAsync();
        var opened = await api.OpenTicketAsync(first.Slug, "Budget");

        var updated = await alice.Client.SendInAsync(second.Id, HttpMethod.Patch, $"/v1/tickets/{opened.Number}", new { subject = "Hijacked" });
        using var reply = new HttpRequestMessage(HttpMethod.Post, $"/v1/tickets/{opened.Number}/messages") { Content = new MultipartFormDataContent { { new StringContent("Hi"), "body" } } };
        reply.Headers.Add(TenantResolution.HeaderName, second.Id.ToString());
        var replied = await alice.Client.SendAsync(reply, Token);

        Assert.Equal(HttpStatusCode.NotFound, updated.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, replied.StatusCode);
        var kept = await alice.Client.GetInAsync(first.Id, $"/v1/tickets/{opened.Number}");
        var ticket = (await kept.Content.ReadFromJsonAsync<TicketResponse>(Token))!;
        Assert.Equal("Budget", ticket.Subject);
        Assert.Single(ticket.Messages);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Each_desk_numbers_its_own_tickets()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateDeskAsync();
        var second = await alice.Client.CreateDeskAsync();

        var inFirst = await api.OpenTicketAsync(first.Slug);
        var inSecond = await api.OpenTicketAsync(second.Slug);
        var againInFirst = await api.OpenTicketAsync(first.Slug);

        Assert.Equal(1, inFirst.Number);
        Assert.Equal(1, inSecond.Number);
        Assert.Equal(2, againInFirst.Number);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_customer_link_opens_only_its_own_ticket()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var desk = await alice.Client.CreateDeskAsync();
        var mine = await api.OpenTicketAsync(desk.Slug, "Mine");
        var theirs = await api.OpenTicketAsync(desk.Slug, "Theirs", files: ("theirs.png", TestFiles.Png()));
        var theirFile = (await alice.Client.TicketAsync(theirs.Number)).Messages[0].Attachments[0].Id;
        using var customer = api.CreateClient();

        var view = await customer.GetFromJsonAsync<CustomerTicketResponse>($"/v1/portal/{DeskClient.TokenOf(mine)}", Token);
        var otherFile = await customer.GetAsync($"/v1/portal/{DeskClient.TokenOf(mine)}/files/{theirFile}", Token);

        Assert.Equal("Mine", view!.Subject);
        Assert.Equal(HttpStatusCode.NotFound, otherFile.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_file_in_one_organization_is_invisible_from_another()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var other = await alice.Client.CreateOrganizationAsync();
        // Uploaded with no organization named: it goes to the personal one.
        var file = await TestFiles.UploadOkAsync(alice.Client, TestFiles.Png(), "private.png");

        var record = await alice.Client.GetInAsync(other.Id, $"/v1/files/{file.Id}");
        var content = await alice.Client.GetInAsync(other.Id, $"/v1/files/{file.Id}/content");
        var listed = await (await alice.Client.GetInAsync(other.Id, "/v1/files")).Content.ReadFromJsonAsync<PagedResult<FileResponse>>(Token);

        Assert.Equal(HttpStatusCode.NotFound, record.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        Assert.DoesNotContain(listed!.Items, item => item.Id == file.Id);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync($"/v1/files/{file.Id}", Token)).StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Work_that_names_no_organization_reads_nothing()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var desk = await alice.Client.CreateDeskAsync();
        await api.OpenTicketAsync(desk.Slug);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Tickets exist, but a scope with no organization sees none of them: forgetting fails closed.
        Assert.False(await db.Tickets.AnyAsync(Token));
        Assert.True(await db.Tickets.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(Token));
    }

    [Fact]
    public async Task A_row_of_another_organization_never_saves()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.ForOrganization(Guid.NewGuid()).GetRequiredService<AppDbContext>();
        db.Tickets.Add(NewTicket(Guid.NewGuid(), "Smuggled"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task A_new_row_needs_an_organization()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Tickets.Add(NewTicket(Guid.Empty, "Homeless"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task Every_tenant_owned_entity_has_the_tenant_filter()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model;

        var owned = model.GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType)).ToList();

        Assert.NotEmpty(owned);
        Assert.All(owned, entity => Assert.NotNull(entity.FindDeclaredQueryFilter(TenantFilter.Name)));
    }

    private static Ticket NewTicket(Guid organizationId, string subject) => new()
    {
        Id = Guid.CreateVersion7(),
        OrganizationId = organizationId,
        Number = 1,
        Subject = subject,
        CustomerName = "Someone",
        CustomerEmail = "someone@example.com",
        AccessTokenHash = [1],
        AccessTokenProtected = "x",
    };
}
