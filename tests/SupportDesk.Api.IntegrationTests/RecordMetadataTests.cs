using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests;

public sealed class RecordMetadataTests(ApiFactory api)
{
    [Fact]
    public async Task Saves_record_who_created_and_who_last_changed_an_organization()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        var desk = await user.Client.CreateDeskAsync();
        (await user.Client.PutAsJsonAsync($"/v1/organizations/{desk.Id}", new { name = $"Renamed {Guid.NewGuid():N}" }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        await using var scope = api.Services.CreateAsyncScope();
        var userId = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync(user.Email))!.Id;
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations
            .AsNoTracking()
            .SingleAsync(row => row.Id == desk.Id, TestContext.Current.CancellationToken);

        Assert.Equal(userId, stored.CreatedBy);
        Assert.Equal(userId, stored.UpdatedBy);
        Assert.True(stored.UpdatedAt > stored.CreatedAt);
        user.Client.Dispose();
    }
}
