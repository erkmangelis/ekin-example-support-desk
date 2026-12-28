using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace SupportDesk.Api.Features.Desk;

internal enum TicketEmailKind
{
    /// <summary>To the customer: we got your ticket, here is your link.</summary>
    Opened,

    /// <summary>To the customer: an agent replied.</summary>
    AgentReplied,

    /// <summary>To the assignee: the customer replied.</summary>
    CustomerReplied,

    /// <summary>To the assignee: a ticket was given to you.</summary>
    Assigned,
}

/// <summary>One email to send. <paramref name="EmailId"/> is made when it is queued, so a retried job sends it once.</summary>
internal sealed record TicketEmail(Guid EmailId, Guid OrganizationId, Guid TicketId, TicketEmailKind Kind, Guid? MessageId, string? RecipientUserId);

/// <summary>Sends one ticket email, after the request that caused it.</summary>
internal sealed class SendTicketEmailJob(
    AppDbContext db,
    TenantContext tenant,
    JobIdempotency once,
    IEmailTransport transport,
    TicketEmailTemplates templates,
    UserManager<AppUser> users) : IJob<TicketEmail>
{
    public const string Name = "ticket-email";

    public async Task RunAsync(TicketEmail args, CancellationToken cancellationToken)
    {
        tenant.Enter(args.OrganizationId);
        var desk = await db.HelpDesks.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(item => item.Id == args.TicketId, cancellationToken);
        if (desk is null || ticket is null)
        {
            return;
        }

        var message = args.MessageId is { } messageId
            ? await db.TicketMessages.AsNoTracking().Include(item => item.Attachments).FirstOrDefaultAsync(item => item.Id == messageId, cancellationToken)
            : null;
        EmailMessage? email;
        if (args.Kind is TicketEmailKind.Opened or TicketEmailKind.AgentReplied)
        {
            email = message is null ? null : templates.ToCustomer(desk, ticket, message, args.Kind);
        }
        else
        {
            var recipient = args.RecipientUserId is { } userId ? await users.FindByIdAsync(userId) : null;
            email = recipient?.Email is { } address ? templates.ToAgent(desk, ticket, message, args.Kind, address) : null;
        }

        if (email is not null)
        {
            await once.RunOnceAsync(Name, args.EmailId.ToString("N"), token => transport.SendAsync(email, token), cancellationToken);
        }
    }
}

/// <summary>
/// The desk's emails: one layout with the desk's name, the message quoted, and a button. Every value
/// is HTML-encoded; Ekin's <see cref="EmailTemplates"/> renders one paragraph per line only, so the
/// desk has its own.
/// </summary>
internal sealed class TicketEmailTemplates(TicketLinks links)
{
    public EmailMessage ToCustomer(HelpDesk desk, Ticket ticket, TicketMessage message, TicketEmailKind kind)
    {
        var opened = kind == TicketEmailKind.Opened;
        var subject = opened ? $"[#{ticket.Number}] We got your message: {ticket.Subject}" : $"[#{ticket.Number}] New reply: {ticket.Subject}";
        var intro = opened
            ? $"Thanks, {ticket.CustomerName}. Your request #{ticket.Number} is with the {desk.Name} team. We will answer here and by email."
            : $"{message.AuthorName} from {desk.Name} replied to your request #{ticket.Number}.";
        return Render(ticket.CustomerEmail, desk.Name, subject, intro, message, ("View or reply", links.UrlFor(ticket)),
            "Keep this email: the link opens your request without an account. Anyone with the link can read it.");
    }

    public EmailMessage ToAgent(HelpDesk desk, Ticket ticket, TicketMessage? message, TicketEmailKind kind, string to)
    {
        var assigned = kind == TicketEmailKind.Assigned;
        var subject = assigned ? $"[#{ticket.Number}] Assigned to you: {ticket.Subject}" : $"[#{ticket.Number}] {ticket.CustomerName} replied: {ticket.Subject}";
        var intro = assigned
            ? $"Ticket #{ticket.Number} from {ticket.CustomerName} is now yours."
            : $"{ticket.CustomerName} replied to ticket #{ticket.Number}.";
        return Render(to, desk.Name, subject, intro, message, ("Open ticket", links.AgentUrlFor(ticket)), "You get this because the ticket is assigned to you.");
    }

    private static EmailMessage Render(string to, string deskName, string subject, string intro, TicketMessage? message, (string Label, string Url) action, string footer)
    {
        var html = HtmlEncoder.Default;
        var files = message?.Attachments.Count ?? 0;
        var filesLine = files == 0 ? "" : files == 1 ? "1 file attached." : $"{files} files attached.";
        var text = $"{intro}\n\n";
        var quoted = "";
        if (message is not null)
        {
            text += $"{message.AuthorName} wrote:\n{message.Body}\n\n";
            var body = string.Join("<br>", message.Body.Split('\n').Select(line => html.Encode(line.TrimEnd('\r'))));
            quoted = $"""
                <div style="margin:20px 0;padding:14px 16px;border-left:3px solid #4f46e5;background:#f6f7fb;border-radius:4px">
                <div style="font-size:13px;color:#555;margin-bottom:6px">{html.Encode(message.AuthorName)}</div>
                <div>{body}</div>
                {(filesLine.Length > 0 ? $"<div style=\"font-size:13px;color:#555;margin-top:8px\">{html.Encode(filesLine)}</div>" : "")}
                </div>
                """;
        }

        if (filesLine.Length > 0)
        {
            text += $"{filesLine}\n\n";
        }

        text += $"{action.Label}: {action.Url}\n\n{footer}\n\n{deskName}";
        var htmlBody = $"""
            <!doctype html>
            <html>
            <body style="margin:0;background:#f3f4f6;font-family:-apple-system,Segoe UI,Roboto,sans-serif;color:#1f2330;line-height:1.55">
            <div style="max-width:560px;margin:0 auto;padding:24px">
            <div style="font-weight:600;font-size:15px;margin-bottom:16px">{html.Encode(deskName)}</div>
            <div style="background:#fff;border-radius:8px;padding:24px;border:1px solid #e5e7eb">
            <p style="margin:0">{html.Encode(intro)}</p>
            {quoted}
            <p style="margin:24px 0 0"><a href="{html.Encode(action.Url)}" style="display:inline-block;background:#4f46e5;color:#fff;text-decoration:none;padding:10px 18px;border-radius:6px;font-weight:600">{html.Encode(action.Label)}</a></p>
            </div>
            <p style="font-size:12px;color:#6b7280;margin:16px 4px 0">{html.Encode(footer)}</p>
            </div>
            </body>
            </html>
            """;
        return new EmailMessage(to, subject, text, htmlBody);
    }
}

/// <summary>Closes solved tickets the customer did not answer within <see cref="DeskOptions.AutoCloseDays"/>, desk by desk.</summary>
internal sealed partial class AutoCloseTicketsJob(
    AppDbContext db,
    IServiceScopeFactory scopes,
    Microsoft.Extensions.Options.IOptions<DeskOptions> options,
    TimeProvider time) : IRecurringJob
{
    public const string Name = "auto-close-tickets";

    /// <summary>Every hour, at minute 17.</summary>
    public const string Cron = "17 * * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var before = time.GetUtcNow().AddDays(-options.Value.AutoCloseDays);
        // The one place that looks across desks: which ones have tickets to close.
        var organizations = await db.Tickets.IgnoreQueryFilters([TenantFilter.Name])
            .Where(ticket => ticket.Status == TicketStatus.Solved && ticket.SolvedAt < before)
            .Select(ticket => ticket.OrganizationId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var organizationId in organizations)
        {
            await using var scope = scopes.CreateAsyncScope();
            await CloseAsync(scope.ServiceProvider, organizationId, before, cancellationToken);
        }
    }

    /// <summary>Closes one desk's due tickets, in a scope that works for that desk only.</summary>
    public static async Task<int> CloseAsync(IServiceProvider services, Guid organizationId, DateTimeOffset before, CancellationToken cancellationToken)
    {
        services.GetRequiredService<TenantContext>().Enter(organizationId);
        var db = services.GetRequiredService<AppDbContext>();
        var events = services.GetRequiredService<DeskEvents>();
        var due = await db.Tickets.Where(ticket => ticket.Status == TicketStatus.Solved && ticket.SolvedAt < before).Take(500).ToListAsync(cancellationToken);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        foreach (var ticket in due)
        {
            ticket.Status = TicketStatus.Closed;
            ticket.LastActivityAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var ticket in due)
        {
            await events.TicketChangedAsync(DeskEventTypes.TicketUpdated, ticket, cancellationToken);
        }

        if (due.Count > 0)
        {
            var logger = services.GetRequiredService<ILogger<AutoCloseTicketsJob>>();
            LogClosed(logger, due.Count, organizationId);
        }

        return due.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Closed {Count} solved tickets in {OrganizationId}")]
    private static partial void LogClosed(ILogger logger, int count, Guid organizationId);
}
