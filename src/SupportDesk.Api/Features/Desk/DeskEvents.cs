using Microsoft.EntityFrameworkCore;

namespace SupportDesk.Api.Features.Desk;

/// <summary>A ticket in an event. <c>OrganizationId</c> names the desk, so a client in several desks knows which one changed.</summary>
public sealed record TicketEventData(Guid OrganizationId, Guid TicketId, int Number, string Subject, string Status, string Priority, string? AssigneeId, DateTimeOffset LastActivityAt);

/// <summary>A new message in an event; <c>Internal</c> marks an internal note.</summary>
public sealed record MessageEventData(TicketEventData Ticket, Guid MessageId, string AuthorName, bool Internal);

/// <summary>
/// Tells every agent of the desk about a ticket change, live. Ekin's real-time channels address one
/// user (or everyone on the server), not an organization, so the event goes to each member in turn.
/// Customers have no account and get no events; their page reloads the ticket instead.
/// </summary>
internal sealed class DeskEvents(AppDbContext db, AppEvents events)
{
    public Task TicketChangedAsync(string type, Ticket ticket, CancellationToken cancellationToken) =>
        PublishAsync(ticket.OrganizationId, type, Data(ticket), cancellationToken);

    public Task MessageAddedAsync(Ticket ticket, TicketMessage message, CancellationToken cancellationToken) =>
        PublishAsync(ticket.OrganizationId, AppEventTypes.TicketMessage, new MessageEventData(Data(ticket), message.Id, message.AuthorName, message.IsInternal), cancellationToken);

    public static TicketEventData Data(Ticket ticket) => new(
        ticket.OrganizationId, ticket.Id, ticket.Number, ticket.Subject, TicketContracts.Name(ticket.Status), TicketContracts.Name(ticket.Priority), ticket.AssigneeId, ticket.LastActivityAt);

    private async Task PublishAsync(Guid organizationId, string type, object data, CancellationToken cancellationToken)
    {
        var members = await db.Memberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId)
            .Select(membership => membership.UserId)
            .ToListAsync(cancellationToken);
        foreach (var userId in members)
        {
            await events.PublishAsync(new AppEvent(type, userId, data), cancellationToken);
        }
    }
}

internal static class DeskEventTypes
{
    public const string TicketCreated = AppEventTypes.TicketCreated;
    public const string TicketUpdated = AppEventTypes.TicketUpdated;
}
