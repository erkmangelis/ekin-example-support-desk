using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace SupportDesk.Api.Features.Billing;

public sealed record StartCheckoutRequest
{
    [Required]
    [StringLength(Subscription.PlanIdMaxLength)]
    public string PlanId { get; init; } = "";
}

/// <summary>A checkout the owner started. Its <c>Url</c> is the provider's payment page, in this app <c>/pay/{id}</c>.</summary>
public sealed record CheckoutResponse(string Id, string Url, string PlanId, int Seats, decimal Amount, string Currency);

/// <summary>What the provider's payment page shows. Holding the checkout id is what lets a browser open it, as with a hosted checkout page.</summary>
public sealed record ProviderCheckoutResponse(string Id, string Organization, string PlanName, int Seats, decimal PricePerSeat, decimal Amount, string Currency, bool Completed);

public sealed record PayRequest
{
    [Required]
    [StringLength(23, MinimumLength = 12)]
    public string CardNumber { get; init; } = "";

    [Required]
    [RegularExpression("^(0[1-9]|1[0-2])/[0-9]{2}$")]
    public string Expiry { get; init; } = "";

    [Required]
    [RegularExpression("^[0-9]{3,4}$")]
    public string Cvc { get; init; } = "";
}

public sealed record PaidResponse(string Status, string ReturnUrl);

/// <summary>The signed event the simulated provider sends after a payment, as Stripe or iyzico would.</summary>
internal sealed record SimulatedEvent(string EventId, string Type, string CheckoutId, string SubscriptionId, DateTimeOffset CreatedAt);

/// <summary>The job argument: the event, sealed with the app's data protection keys, so only this app's provider side can have made it.</summary>
internal sealed record SimulatedDelivery(string Payload);

/// <summary>
/// A payment provider that charges nothing, so the paid plans can be tried end to end without a
/// card or an account anywhere. It follows a real provider's steps: the owner starts a checkout, the
/// provider's payment page takes a test card, the provider sends a signed event, and the event, never
/// the client, changes the subscription. Swap it for Ekin's <c>--billing stripe</c> or <c>iyzico</c>
/// in a real deployment; the subscription table and <see cref="Entitlements"/> stay the same.
/// </summary>
internal static class SimulatedPayments
{
    public const string Provider = "simulated";

    /// <summary>A test card that always pays.</summary>
    public const string SuccessCard = "4242424242424242";

    /// <summary>A test card the bank always declines.</summary>
    public const string DeclinedCard = "4000000000000002";

    private const string Purpose = "SupportDesk.SimulatedProvider.Event.v1";

    public static IServiceCollection AddSimulatedPayments(this IServiceCollection services)
    {
        services.AddScoped<DeliverSimulatedEventJob>();
        services.AddScoped<RenewSimulatedSubscriptionsJob>();
        services.AddRecurringJob<RenewSimulatedSubscriptionsJob>(RenewSimulatedSubscriptionsJob.Name, RenewSimulatedSubscriptionsJob.Cron);
        return services;
    }

    /// <summary>The app's side: owners start a checkout and cancel.</summary>
    public static RouteGroupBuilder MapSimulatedCheckoutEndpoints(this RouteGroupBuilder organization)
    {
        organization.MapPost("/checkout", StartCheckoutAsync).NotWhileImpersonating().WithName("StartCheckout").WithSummary("Start paying for a plan (owners)");
        organization.MapPost("/cancel", CancelAsync).NotWhileImpersonating().WithName("CancelSubscription").WithSummary("Stop the paid plan at the end of the period (owners)");
        return organization;
    }

    /// <summary>The provider's side, which a real deployment would not host: its payment page.</summary>
    public static RouteGroupBuilder MapSimulatedProviderEndpoints(this RouteGroupBuilder billing)
    {
        var provider = billing.MapGroup("/simulated/checkouts/{checkoutId}").WithTags("Simulated payment provider").AllowAnonymous();
        provider.MapGet("/", GetCheckoutAsync).WithName("GetSimulatedCheckout").WithSummary("The simulated provider's payment page: what is being bought");
        provider.MapPost("/pay", PayAsync).RequireRateLimiting(DeskEndpoints.PublicReplyLimit).WithName("PaySimulatedCheckout").WithSummary("Pay with a test card: 4242 4242 4242 4242 pays, 4000 0000 0000 0002 is declined");
        return billing;
    }

    private static async Task<Results<Ok<CheckoutResponse>, NotFound, ProblemHttpResult, ValidationProblem>> StartCheckoutAsync(
        Guid id,
        StartCheckoutRequest request,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        AppDbContext db,
        BillingDbContext billing,
        PlanCatalog plans,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var membership = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return Problem(StatusCodes.Status403Forbidden, "owners_only", "Owners only", "Only an owner of the organization can change what it pays.");
        }

        if (plans.Find(request.PlanId) is not { Purchasable: true } plan)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["planId"] = [$"PlanId must be one of: {string.Join(", ", plans.All.Where(item => item.Purchasable).Select(item => item.Id))}."],
            });
        }

        var now = time.GetUtcNow();
        var seats = (int)Math.Max(1, await BillingEndpoints.SeatsUsedAsync(db, id, now, cancellationToken));
        if (plan.LimitFor(Meters.Members) is { } maxSeats && seats > maxSeats)
        {
            return Problem(StatusCodes.Status409Conflict, "too_many_members", "Too many members", $"This plan allows {maxSeats} members. Remove members or invitations first.");
        }

        var checkout = new CheckoutSession
        {
            Provider = Provider,
            Id = $"cs_sim_{RandomNumberGenerator.GetHexString(32, lowercase: true)}",
            OrganizationId = id,
            PlanId = plan.Id,
            StartedBy = user.GetUserId(),
            StartedAt = now,
        };
        billing.Checkouts.Add(checkout);
        await billing.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new CheckoutResponse(checkout.Id, $"/pay/{checkout.Id}", plan.Id, seats, plan.PricePerSeat * seats, plans.Currency));
    }

    private static async Task<Results<Ok<BillingSummary>, NotFound, ProblemHttpResult>> CancelAsync(
        Guid id, ClaimsPrincipal user, OrganizationDirectory directory, BillingDbContext billing, TimeProvider time, CancellationToken cancellationToken)
    {
        var membership = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return Problem(StatusCodes.Status403Forbidden, "owners_only", "Owners only", "Only an owner of the organization can change what it pays.");
        }

        var subscription = await billing.Subscriptions.FirstOrDefaultAsync(item => item.OrganizationId == id && item.Provider == Provider, cancellationToken);
        if (subscription is not { IsActive: true })
        {
            return Problem(StatusCodes.Status409Conflict, "no_subscription", "No paid plan", "This organization has no paid plan to cancel.");
        }

        subscription.CancelAtPeriodEnd = true;
        subscription.UpdatedAt = time.GetUtcNow();
        subscription.UpdatedBy = user.GetUserId();
        await billing.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new BillingSummary(subscription.PlanId, subscription.CurrentPeriodEnd, subscription.CancelAtPeriodEnd));
    }

    private static async Task<Results<Ok<ProviderCheckoutResponse>, NotFound>> GetCheckoutAsync(
        string checkoutId, AppDbContext db, BillingDbContext billing, PlanCatalog plans, TimeProvider time, CancellationToken cancellationToken)
    {
        var checkout = await FindCheckoutAsync(billing, checkoutId, cancellationToken);
        if (checkout is null || plans.Find(checkout.PlanId) is not { } plan)
        {
            return TypedResults.NotFound();
        }

        var organization = await db.Organizations.AsNoTracking().Where(item => item.Id == checkout.OrganizationId).Select(item => item.Name).FirstAsync(cancellationToken);
        var seats = (int)Math.Max(1, await BillingEndpoints.SeatsUsedAsync(db, checkout.OrganizationId, time.GetUtcNow(), cancellationToken));
        return TypedResults.Ok(new ProviderCheckoutResponse(checkout.Id, organization, plan.Name, seats, plan.PricePerSeat, plan.PricePerSeat * seats, plans.Currency, checkout.CompletedAt is not null));
    }

    private static async Task<Results<Ok<PaidResponse>, NotFound, ProblemHttpResult>> PayAsync(
        string checkoutId,
        PayRequest request,
        BillingDbContext billing,
        IDataProtectionProvider protection,
        IJobQueue jobs,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var checkout = await FindCheckoutAsync(billing, checkoutId, cancellationToken);
        if (checkout is null)
        {
            return TypedResults.NotFound();
        }

        var card = new string([.. request.CardNumber.Where(char.IsAsciiDigit)]);
        if (card == DeclinedCard)
        {
            return Problem(StatusCodes.Status402PaymentRequired, "card_declined", "Card declined", "The bank declined this card. Try another card.");
        }

        if (card != SuccessCard)
        {
            return Problem(StatusCodes.Status422UnprocessableEntity, "not_a_test_card", "Use a test card", "This is a simulated payment: pay with 4242 4242 4242 4242, or 4000 0000 0000 0002 to see a decline.");
        }

        if (checkout.CompletedAt is null)
        {
            // The provider tells the app by an event after the payment, as a real one does with a webhook.
            var now = time.GetUtcNow();
            var simulated = new SimulatedEvent($"evt_sim_{RandomNumberGenerator.GetHexString(24, lowercase: true)}", "checkout.completed", checkout.Id, $"sub_sim_{checkout.OrganizationId:N}", now);
            var payload = protection.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(simulated, JsonSerializerOptions.Web));
            await jobs.EnqueueAsync<DeliverSimulatedEventJob, SimulatedDelivery>(new SimulatedDelivery(payload), cancellationToken);
        }

        return TypedResults.Ok(new PaidResponse("paid", "/app/billing?paid=1"));
    }

    /// <summary>Opens a delivery the provider sealed; null when it was not made by this app's provider side.</summary>
    internal static SimulatedEvent? Open(IDataProtectionProvider protection, string payload)
    {
        try
        {
            return JsonSerializer.Deserialize<SimulatedEvent>(protection.CreateProtector(Purpose).Unprotect(payload), JsonSerializerOptions.Web);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static Task<CheckoutSession?> FindCheckoutAsync(BillingDbContext billing, string checkoutId, CancellationToken cancellationToken) =>
        checkoutId.StartsWith("cs_sim_", StringComparison.Ordinal) && checkoutId.Length == 39
            ? billing.Checkouts.AsNoTracking().FirstOrDefaultAsync(item => item.Provider == Provider && item.Id == checkoutId, cancellationToken)
            : Task.FromResult<CheckoutSession?>(null);

    private static ProblemHttpResult Problem(int status, string code, string title, string detail) =>
        TypedResults.Problem(detail, statusCode: status, title: title, extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });
}

public sealed record BillingSummary(string PlanId, DateTimeOffset? CurrentPeriodEnd, bool CancelAtPeriodEnd);

/// <summary>
/// The app's webhook handler for the simulated provider: checks the event is the provider's, skips
/// one it handled before, and puts the organization on the plan it paid for.
/// </summary>
internal sealed class DeliverSimulatedEventJob(BillingDbContext billing, IDataProtectionProvider protection, TimeProvider time) : IJob<SimulatedDelivery>
{
    public async Task RunAsync(SimulatedDelivery args, CancellationToken cancellationToken)
    {
        if (SimulatedPayments.Open(protection, args.Payload) is not { Type: "checkout.completed" } simulated)
        {
            return;
        }

        await using var transaction = await billing.Database.BeginTransactionAsync(cancellationToken);
        if (await billing.Events.AnyAsync(item => item.Provider == SimulatedPayments.Provider && item.EventId == simulated.EventId, cancellationToken))
        {
            return;
        }

        var now = time.GetUtcNow();
        billing.Events.Add(new BillingEvent { Provider = SimulatedPayments.Provider, EventId = simulated.EventId, Type = simulated.Type, ReceivedAt = now });
        var checkout = await billing.Checkouts.FirstOrDefaultAsync(item => item.Provider == SimulatedPayments.Provider && item.Id == simulated.CheckoutId, cancellationToken);
        if (checkout is { CompletedAt: null })
        {
            checkout.CompletedAt = now;
            var subscription = await billing.Subscriptions.FirstOrDefaultAsync(item => item.OrganizationId == checkout.OrganizationId, cancellationToken);
            if (subscription is null)
            {
                subscription = new Subscription { OrganizationId = checkout.OrganizationId, PlanId = checkout.PlanId };
                billing.Subscriptions.Add(subscription);
            }

            subscription.PlanId = checkout.PlanId;
            subscription.Status = SubscriptionStatus.Active;
            subscription.Provider = SimulatedPayments.Provider;
            subscription.CustomerId = $"cus_sim_{checkout.OrganizationId:N}";
            subscription.ProviderSubscriptionId = simulated.SubscriptionId;
            subscription.CurrentPeriodEnd = now.AddMonths(1);
            subscription.CancelAtPeriodEnd = false;
            subscription.UpdatedAt = now;
            subscription.UpdatedBy = null;
        }

        await billing.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

/// <summary>The simulated provider's monthly cycle: renews paid plans (every charge succeeds) and ends cancelled ones.</summary>
internal sealed class RenewSimulatedSubscriptionsJob(BillingDbContext billing, TimeProvider time) : IRecurringJob
{
    public const string Name = "renew-simulated-subscriptions";

    /// <summary>Every hour, at minute 41.</summary>
    public const string Cron = "41 * * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var due = await billing.Subscriptions
            .Where(item => item.Provider == SimulatedPayments.Provider && item.Status == SubscriptionStatus.Active && item.CurrentPeriodEnd < now)
            .Take(500)
            .ToListAsync(cancellationToken);
        foreach (var subscription in due)
        {
            if (subscription.CancelAtPeriodEnd)
            {
                subscription.Status = SubscriptionStatus.Canceled;
            }
            else
            {
                while (subscription.CurrentPeriodEnd < now)
                {
                    subscription.CurrentPeriodEnd = subscription.CurrentPeriodEnd.Value.AddMonths(1);
                }
            }

            subscription.UpdatedAt = now;
            subscription.UpdatedBy = null;
        }

        await billing.SaveChangesAsync(cancellationToken);
    }
}
