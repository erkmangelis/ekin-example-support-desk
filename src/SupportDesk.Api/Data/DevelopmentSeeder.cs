namespace SupportDesk.Api.Data;

/// <summary>Sample data for local development: the two sample desks in <see cref="SampleData"/>. Never runs outside the Development environment.</summary>
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<DevelopmentSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await SampleData.ExistsAsync(db, cancellationToken))
        {
            return;
        }

        // The password comes from user secrets: dotnet user-secrets set DevelopmentSeed:UserPassword "<password>"
        var password = configuration["DevelopmentSeed:UserPassword"];
        if (string.IsNullOrEmpty(password))
        {
            LogSeedSkipped(logger);
            return;
        }

        await SampleData.SeedAsync(scopes.CreateAsyncScope, password, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:UserPassword in user secrets to create the sample desks and " + SampleData.OwnerEmail + ".")]
    private static partial void LogSeedSkipped(ILogger logger);
}
