namespace SupportDesk.Api.Features.Desk;

/// <summary>
/// A company's help desk: the public help page customers write in from, and the counter that
/// numbers its tickets. One per organization; an organization without one is not a desk (such as a
/// personal organization).
/// </summary>
internal sealed class HelpDesk : IAudited, ITenantOwned
{
    public const int SlugMinLength = 3;
    public const int SlugMaxLength = 40;
    public const int NameMaxLength = 100;
    public const int GreetingMaxLength = 500;

    public Guid OrganizationId { get; set; }

    /// <summary>The help page's address, <c>/help/{slug}</c>. Unique across every desk.</summary>
    public required string Slug { get; set; }

    /// <summary>The name customers see on the help page and in emails.</summary>
    public required string Name { get; set; }

    /// <summary>A line on top of the help page, such as opening hours.</summary>
    public string? Greeting { get; set; }

    public DateTimeOffset CreatedAt { get; init; }
}

internal enum TicketStatus
{
    /// <summary>Waiting for the team.</summary>
    Open,

    /// <summary>Waiting for the customer.</summary>
    Pending,

    /// <summary>The team thinks it is done. A customer reply opens it again; after a week it closes.</summary>
    Solved,

    /// <summary>Done for good. A customer reply starts a new ticket instead.</summary>
    Closed,
}

internal enum TicketPriority
{
    Low,
    Normal,
    High,
    Urgent,
}

/// <summary>A customer's question and everything said about it.</summary>
internal sealed class Ticket : IAudited, ITenantOwned
{
    public const int SubjectMaxLength = 200;
    public const int CustomerNameMaxLength = 100;
    public const int EmailMaxLength = 256;

    public Guid Id { get; init; }

    public Guid OrganizationId { get; set; }

    /// <summary>Numbered from 1 in each desk, so people can say "ticket 42".</summary>
    public int Number { get; init; }

    public required string Subject { get; set; }

    public required string CustomerName { get; init; }

    public required string CustomerEmail { get; init; }

    public TicketStatus Status { get; set; }

    public TicketPriority Priority { get; set; } = TicketPriority.Normal;

    /// <summary>The agent working on it, or null while nobody has taken it.</summary>
    public string? AssigneeId { get; set; }

    /// <summary>SHA-256 of the customer's link secret, to find the ticket by its link.</summary>
    [NotAudited]
    public required byte[] AccessTokenHash { get; init; }

    /// <summary>The link secret, encrypted with the app's data protection keys, so later emails can carry the same link.</summary>
    [NotAudited]
    public required string AccessTokenProtected { get; init; }

    /// <summary>When the customer opened it. Set by <see cref="TicketService"/> (sample data sets past times).</summary>
    public DateTimeOffset OpenedAt { get; init; }

    /// <summary>The last message or change, for sorting the queue.</summary>
    public DateTimeOffset LastActivityAt { get; set; }

    /// <summary>When it was last marked solved, for the auto-close job.</summary>
    public DateTimeOffset? SolvedAt { get; set; }

    /// <summary>Changes on every save: SQL Server's <c>rowversion</c>. Two agents changing it at once cannot both win.</summary>
    public ulong Version { get; set; }

    public List<TicketMessage> Messages { get; init; } = [];
}

internal enum MessageAuthor
{
    Customer,
    Agent,
}

/// <summary>A reply on a ticket, or an internal note the customer never sees.</summary>
internal sealed class TicketMessage : ITenantOwned
{
    public const int BodyMaxLength = 20_000;
    public const int AuthorNameMaxLength = 100;

    public Guid Id { get; init; }

    public Guid OrganizationId { get; set; }

    public Guid TicketId { get; init; }

    public MessageAuthor Author { get; init; }

    /// <summary>The agent who wrote it; null for the customer.</summary>
    public string? AuthorUserId { get; init; }

    /// <summary>The name shown, kept as it was when written.</summary>
    public required string AuthorName { get; init; }

    public required string Body { get; init; }

    /// <summary>Only the team sees it, with its attachments.</summary>
    public bool IsInternal { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public List<TicketAttachment> Attachments { get; init; } = [];
}

/// <summary>A file on a message. The file itself is an Ekin <see cref="StoredFile"/>.</summary>
internal sealed class TicketAttachment : ITenantOwned
{
    public Guid OrganizationId { get; set; }

    public Guid MessageId { get; init; }

    public Guid FileId { get; init; }

    public StoredFile? File { get; init; }
}
