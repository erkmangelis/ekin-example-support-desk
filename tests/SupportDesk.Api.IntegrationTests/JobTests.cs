using System.Net.Http.Json;
using Hangfire;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class JobTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;
    private TestDesk _desk = null!;

    public async ValueTask InitializeAsync()
    {
        _client = (await TestUsers.SignInNewUserAsync(api)).Client;
        _desk = await _client.CreateDeskAsync();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Opening_a_ticket_sends_the_customer_email_from_a_background_job()
    {
        var email = $"casey-{Guid.NewGuid():N}@example.com";
        var subject = $"Printer {Guid.NewGuid():N}";

        var opened = await api.OpenTicketAsync(_desk.Slug, subject, email);

        await Eventually.HoldsAsync(() => Task.FromResult(api.Emails.Received(email, $"[#{opened.Number}] We got your message: {subject}")), sent => sent);
        Assert.Contains(opened.Link, api.Emails.LastMessageTo(email).TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auto_close_closes_only_tickets_solved_long_enough_ago()
    {
        var old = await api.OpenTicketAsync(_desk.Slug);
        var recent = await api.OpenTicketAsync(_desk.Slug);
        foreach (var number in new[] { old.Number, recent.Number })
        {
            (await _client.PatchTicketAsync(number, new { status = "solved" })).EnsureSuccessStatusCode();
        }

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Other tests share this database, so only this ticket is made old enough to close.
        await db.Tickets.IgnoreQueryFilters()
            .Where(ticket => ticket.OrganizationId == _desk.OrganizationId && ticket.Number == old.Number)
            .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.SolvedAt, DateTimeOffset.UtcNow.AddDays(-8)), TestContext.Current.CancellationToken);

        await scope.ServiceProvider.GetRequiredService<AutoCloseTicketsJob>().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("closed", await StatusAsync(old.Number));
        Assert.Equal("solved", await StatusAsync(recent.Number));
    }

    [Fact]
    public void The_desk_and_billing_jobs_are_scheduled_in_hangfire()
    {
        using var connection = api.Services.GetRequiredService<JobStorage>().GetConnection();

        var jobs = connection.GetRecurringJobs();
        Assert.Contains(jobs, job => job.Id == AutoCloseTicketsJob.Name && job.Cron == AutoCloseTicketsJob.Cron);
        Assert.Contains(jobs, job => job.Id == RenewSimulatedSubscriptionsJob.Name && job.Cron == RenewSimulatedSubscriptionsJob.Cron);
    }

    private async Task<string> StatusAsync(int number) =>
        (await _client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{number}", TestContext.Current.CancellationToken))!.Status;
}
