using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace SupportDesk.Api.Features.Desk;

/// <summary>
/// Finds desks and tickets and shapes what agents and customers see. The two public entry points
/// (<see cref="EnterBySlugAsync"/>, <see cref="EnterByTokenAsync"/>) resolve the organization from
/// the help page's address or the customer's link and enter it, as <see cref="TenantResolution"/>
/// does for signed-in requests; everything after that runs inside the tenant filter.
/// </summary>
internal sealed class TicketReader(AppDbContext db, TenantContext tenant, OrganizationDirectory organizations)
{
    private static readonly string[] _historyFields = [nameof(Ticket.Status), nameof(Ticket.Priority), nameof(Ticket.AssigneeId), nameof(Ticket.Subject)];

    public async Task<HelpDesk?> EnterBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        if (slug.Length is < HelpDesk.SlugMinLength or > HelpDesk.SlugMaxLength)
        {
            return null;
        }

        var desk = await db.HelpDesks.IgnoreQueryFilters([TenantFilter.Name]).AsNoTracking().FirstOrDefaultAsync(item => item.Slug == slug, cancellationToken);
        return desk is not null && await EnterAsync(desk.OrganizationId, cancellationToken) ? desk : null;
    }

    /// <summary>The ticket behind a customer link, or null for an unknown, malformed or suspended one (all answer 404).</summary>
    public async Task<Ticket?> EnterByTokenAsync(string token, CancellationToken cancellationToken, bool tracked = false)
    {
        if (!TicketLinks.LooksValid(token))
        {
            return null;
        }

        var hash = TicketLinks.Hash(token);
        var found = await db.Tickets.IgnoreQueryFilters([TenantFilter.Name]).AsNoTracking()
            .Where(ticket => ticket.AccessTokenHash == hash)
            .Select(ticket => new { ticket.Id, ticket.OrganizationId })
            .FirstOrDefaultAsync(cancellationToken);
        if (found is null || !await EnterAsync(found.OrganizationId, cancellationToken))
        {
            return null;
        }

        var tickets = tracked ? db.Tickets : db.Tickets.AsNoTracking();
        return await tickets.FirstOrDefaultAsync(ticket => ticket.Id == found.Id, cancellationToken);
    }

    public async Task<Ticket?> FindAsync(int number, bool tracked, CancellationToken cancellationToken)
    {
        var tickets = tracked ? db.Tickets : db.Tickets.AsNoTracking();
        return await tickets.FirstOrDefaultAsync(ticket => ticket.Number == number, cancellationToken);
    }

    public async Task<CustomerTicketResponse> CustomerViewAsync(Ticket ticket, CancellationToken cancellationToken)
    {
        var desk = await db.HelpDesks.AsNoTracking().FirstAsync(cancellationToken);
        var messages = await MessagesAsync(ticket.Id, includeInternal: false, cancellationToken);
        return new CustomerTicketResponse(desk.Name, ticket.Number, ticket.Subject, TicketContracts.Name(ticket.Status), ticket.OpenedAt, ticket.CustomerName, messages);
    }

    public async Task<TicketResponse> AgentViewAsync(Ticket ticket, CancellationToken cancellationToken)
    {
        var names = await NamesAsync(cancellationToken);
        var messages = await MessagesAsync(ticket.Id, includeInternal: true, cancellationToken);
        var history = await HistoryAsync(ticket, names, cancellationToken);
        return new TicketResponse(
            ticket.Id, ticket.Number, ticket.Subject, ticket.CustomerName, ticket.CustomerEmail, TicketContracts.Name(ticket.Status), TicketContracts.Name(ticket.Priority),
            Agent(ticket.AssigneeId, names), ticket.OpenedAt, ticket.LastActivityAt, ticket.Version, messages, history);
    }

    public async Task<PagedResult<TicketSummaryResponse>> ListAsync(
        string userId, string status, string? assignee, string? priority, string? text, int page, int pageSize, CancellationToken cancellationToken)
    {
        var tickets = db.Tickets.AsNoTracking();
        tickets = status switch
        {
            "active" => tickets.Where(ticket => ticket.Status == TicketStatus.Open || ticket.Status == TicketStatus.Pending),
            "all" => tickets,
            _ => tickets.Where(ticket => ticket.Status == TicketContracts.ParseStatus(status)),
        };
        tickets = assignee switch
        {
            null or "" => tickets,
            "me" => tickets.Where(ticket => ticket.AssigneeId == userId),
            "unassigned" => tickets.Where(ticket => ticket.AssigneeId == null),
            _ => tickets.Where(ticket => ticket.AssigneeId == assignee),
        };
        if (TicketContracts.ParsePriority(priority) is { } wanted)
        {
            tickets = tickets.Where(ticket => ticket.Priority == wanted);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            // Like ignores case through the database's default collation.
            var pattern = $"%{EscapeLike(text.Trim())}%";
            tickets = int.TryParse(text.Trim().TrimStart('#'), out var number)
                ? tickets.Where(ticket => ticket.Number == number || EF.Functions.Like(ticket.Subject, pattern, "\\"))
                : tickets.Where(ticket => EF.Functions.Like(ticket.Subject, pattern, "\\")
                    || EF.Functions.Like(ticket.CustomerName, pattern, "\\")
                    || EF.Functions.Like(ticket.CustomerEmail, pattern, "\\"));
        }

        var total = await tickets.LongCountAsync(cancellationToken);
        var items = await tickets
            .OrderByDescending(ticket => ticket.LastActivityAt)
            .ThenByDescending(ticket => ticket.Number)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .Select(ticket => new { Ticket = ticket, Messages = ticket.Messages.Count })
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(cancellationToken);
        return new PagedResult<TicketSummaryResponse>(
            [.. items.Select(item => new TicketSummaryResponse(
                item.Ticket.Id, item.Ticket.Number, item.Ticket.Subject, item.Ticket.CustomerName, item.Ticket.CustomerEmail,
                TicketContracts.Name(item.Ticket.Status), TicketContracts.Name(item.Ticket.Priority), Agent(item.Ticket.AssigneeId, names),
                item.Ticket.OpenedAt, item.Ticket.LastActivityAt, item.Messages))],
            page,
            pageSize,
            total);
    }

    public async Task<TicketCountsResponse> CountsAsync(string userId, CancellationToken cancellationToken)
    {
        var byStatus = await db.Tickets.AsNoTracking().GroupBy(ticket => ticket.Status).Select(group => new { group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        var active = db.Tickets.AsNoTracking().Where(ticket => ticket.Status == TicketStatus.Open || ticket.Status == TicketStatus.Pending);
        var mine = await active.CountAsync(ticket => ticket.AssigneeId == userId, cancellationToken);
        var unassigned = await active.CountAsync(ticket => ticket.AssigneeId == null, cancellationToken);
        int Of(TicketStatus status) => byStatus.FirstOrDefault(item => item.Key == status)?.Count ?? 0;
        return new TicketCountsResponse(Of(TicketStatus.Open), Of(TicketStatus.Pending), Of(TicketStatus.Solved), Of(TicketStatus.Closed), mine, unassigned);
    }

    /// <summary>A file on one of the ticket's messages; on public messages only unless <paramref name="includeInternal"/>.</summary>
    public Task<StoredFile?> FileAsync(Guid ticketId, Guid fileId, bool includeInternal, CancellationToken cancellationToken) =>
        db.TicketMessages.AsNoTracking()
            .Where(message => message.TicketId == ticketId && (includeInternal || !message.IsInternal))
            .SelectMany(message => message.Attachments)
            .Where(attachment => attachment.FileId == fileId)
            .Select(attachment => attachment.File)
            .FirstOrDefaultAsync(file => file != null && file.Status == FileStatus.Available, cancellationToken);

    public async Task<IReadOnlyList<TeamMemberResponse>> TeamAsync(CancellationToken cancellationToken)
    {
        var organizationId = tenant.OrganizationId!.Value;
        var members = await db.Memberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId)
            .Join(db.Users, membership => membership.UserId, user => user.Id, (membership, user) => new { membership, user.Email })
            .GroupJoin(db.UserProfiles, item => item.membership.UserId, profile => profile.UserId, (item, profiles) => new { item.membership, item.Email, profiles })
            .SelectMany(item => item.profiles.DefaultIfEmpty(), (item, profile) => new { item.membership, item.Email, DisplayName = profile == null ? null : profile.DisplayName })
            .ToListAsync(cancellationToken);
        return [.. members
            .Select(item => new TeamMemberResponse(item.membership.UserId, DisplayName(item.DisplayName, item.Email), item.Email ?? "", item.membership.Role, item.membership.JoinedAt))
            .OrderBy(member => member.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<string> AgentNameAsync(string userId, CancellationToken cancellationToken)
    {
        var names = await NamesAsync(cancellationToken);
        return names.TryGetValue(userId, out var name) ? name : "Agent";
    }

    private async Task<bool> EnterAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var state = await organizations.StateAsync(organizationId, cancellationToken);
        if (state.Suspended || state.DeletionPending)
        {
            return false;
        }

        tenant.Enter(organizationId, settings: state.Settings);
        return true;
    }

    private async Task<IReadOnlyList<MessageResponse>> MessagesAsync(Guid ticketId, bool includeInternal, CancellationToken cancellationToken)
    {
        var messages = await db.TicketMessages.AsNoTracking()
            .Where(message => message.TicketId == ticketId && (includeInternal || !message.IsInternal))
            .Include(message => message.Attachments).ThenInclude(attachment => attachment.File)
            .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
            .ToListAsync(cancellationToken);
        return [.. messages.Select(TicketContracts.From)];
    }

    /// <summary>The ticket's changes, read from Ekin's audit history (<see cref="IAudited"/>), oldest first.</summary>
    private async Task<IReadOnlyList<HistoryResponse>> HistoryAsync(Ticket ticket, Dictionary<string, string> names, CancellationToken cancellationToken)
    {
        var entries = await db.AuditEntries.AsNoTracking()
            .Where(entry => entry.EntityType == nameof(Ticket) && entry.EntityId == ticket.Id.ToString() && entry.Action == AuditAction.Updated)
            .OrderBy(entry => entry.OccurredAt)
            .Take(200)
            .ToListAsync(cancellationToken);
        var history = new List<HistoryResponse>();
        foreach (var entry in entries)
        {
            var changes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(entry.Changes) ?? [];
            foreach (var field in _historyFields)
            {
                if (!changes.TryGetValue(field, out var change))
                {
                    continue;
                }

                var actor = entry.ActorId is { } actorId ? (names.TryGetValue(actorId, out var name) ? name : "Former member") : null;
                history.Add(new HistoryResponse(
                    entry.OccurredAt,
                    actor,
                    field == nameof(Ticket.AssigneeId) ? "assignee" : field.ToLowerInvariant(),
                    Describe(field, change.GetProperty("from"), names),
                    Describe(field, change.GetProperty("to"), names)));
            }
        }

        return history;
    }

    private static string? Describe(string field, JsonElement value, Dictionary<string, string> names)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        // The audit stores enums as their numbers.
        return field switch
        {
            nameof(Ticket.Status) when value.ValueKind == JsonValueKind.Number => TicketContracts.Name((TicketStatus)value.GetInt32()),
            nameof(Ticket.Priority) when value.ValueKind == JsonValueKind.Number => TicketContracts.Name((TicketPriority)value.GetInt32()),
            nameof(Ticket.AssigneeId) => names.TryGetValue(value.GetString() ?? "", out var name) ? name : "Former member",
            _ => value.ToString().ToLowerInvariant() is var text && field != nameof(Ticket.Subject) ? text : value.GetString(),
        };
    }

    /// <summary>Every member's display name, by user id, for this desk.</summary>
    private async Task<Dictionary<string, string>> NamesAsync(CancellationToken cancellationToken) =>
        (await TeamAsync(cancellationToken)).ToDictionary(member => member.UserId, member => member.Name, StringComparer.Ordinal);

    private static AgentRef? Agent(string? userId, Dictionary<string, string> names) =>
        userId is null ? null : new AgentRef(userId, names.TryGetValue(userId, out var name) ? name : "Former member");

    private static string DisplayName(string? displayName, string? email) =>
        !string.IsNullOrWhiteSpace(displayName) ? displayName : email is { } address ? address.Split('@')[0] : "Agent";

    private static string EscapeLike(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
