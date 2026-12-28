using System.Net;
using System.Net.Http.Json;
using SupportDesk.Api.IntegrationTests.Desk;

namespace SupportDesk.Api.IntegrationTests.Billing;

/// <summary>
/// Paying for a plan through the simulated provider: an owner starts a checkout, the payment page takes
/// a test card, and the plan changes only when the provider's signed event arrives.
/// </summary>
public sealed class SimulatedPaymentTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Paying_with_the_test_card_moves_the_desk_to_the_plan_for_each_seat()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var desk = await owner.Client.CreateDeskAsync();
        using var agent = (await api.AddMemberAsync(desk)).Client;

        var checkout = await StartAsync(owner.Client, desk, "team");
        using var browser = api.CreateClient();
        var page = await browser.GetFromJsonAsync<ProviderCheckoutResponse>($"/v1/billing/simulated/checkouts/{checkout.Id}", Token);
        var paid = await PayAsync(browser, checkout.Id, "4242 4242 4242 4242");

        Assert.Equal((2, 38m), (checkout.Seats, checkout.Amount));
        Assert.False(page!.Completed);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var billing = await Eventually.HoldsAsync(() => BillingAsync(owner.Client, desk), item => item.Plan.Id == "team");
        Assert.Equal(("active", "simulated"), (billing.Status, billing.Provider));
        Assert.NotNull(billing.CurrentPeriodEnd);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task A_declined_card_changes_nothing()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var desk = await owner.Client.CreateDeskAsync();
        var checkout = await StartAsync(owner.Client, desk, "team");
        using var browser = api.CreateClient();

        var declined = await PayAsync(browser, checkout.Id, "4000 0000 0000 0002");
        var unknownCard = await PayAsync(browser, checkout.Id, "1234 5678 9012 3456");

        Assert.Equal(HttpStatusCode.PaymentRequired, declined.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownCard.StatusCode);
        Assert.Equal(BillingTests.UnlimitedPlan, (await BillingAsync(owner.Client, desk)).Plan.Id);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task Only_owners_start_a_checkout_and_only_for_a_paid_plan()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var desk = await owner.Client.CreateDeskAsync();
        using var admin = (await api.AddMemberAsync(desk, OrganizationRoles.Admin)).Client;
        using var browser = api.CreateClient();

        var byAdmin = await admin.PostAsJsonAsync($"/v1/organizations/{desk.Id}/billing/checkout", new { planId = "team" }, Token);
        var freePlan = await owner.Client.PostAsJsonAsync($"/v1/organizations/{desk.Id}/billing/checkout", new { planId = "free" }, Token);
        var unknownCheckout = await browser.GetAsync($"/v1/billing/simulated/checkouts/cs_sim_{Guid.NewGuid():N}", Token);

        Assert.Equal(HttpStatusCode.Forbidden, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, freePlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownCheckout.StatusCode);
        owner.Client.Dispose();
    }

    private static async Task<CheckoutResponse> StartAsync(HttpClient owner, TestDesk desk, string planId)
    {
        var response = await owner.PostAsJsonAsync($"/v1/organizations/{desk.Id}/billing/checkout", new { planId }, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CheckoutResponse>(Token))!;
    }

    private static Task<HttpResponseMessage> PayAsync(HttpClient browser, string checkoutId, string card) =>
        browser.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkoutId}/pay", new { cardNumber = card, expiry = "12/30", cvc = "123" }, Token);

    private static async Task<BillingResponse> BillingAsync(HttpClient owner, TestDesk desk) =>
        (await owner.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{desk.Id}/billing", Token))!;
}
