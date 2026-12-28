using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class JobIdempotencyTests(ApiFactory api)
{
    [Fact]
    public async Task Running_a_ticket_email_again_sends_it_once()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var desk = await owner.Client.CreateDeskAsync();
        var customer = $"casey-{Guid.NewGuid():N}@example.com";
        var opened = await api.OpenTicketAsync(desk.Slug, email: customer);
        var subject = $"[#{opened.Number}] We got your message:";
        await Eventually.HoldsAsync(() => Task.FromResult(Count()), count => count == 1);
        var ticket = await owner.Client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{opened.Number}", TestContext.Current.CancellationToken);
        var email = new TicketEmail(Guid.NewGuid(), desk.OrganizationId, ticket!.Id, TicketEmailKind.Opened, ticket.Messages[0].Id, null);

        // The same delivery twice, as after a crash or a retry: one more email, not two.
        await RunAsync(email);
        await RunAsync(email);

        Assert.Equal(2, Count());
        owner.Client.Dispose();

        int Count() => api.Emails.CountTo(customer, subject);
    }

    [Fact]
    public async Task A_run_that_throws_leaves_the_key_free_so_a_retry_runs_the_work()
    {
        var key = Guid.NewGuid().ToString();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunOnceAsync(key, _ => throw new InvalidOperationException("Broken on purpose.")));
        var retried = await RunOnceAsync(key, _ => Task.CompletedTask);
        var repeated = await RunOnceAsync(key, _ => Task.CompletedTask);

        Assert.True(retried);
        Assert.False(repeated);
    }

    private async Task RunAsync(TicketEmail email)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SendTicketEmailJob>().RunAsync(email, TestContext.Current.CancellationToken);
    }

    private async Task<bool> RunOnceAsync(string key, Func<CancellationToken, Task> work)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobIdempotency>().RunOnceAsync("test", key, work, TestContext.Current.CancellationToken);
    }
}
