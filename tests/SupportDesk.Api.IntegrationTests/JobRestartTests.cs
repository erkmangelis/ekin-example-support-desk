using System.Net.Http.Json;
using Hangfire;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class JobRestartTests(ApiFactory api)
{
    [Fact]
    public async Task A_queued_job_survives_a_restart_and_runs_afterwards()
    {
        // A queue of its own, so the shared test app's server leaves this job alone.
        var queue = $"restart_{Guid.NewGuid():N}";
        var owner = await TestUsers.SignInNewUserAsync(api);
        var desk = await owner.Client.CreateDeskAsync();
        var opened = await api.OpenTicketAsync(desk.Slug);
        var ticket = await owner.Client.GetFromJsonAsync<TicketResponse>($"/v1/tickets/{opened.Number}", TestContext.Current.CancellationToken);
        var email = new TicketEmail(Guid.NewGuid(), desk.OrganizationId, ticket!.Id, TicketEmailKind.Opened, ticket.Messages[0].Id, null);

        // An app that queues jobs without running them, then stops.
        string jobId;
        await using (var before = Restarted(queue, runServer: false))
        {
            jobId = await before.Services.GetRequiredService<IJobQueue>()
                .EnqueueAsync<SendTicketEmailJob, TicketEmail>(email, TestContext.Current.CancellationToken);
        }

        // The app starts again, this time with a server for that queue.
        await using var after = Restarted(queue, runServer: true);
        var monitoring = after.Services.GetRequiredService<JobStorage>().GetMonitoringApi();
        await Eventually.HoldsAsync(() => Task.FromResult(monitoring.JobDetails(jobId).History[0].StateName), state => state == "Succeeded");
        owner.Client.Dispose();
    }

    private WebApplicationFactory<Program> Restarted(string queue, bool runServer) =>
        api.WithWebHostBuilder(builder => builder
            .UseSetting("Jobs:Queue", queue)
            .UseSetting("Jobs:RunServer", runServer ? "true" : "false"));
}
