using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace SupportDesk.Api.Features.Desk;

internal enum DeskError
{
    None,
    DeskNotFound,
    TicketNotFound,
    TicketClosed,
    TicketLimitReached,
    StorageLimitReached,
    TooManyFiles,
    FileRefused,
    AssigneeNotMember,
    Stale,
    SlugTaken,
    NotADesk,
}

/// <summary>What a desk operation did: the ticket, or why not.</summary>
internal sealed record DeskResult(DeskError Error, Ticket? Ticket = null)
{
    /// <summary>The plan's limit, for <see cref="DeskError.TicketLimitReached"/> and <see cref="DeskError.StorageLimitReached"/>.</summary>
    public long? Limit { get; init; }

    /// <summary>Why a file was refused, for <see cref="DeskError.FileRefused"/>.</summary>
    public string? Reason { get; init; }

    public static implicit operator DeskResult(DeskError error) => new(error);
}

/// <summary>A file a request carries: its name, the type the client claimed, and a seekable copy of its bytes.</summary>
internal sealed record IncomingFile(string FileName, string ContentType, Stream Content);

/// <summary>A change an agent asks for. Null leaves a field as it is; <see cref="Unassign"/> clears the assignee.</summary>
internal sealed record TicketChange(TicketStatus? Status, TicketPriority? Priority, string? AssigneeId, bool Unassign, string? Subject);

/// <summary>
/// Every write to a ticket, from customers and agents alike: numbering, the customer link, plan
/// limits, files, events and emails happen here and nowhere else. Works for the organization the
/// scope entered; endpoints only turn a <see cref="DeskError"/> into a problem with <see cref="DeskProblems"/>.
/// </summary>
internal sealed class TicketService(
    AppDbContext db,
    Entitlements entitlements,
    FileProcessor files,
    TicketLinks links,
    DeskEvents events,
    IJobQueue jobs,
    IOptions<DeskOptions> options,
    TimeProvider time)
{
    private const int NumberAttempts = 5;

    /// <summary>A customer writes in through the help page. Returns the new ticket and the link secret, which only this answer and the email carry.</summary>
    public async Task<(DeskResult Result, string? Token)> OpenAsync(
        string name, string email, string subject, string body, IReadOnlyList<IncomingFile> attachments, CancellationToken cancellationToken)
    {
        if (attachments.Count > options.Value.MaxFilesPerMessage)
        {
            return (DeskError.TooManyFiles, null);
        }

        // Counted before the ticket exists, so two at once cannot both take the plan's last one.
        if (!await entitlements.TryUseAsync(Meters.Tickets, 1, cancellationToken))
        {
            return (new DeskResult(DeskError.TicketLimitReached) { Limit = (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Tickets) }, null);
        }

        var now = time.GetUtcNow();
        var (token, hash, protectedToken) = links.New();
        var ticket = new Ticket
        {
            Id = Guid.CreateVersion7(now),
            Subject = subject.Trim(),
            CustomerName = name.Trim(),
            CustomerEmail = email.Trim(),
            Status = TicketStatus.Open,
            AccessTokenHash = hash,
            AccessTokenProtected = protectedToken,
            OpenedAt = now,
            LastActivityAt = now,
        };
        var message = NewMessage(ticket, MessageAuthor.Customer, null, ticket.CustomerName, body, isInternal: false, now);

        var stored = await StoreFilesAsync(message, attachments, ownerId: CustomerOwner(ticket), cancellationToken);
        if (stored.Error != DeskError.None)
        {
            await entitlements.ReleaseAsync(Meters.Tickets, 1, cancellationToken);
            return (stored, null);
        }

        ticket.Messages.Add(message);
        if (!await SaveWithNumberAsync(ticket, cancellationToken))
        {
            await entitlements.ReleaseAsync(Meters.Tickets, 1, cancellationToken);
            throw new InvalidOperationException("Could not number the ticket.");
        }

        await jobs.EnqueueAsync<SendTicketEmailJob, TicketEmail>(new TicketEmail(Guid.CreateVersion7(now), ticket.OrganizationId, ticket.Id, TicketEmailKind.Opened, message.Id, null), cancellationToken);
        await events.TicketChangedAsync(DeskEventTypes.TicketCreated, ticket, cancellationToken);
        return (new DeskResult(DeskError.None, ticket), token);
    }

    /// <summary>The customer answers through their link. A solved ticket opens again; a closed one refuses.</summary>
    public async Task<DeskResult> ReplyAsCustomerAsync(Ticket ticket, string body, IReadOnlyList<IncomingFile> attachments, CancellationToken cancellationToken)
    {
        if (ticket.Status == TicketStatus.Closed)
        {
            return DeskError.TicketClosed;
        }

        var now = time.GetUtcNow();
        var message = NewMessage(ticket, MessageAuthor.Customer, null, ticket.CustomerName, body, isInternal: false, now);
        var result = await AddMessageAsync(ticket, message, attachments, CustomerOwner(ticket), () =>
        {
            ticket.Status = TicketStatus.Open;
            ticket.SolvedAt = null;
        }, cancellationToken);
        if (result.Error == DeskError.None && ticket.AssigneeId is { } assignee)
        {
            await jobs.EnqueueAsync<SendTicketEmailJob, TicketEmail>(new TicketEmail(Guid.CreateVersion7(now), ticket.OrganizationId, ticket.Id, TicketEmailKind.CustomerReplied, message.Id, assignee), cancellationToken);
        }

        return result;
    }

    /// <summary>An agent replies to the customer, or writes an internal note.</summary>
    public async Task<DeskResult> ReplyAsAgentAsync(
        Ticket ticket, ClaimsPrincipal user, string authorName, string body, bool isInternal, TicketStatus? status, IReadOnlyList<IncomingFile> attachments, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var userId = user.GetUserId();
        var message = NewMessage(ticket, MessageAuthor.Agent, userId, authorName, body, isInternal, now);
        var result = await AddMessageAsync(ticket, message, attachments, userId, () =>
        {
            // A public reply hands the ticket to the customer unless the agent says otherwise.
            var next = status ?? (isInternal ? ticket.Status : TicketStatus.Pending);
            SetStatus(ticket, next, now);
            ticket.AssigneeId ??= userId;
        }, cancellationToken);
        if (result.Error == DeskError.None && !isInternal)
        {
            await jobs.EnqueueAsync<SendTicketEmailJob, TicketEmail>(new TicketEmail(Guid.CreateVersion7(now), ticket.OrganizationId, ticket.Id, TicketEmailKind.AgentReplied, message.Id, null), cancellationToken);
        }

        return result;
    }

    /// <summary>Status, priority, assignee or subject, as an agent sets them.</summary>
    public async Task<DeskResult> ChangeAsync(Ticket ticket, ClaimsPrincipal user, TicketChange change, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var previousAssignee = ticket.AssigneeId;
        if (change.AssigneeId is { } assignee && assignee != ticket.AssigneeId)
        {
            if (!await db.Memberships.AnyAsync(membership => membership.OrganizationId == ticket.OrganizationId && membership.UserId == assignee, cancellationToken))
            {
                return DeskError.AssigneeNotMember;
            }

            ticket.AssigneeId = assignee;
        }
        else if (change.Unassign)
        {
            ticket.AssigneeId = null;
        }

        if (change.Status is { } status)
        {
            SetStatus(ticket, status, now);
        }

        if (change.Priority is { } priority)
        {
            ticket.Priority = priority;
        }

        if (!string.IsNullOrWhiteSpace(change.Subject))
        {
            ticket.Subject = change.Subject.Trim();
        }

        if (!db.ChangeTracker.HasChanges())
        {
            return new DeskResult(DeskError.None, ticket);
        }

        ticket.LastActivityAt = now;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DeskError.Stale;
        }

        if (ticket.AssigneeId is { } newAssignee && newAssignee != previousAssignee && newAssignee != user.GetUserId())
        {
            await jobs.EnqueueAsync<SendTicketEmailJob, TicketEmail>(new TicketEmail(Guid.CreateVersion7(now), ticket.OrganizationId, ticket.Id, TicketEmailKind.Assigned, null, newAssignee), cancellationToken);
        }

        await events.TicketChangedAsync(DeskEventTypes.TicketUpdated, ticket, cancellationToken);
        return new DeskResult(DeskError.None, ticket);
    }

    /// <summary>Bytes of files the organization keeps, against the plan's storage limit.</summary>
    public static Task<long> StorageUsedAsync(AppDbContext db, CancellationToken cancellationToken) =>
        db.Files.Where(file => file.Status == FileStatus.Available).SumAsync(file => file.Size, cancellationToken);

    private static void SetStatus(Ticket ticket, TicketStatus status, DateTimeOffset now)
    {
        if (status == TicketStatus.Solved && ticket.Status != TicketStatus.Solved)
        {
            ticket.SolvedAt = now;
        }
        else if (status != TicketStatus.Solved)
        {
            ticket.SolvedAt = null;
        }

        ticket.Status = status;
    }

    private async Task<DeskResult> AddMessageAsync(
        Ticket ticket, TicketMessage message, IReadOnlyList<IncomingFile> attachments, string ownerId, Action change, CancellationToken cancellationToken)
    {
        if (attachments.Count > options.Value.MaxFilesPerMessage)
        {
            return DeskError.TooManyFiles;
        }

        var stored = await StoreFilesAsync(message, attachments, ownerId, cancellationToken);
        if (stored.Error != DeskError.None)
        {
            return stored;
        }

        db.TicketMessages.Add(message);
        change();
        ticket.LastActivityAt = message.CreatedAt;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The files went to storage but no record keeps them: the orphan sweep removes them.
            return DeskError.Stale;
        }

        await events.MessageAddedAsync(ticket, message, cancellationToken);
        return new DeskResult(DeskError.None, ticket);
    }

    /// <summary>Checks each file with Ekin's <see cref="FileProcessor"/> and adds the records to the message; saved with it.</summary>
    private async Task<DeskResult> StoreFilesAsync(TicketMessage message, IReadOnlyList<IncomingFile> attachments, string ownerId, CancellationToken cancellationToken)
    {
        if (attachments.Count == 0)
        {
            return DeskError.None;
        }

        var limit = (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Storage);
        if (limit is { } max && await StorageUsedAsync(db, cancellationToken) + attachments.Sum(file => file.Content.Length) > max)
        {
            return new DeskResult(DeskError.StorageLimitReached) { Limit = max };
        }

        foreach (var attachment in attachments)
        {
            var record = new StoredFile
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
                OwnerId = ownerId,
                FileName = FileEndpoints.SafeFileName(attachment.FileName),
                ContentType = attachment.ContentType,
                Status = FileStatus.Available,
            };
            var rejection = await files.ProcessAsync(record, attachment.Content, alreadyStored: false, cancellationToken);
            if (rejection != Rejection.None)
            {
                return new DeskResult(DeskError.FileRefused) { Reason = $"{record.FileName}: {record.RejectionReason}" };
            }

            db.Files.Add(record);
            message.Attachments.Add(new TicketAttachment { MessageId = message.Id, FileId = record.Id, File = record });
        }

        return DeskError.None;
    }

    /// <summary>Saves a new ticket with the desk's next number; another ticket taking it at the same moment means try the next.</summary>
    private async Task<bool> SaveWithNumberAsync(Ticket ticket, CancellationToken cancellationToken)
    {
        var entry = db.Tickets.Add(ticket);
        for (var attempt = 0; attempt < NumberAttempts; attempt++)
        {
            var last = await db.Tickets.MaxAsync(item => (int?)item.Number, cancellationToken) ?? 0;
            entry.Property(item => item.Number).CurrentValue = last + 1 + attempt;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
            }
        }

        return false;
    }

    private static TicketMessage NewMessage(Ticket ticket, MessageAuthor author, string? userId, string authorName, string body, bool isInternal, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TicketId = ticket.Id,
        Author = author,
        AuthorUserId = userId,
        AuthorName = authorName.Length > TicketMessage.AuthorNameMaxLength ? authorName[..TicketMessage.AuthorNameMaxLength] : authorName,
        Body = body.Trim(),
        IsInternal = isInternal,
        CreatedAt = now,
    };

    /// <summary>Files from customers have no account behind them; the ticket owns them.</summary>
    private static string CustomerOwner(Ticket ticket) => $"customer:{ticket.Id:N}";
}
