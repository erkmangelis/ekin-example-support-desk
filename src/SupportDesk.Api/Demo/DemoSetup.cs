using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace SupportDesk.Api.Demo;

/// <summary>
/// Wires the demo in when <c>Demo:Enabled</c> is true. Everything demo-only lives in this folder and
/// touches the app through four seams: <see cref="DatabaseRouting"/>, the email transport, the job
/// queue and the real-time audience.
/// </summary>
internal static class DemoSetup
{
    public const string HeaderName = "X-Demo-Session";

    /// <summary>Browsers cannot set headers on an EventSource or a WebSocket, so real-time routes take the session here.</summary>
    public const string QueryName = "demo";

    private const string SessionRateLimit = "demo-sessions";

    public static bool IsDemo(this IConfiguration configuration) => configuration.GetValue<bool>($"{DemoOptions.SectionName}:Enabled");

    public static WebApplicationBuilder AddDemo(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.IsDemo())
        {
            return builder;
        }

        var services = builder.Services;
        services.AddOptions<DemoOptions>().BindConfiguration(DemoOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<DemoDatabases>();
        services.AddSingleton<DemoEmailTransport>();
        services.RemoveAll<IEmailTransport>();
        services.AddSingleton<IEmailTransport>(provider => provider.GetRequiredService<DemoEmailTransport>());
        services.RemoveAll<IJobQueue>();
        services.AddScoped<IJobQueue, DemoJobQueue>();
        services.Replace(ServiceDescriptor.Singleton<RealtimeAudience, DemoRealtimeAudience>());
        services.Replace(ServiceDescriptor.Singleton<IUserIdProvider, DemoHubUserIds>());
        services.AddHostedService<DemoHousekeeping>();
        services.AddRateLimiter(options => options.AddPolicy(SessionRateLimit, context =>
        {
            if (!context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue.Enabled)
            {
                return RateLimitPartition.GetNoLimiter("disabled");
            }

            var perMinute = context.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value.SessionsPerMinute;
            return RateLimitPartition.GetFixedWindowLimiter(
                $"ip:{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        }));
        return builder;
    }

    /// <summary>
    /// Points every API request at the visitor's own copy, named by the <c>X-Demo-Session</c> header
    /// (or <c>?demo=</c> on real-time routes). Goes first, before anything in the request asks for the database.
    /// </summary>
    public static WebApplication UseDemo(this WebApplication app)
    {
        if (!app.Configuration.IsDemo())
        {
            return app;
        }

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            if (!path.StartsWithSegments("/v1") || path.StartsWithSegments("/v1/demo/sessions"))
            {
                await next(context);
                return;
            }

            var databases = context.RequestServices.GetRequiredService<DemoDatabases>();
            var session = context.Request.Headers[HeaderName].ToString();
            if (session.Length == 0 && path.StartsWithSegments(RealtimeSetup.PathPrefix))
            {
                session = context.Request.Query[QueryName].ToString();
            }

            if (!databases.TryTouch(session))
            {
                await Results.Problem(
                    "Your copy of the demo has expired or was never made. Reload to get a fresh one.",
                    statusCode: StatusCodes.Status410Gone,
                    title: "Demo expired",
                    extensions: new Dictionary<string, object?> { ["code"] = "demo_expired" }).ExecuteAsync(context);
                return;
            }

            context.RequestServices.GetRequiredService<DatabaseRouting>().ConnectionString = databases.ConnectionStringForSession(session);
            DemoSession.Current = session;
            await next(context);
        });
        return app;
    }

    public static void MapDemoEndpoints(this IEndpointRouteBuilder v1, IConfiguration configuration)
    {
        if (!configuration.IsDemo())
        {
            return;
        }

        var demo = v1.MapGroup("/demo").WithTags("Demo").AllowAnonymous().ExcludeFromDescription();
        demo.MapPost("/sessions", CreateSessionAsync).RequireRateLimiting(SessionRateLimit);
        demo.MapGet("/inbox", Inbox);
    }

    private static async Task<Results<Ok<DemoSessionResponse>, ProblemHttpResult>> CreateSessionAsync(
        DemoDatabases databases, IOptions<DemoOptions> options, CancellationToken cancellationToken)
    {
        var id = await databases.CreateAsync(cancellationToken);
        if (id is null)
        {
            return TypedResults.Problem(
                "The demo is busy right now. Try again in a few minutes.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Demo full",
                extensions: new Dictionary<string, object?> { ["code"] = "demo_full" });
        }

        return TypedResults.Ok(new DemoSessionResponse(id, SampleData.Accounts, options.Value.SamplePassword, options.Value.IdleMinutes));
    }

    private static Ok<IReadOnlyList<DemoEmail>> Inbox(DemoEmailTransport emails) =>
        TypedResults.Ok(DemoSession.Current is { } session ? emails.InboxOf(session) : []);

    private sealed record DemoSessionResponse(string Id, IReadOnlyList<SampleAccount> Accounts, string Password, int IdleMinutes);
}

/// <summary>Builds the template on start and drops idle copies.</summary>
internal sealed partial class DemoHousekeeping(DemoDatabases databases, DemoEmailTransport emails, TimeProvider time, ILogger<DemoHousekeeping> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await databases.ResetAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogResetFailed(logger, exception);
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await databases.RemoveIdleAsync(stoppingToken);
            emails.Forget(databases.ActiveSessions);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The demo template could not be built; the first visitor tries again.")]
    private static partial void LogResetFailed(ILogger logger, Exception exception);
}
