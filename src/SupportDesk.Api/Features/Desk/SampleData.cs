using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace SupportDesk.Api.Features.Desk;

/// <summary>
/// Two made-up companies with their teams, tickets, notes and files: Northwind Cloud (a software
/// company on the Team plan) and Brightlane Hardware (a small shop on the Free plan). Ana works in
/// both, to show one person in two desks. Used by the development seed and by the demo's template.
/// </summary>
internal static class SampleData
{
    public const string OwnerEmail = "maya@northwind.example";

    /// <summary>The sample accounts, for the demo's sign-in page.</summary>
    public static readonly SampleAccount[] Accounts =
    [
        new("maya@northwind.example", "Maya Chen", "Owner of Northwind Cloud"),
        new("leo@northwind.example", "Leo Park", "Admin at Northwind Cloud"),
        new("ana@northwind.example", "Ana Silva", "Agent at Northwind Cloud and Brightlane"),
        new("sam@northwind.example", "Sam Okafor", "Agent at Northwind Cloud"),
        new("jonas@brightlane.example", "Jonas Weber", "Owner of Brightlane Hardware"),
    ];

    /// <summary>Whether the sample is already there, so a restart does not add it twice.</summary>
    public static Task<bool> ExistsAsync(AppDbContext db, CancellationToken cancellationToken) =>
        db.HelpDesks.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(desk => desk.Slug == "northwind", cancellationToken);

    /// <param name="newScope">Makes a scope for one piece of the work: each desk is filled in a scope that works for that desk only.</param>
    /// <param name="password">The password of every sample account.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static async Task SeedAsync(Func<AsyncServiceScope> newScope, string password, CancellationToken cancellationToken)
    {
        var users = new Dictionary<string, string>(StringComparer.Ordinal);
        DateTimeOffset now;
        await using (var scope = newScope())
        {
            var services = scope.ServiceProvider;
            now = services.GetRequiredService<TimeProvider>().GetUtcNow();
            var userManager = services.GetRequiredService<UserManager<AppUser>>();
            var db = services.GetRequiredService<AppDbContext>();
            foreach (var account in Accounts)
            {
                var user = new AppUser { UserName = account.Email, Email = account.Email, EmailConfirmed = true };
                var created = await userManager.CreateAsync(user, password);
                if (!created.Succeeded)
                {
                    throw new InvalidOperationException($"Could not create {account.Email}: {string.Join("; ", created.Errors.Select(error => error.Description))}");
                }

                users[account.Name.Split(' ')[0]] = user.Id;
                db.UserProfiles.Add(new UserProfile { UserId = user.Id, DisplayName = account.Name, UpdatedAt = now });
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var northwind = Guid.CreateVersion7(now.AddDays(-90));
        var brightlane = Guid.CreateVersion7(now.AddDays(-30));
        await DeskAsync(newScope, northwind, "Northwind Cloud", "northwind", "We answer within one working day, Monday to Friday, 9:00 to 18:00 CET.",
            [("Maya", OrganizationRoles.Owner), ("Leo", OrganizationRoles.Admin), ("Ana", OrganizationRoles.Member), ("Sam", OrganizationRoles.Member)],
            users, _northwindTickets, now, cancellationToken);
        await DeskAsync(newScope, brightlane, "Brightlane Hardware", "brightlane", "Questions about an order or a product? Write to us.",
            [("Jonas", OrganizationRoles.Owner), ("Ana", OrganizationRoles.Member)],
            users, _brightlaneTickets, now, cancellationToken);

        await using (var scope = newScope())
        {
            var billing = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
            billing.Subscriptions.Add(new Subscription
            {
                OrganizationId = northwind,
                PlanId = "team",
                Status = SubscriptionStatus.Active,
                Provider = SimulatedPayments.Provider,
                CustomerId = $"cus_sim_{northwind:N}",
                ProviderSubscriptionId = $"sub_sim_{northwind:N}",
                CurrentPeriodEnd = now.AddDays(19),
                UpdatedAt = now,
            });
            billing.Usage.Add(new UsageCounter { OrganizationId = brightlane, Meter = Meters.Tickets, PeriodStart = Entitlements.PeriodStart(now), Quantity = _brightlaneTickets.Length });
            billing.Usage.Add(new UsageCounter { OrganizationId = northwind, Meter = Meters.Tickets, PeriodStart = Entitlements.PeriodStart(now), Quantity = _northwindTickets.Length });
            await billing.SaveChangesAsync(cancellationToken);
        }
    }

    private static async Task DeskAsync(
        Func<AsyncServiceScope> newScope,
        Guid organizationId,
        string name,
        string slug,
        string greeting,
        (string Person, string Role)[] team,
        Dictionary<string, string> users,
        SampleTicket[] tickets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var scope = newScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var links = services.GetRequiredService<TicketLinks>();
        var storage = services.GetRequiredService<IObjectStorage>();
        services.GetRequiredService<TenantContext>().Enter(organizationId);

        db.Organizations.Add(new Organization { Id = organizationId, Name = name });
        foreach (var (person, role) in team)
        {
            db.Memberships.Add(new Membership { OrganizationId = organizationId, UserId = users[person], Role = role, JoinedAt = now.AddDays(-60) });
        }

        db.HelpDesks.Add(new HelpDesk { OrganizationId = organizationId, Name = name, Slug = slug, Greeting = greeting, CreatedAt = now.AddDays(-60) });

        for (var index = 0; index < tickets.Length; index++)
        {
            var sample = tickets[index];
            var opened = now.AddHours(-sample.HoursAgo);
            var (_, hash, protectedToken) = links.New();
            var ticket = new Ticket
            {
                Id = Guid.CreateVersion7(opened),
                Number = index + 1,
                Subject = sample.Subject,
                CustomerName = sample.Customer,
                CustomerEmail = $"{sample.Customer.Split(' ')[0].ToLowerInvariant()}@{sample.Domain}",
                Status = sample.Status,
                Priority = sample.Priority,
                AssigneeId = sample.Assignee is { } assignee ? users[assignee] : null,
                AccessTokenHash = hash,
                AccessTokenProtected = protectedToken,
                OpenedAt = opened,
                LastActivityAt = opened,
                SolvedAt = sample.Status == TicketStatus.Solved ? now.AddHours(-sample.HoursAgo / 3) : null,
            };

            var at = opened;
            for (var lineIndex = 0; lineIndex < sample.Conversation.Length; lineIndex++)
            {
                var line = sample.Conversation[lineIndex];
                if (lineIndex > 0)
                {
                    at = at.AddMinutes(line.MinutesLater > 0 ? line.MinutesLater : 47);
                    at = at > now ? now.AddMinutes(-5) : at;
                }

                var agent = line.Who is "customer" ? null : line.Who;
                var message = new TicketMessage
                {
                    Id = Guid.CreateVersion7(at),
                    TicketId = ticket.Id,
                    Author = agent is null ? MessageAuthor.Customer : MessageAuthor.Agent,
                    AuthorUserId = agent is null ? null : users[agent],
                    AuthorName = agent is null ? sample.Customer : Accounts.First(account => account.Name.StartsWith(agent, StringComparison.Ordinal)).Name,
                    Body = line.Text,
                    IsInternal = line.Internal,
                    CreatedAt = at,
                };
                if (line.File is { } file)
                {
                    var record = await StoreAsync(storage, file, agent is null ? $"customer:{ticket.Id:N}" : "sample", at, cancellationToken);
                    db.Files.Add(record);
                    message.Attachments.Add(new TicketAttachment { MessageId = message.Id, FileId = record.Id, File = record });
                }

                ticket.Messages.Add(message);
                ticket.LastActivityAt = at;
            }

            db.Tickets.Add(ticket);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Makes a sample file and stores it as an available file. Owned by no user, so no visitor can delete the shared object.</summary>
    private static async Task<StoredFile> StoreAsync(IObjectStorage storage, SampleFile file, string ownerId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var (bytes, type) = file.Kind == "png" ? (Screenshot(file.Caption), FileSignatures.Png) : (Encoding.UTF8.GetBytes(file.Caption), FileSignatures.Text);
        var record = new StoredFile
        {
            Id = Guid.CreateVersion7(at),
            OwnerId = ownerId,
            FileName = file.Name,
            ContentType = type,
            Size = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Status = FileStatus.Available,
        };
        using var content = new MemoryStream(bytes);
        await storage.PutAsync(record.ObjectKey, content, type, cancellationToken);
        return record;
    }

    /// <summary>A plain picture of an error dialog, so the sample screenshots open as real images.</summary>
    private static byte[] Screenshot(string caption)
    {
        using var bitmap = new SKBitmap(640, 360);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(0xF3, 0xF4, 0xF6));
        using var panel = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(120, 90, 520, 270), 10, 10, panel);
        using var bar = new SKPaint { Color = new SKColor(0xDC, 0x26, 0x26), IsAntialias = true };
        canvas.DrawRect(new SKRect(120, 90, 520, 130), bar);
        using var font = new SKFont(SKTypeface.Default, 18);
        using var ink = new SKPaint { Color = new SKColor(0x1F, 0x23, 0x30), IsAntialias = true };
        using var light = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawText("Error", 140, 117, SKTextAlign.Left, font, light);
        canvas.DrawText(caption, 140, 190, SKTextAlign.Left, font, ink);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        return encoded.ToArray();
    }

    private static readonly SampleTicket[] _northwindTickets =
    [
        new("Can't log in after password reset", "Olivia Brown", "fabrikam.example", TicketStatus.Open, TicketPriority.High, null, 2,
        [
            new("customer", "Hi, I reset my password this morning and now the login page just reloads. I tried Chrome and Firefox. Screenshot attached.", File: new("png", "login-error.png", "Session could not be created (code 4012)")),
        ]),
        new("Invoice shows the wrong VAT number", "Lukas Novak", "contoso.example", TicketStatus.Open, TicketPriority.Normal, "Ana", 5,
        [
            new("customer", "Our December invoice has our old VAT number. Could you send a corrected one? The right number is CZ 699 001 234."),
            new("Ana", "Finance can reissue it; checking whether the old number is also on November's.", Internal: true, MinutesLater: 30),
        ]),
        new("Export to CSV times out", "Grace Kim", "tailspin.example", TicketStatus.Pending, TicketPriority.Normal, "Sam", 26,
        [
            new("customer", "Exporting the last 12 months to CSV fails after about a minute with a timeout. Smaller ranges work."),
            new("Sam", "Thanks Grace. Could you tell me roughly how many rows the 12 months have? While we look, exporting quarter by quarter will work.", MinutesLater: 95),
            new("Sam", "Reproduced on staging with 400k rows. Filed ENG-2291.", Internal: true, MinutesLater: 20),
        ]),
        new("Feature request: dark mode", "Diego Ramos", "wingtip.example", TicketStatus.Solved, TicketPriority.Low, "Leo", 120,
        [
            new("customer", "Love the product. Any plans for a dark mode? We work late."),
            new("Leo", "It's on our roadmap for the spring release. I'll mark this solved for now; reply here any time and it opens again.", MinutesLater: 240),
        ]),
        new("API rate limit is lower than the docs say", "Hannah Weiss", "adatum.example", TicketStatus.Open, TicketPriority.Urgent, "Leo", 1,
        [
            new("customer", "We get HTTP 429 after 60 requests a minute, but the docs promise 600 on the Business plan. Our sync is failing. Log attached.", File: new("txt", "sync.log", "12:00:01 GET /v2/orders 200\n12:00:58 GET /v2/orders 429 Too Many Requests\nRetry-After: 60\n")),
            new("Leo", "Their key is still on the Team limits after the upgrade. Asking platform to move it.", Internal: true, MinutesLater: 15),
        ]),
        new("How do I add a second admin?", "Tom Becker", "litware.example", TicketStatus.Closed, TicketPriority.Low, "Ana", 400,
        [
            new("customer", "Where do I give a colleague admin rights?"),
            new("Ana", "Settings, Team, then the role next to their name. Only owners can make someone an owner.", MinutesLater: 60),
            new("customer", "Found it, thanks!", MinutesLater: 300),
        ]),
        new("Webhook deliveries stopped yesterday", "Priya Raman", "proseware.example", TicketStatus.Open, TicketPriority.High, null, 8,
        [
            new("customer", "Since about 17:00 yesterday our endpoint receives no webhooks. Nothing changed on our side. Endpoint answers 200 to a manual test."),
        ]),
        new("Cancel our trial", "Marek Zielinski", "fourthcoffee.example", TicketStatus.Pending, TicketPriority.Normal, "Maya", 50,
        [
            new("customer", "Please cancel our trial; we went with an in-house tool."),
            new("Maya", "Done, nothing will be charged. Could you share what was missing? It helps us a lot.", MinutesLater: 120),
        ]),
        new("Two-factor codes rejected", "Chloe Martin", "northridge.example", TicketStatus.Solved, TicketPriority.High, "Sam", 70,
        [
            new("customer", "My authenticator codes are always wrong."),
            new("Sam", "That usually means the phone's clock is off. Could you turn on automatic time and try again?", MinutesLater: 35),
            new("customer", "That was it. Works now.", MinutesLater: 50),
        ]),
        new("Data residency in the EU?", "Jan de Vries", "contoso.example", TicketStatus.Open, TicketPriority.Normal, null, 30,
        [
            new("customer", "Before we sign: is our data stored in the EU, and can we get your DPA?"),
        ]),
    ];

    private static readonly SampleTicket[] _brightlaneTickets =
    [
        new("Order 10482 arrived damaged", "Emma Wilson", "mail.example", TicketStatus.Open, TicketPriority.High, "Jonas", 4,
        [
            new("customer", "The drill case was cracked and one battery is missing. Photo attached.", File: new("png", "parcel.png", "Case cracked, battery slot empty")),
        ]),
        new("Which drill bits fit the BX-20?", "Noah Fischer", "mail.example", TicketStatus.Pending, TicketPriority.Low, "Ana", 20,
        [
            new("customer", "Do the 6 mm masonry bits from your shop fit the BX-20 hammer drill?"),
            new("Ana", "Yes, any SDS-plus bit fits the BX-20, including our 6 mm masonry set.", MinutesLater: 90),
        ]),
        new("Return label not working", "Sofia Rossi", "mail.example", TicketStatus.Open, TicketPriority.Normal, null, 10,
        [
            new("customer", "The return label link says it expired. I asked for it two days ago."),
        ]),
    ];

    private sealed record SampleTicket(string Subject, string Customer, string Domain, TicketStatus Status, TicketPriority Priority, string? Assignee, int HoursAgo, SampleLine[] Conversation);

    private sealed record SampleLine(string Who, string Text, bool Internal = false, int MinutesLater = 0, SampleFile? File = null);

    private sealed record SampleFile(string Kind, string Name, string Caption);
}

internal sealed record SampleAccount(string Email, string Name, string Description);
