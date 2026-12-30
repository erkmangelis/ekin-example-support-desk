using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;

namespace SupportDesk.Api.Features.Desk;

/// <summary>The fields of the help page's form. Files come as <c>files</c> parts of the same multipart form.</summary>
public sealed record OpenTicketForm
{
    [Required]
    [StringLength(Ticket.CustomerNameMaxLength, MinimumLength = 1)]
    public string Name { get; init; } = "";

    [Required]
    [EmailAddress]
    [StringLength(Ticket.EmailMaxLength)]
    public string Email { get; init; } = "";

    [Required]
    [StringLength(Ticket.SubjectMaxLength, MinimumLength = 3)]
    public string Subject { get; init; } = "";

    [Required]
    [StringLength(TicketMessage.BodyMaxLength, MinimumLength = 1)]
    public string Message { get; init; } = "";
}

/// <summary>A reply. Files come as <c>files</c> parts of the same multipart form.</summary>
public sealed record ReplyForm
{
    [Required]
    [StringLength(TicketMessage.BodyMaxLength, MinimumLength = 1)]
    public string Body { get; init; } = "";

    /// <summary>Agents only: an internal note the customer never sees.</summary>
    public bool Internal { get; init; }

    /// <summary>Agents only: the status after the reply (open, pending, solved). Pending for a public reply when left out.</summary>
    [RegularExpression("^(open|pending|solved|closed)$")]
    public string? Status { get; init; }
}

public sealed record UpdateTicketRequest
{
    [RegularExpression("^(open|pending|solved|closed)$")]
    public string? Status { get; init; }

    [RegularExpression("^(low|normal|high|urgent)$")]
    public string? Priority { get; init; }

    /// <summary>A member's user id; an empty string unassigns.</summary>
    [StringLength(450)]
    public string? AssigneeId { get; init; }

    [StringLength(Ticket.SubjectMaxLength, MinimumLength = 3)]
    public string? Subject { get; init; }
}

public sealed record DeskSettingsRequest
{
    [Required]
    [StringLength(HelpDesk.NameMaxLength, MinimumLength = 2)]
    public string Name { get; init; } = "";

    /// <summary>Lower case letters, digits and dashes: the help page's address.</summary>
    [Required]
    [StringLength(HelpDesk.SlugMaxLength, MinimumLength = HelpDesk.SlugMinLength)]
    [RegularExpression("^[a-z0-9]+(-[a-z0-9]+)*$")]
    public string Slug { get; init; } = "";

    [StringLength(HelpDesk.GreetingMaxLength)]
    public string? Greeting { get; init; }
}

/// <summary>A new company: an organization with a desk, made by a signed-in user who becomes its owner.</summary>
public sealed record CreateDeskRequest
{
    [Required]
    [StringLength(HelpDesk.NameMaxLength, MinimumLength = 2)]
    public string Name { get; init; } = "";

    [Required]
    [StringLength(HelpDesk.SlugMaxLength, MinimumLength = HelpDesk.SlugMinLength)]
    [RegularExpression("^[a-z0-9]+(-[a-z0-9]+)*$")]
    public string Slug { get; init; } = "";
}

/// <summary>A desk's public help page, with the file limits a form needs: files per message, the largest file, and the types accepted (decided from the bytes).</summary>
public sealed record HelpPageResponse(string Slug, string Name, string? Greeting, int MaxFiles, long MaxFileBytes, IReadOnlyList<string> AllowedTypes);

public sealed record OpenedTicketResponse(int Number, string Link);

public sealed record AttachmentResponse(Guid Id, string FileName, string ContentType, long Size);

public sealed record MessageResponse(Guid Id, string Author, string AuthorName, string Body, bool Internal, DateTimeOffset CreatedAt, IReadOnlyList<AttachmentResponse> Attachments);

/// <summary>A ticket as its customer sees it: no internal notes, no agent ids.</summary>
public sealed record CustomerTicketResponse(
    string Desk, int Number, string Subject, string Status, DateTimeOffset OpenedAt, string CustomerName, IReadOnlyList<MessageResponse> Messages);

public sealed record AgentRef(string UserId, string Name);

public sealed record TicketSummaryResponse(
    Guid Id, int Number, string Subject, string CustomerName, string CustomerEmail, string Status, string Priority, AgentRef? Assignee, DateTimeOffset OpenedAt, DateTimeOffset LastActivityAt, int Messages);

/// <summary>One change in a ticket's history. <c>Field</c> is status, priority, assignee or subject.</summary>
public sealed record HistoryResponse(DateTimeOffset At, string? ActorName, string Field, string? From, string? To);

public sealed record TicketResponse(
    Guid Id, int Number, string Subject, string CustomerName, string CustomerEmail, string Status, string Priority, AgentRef? Assignee,
    DateTimeOffset OpenedAt, DateTimeOffset LastActivityAt, ulong Version, IReadOnlyList<MessageResponse> Messages, IReadOnlyList<HistoryResponse> History);

public sealed record TicketCountsResponse(int Open, int Pending, int Solved, int Closed, int Mine, int Unassigned);

public sealed record DeskResponse(Guid OrganizationId, string Name, string Slug, string? Greeting, string Role);

public sealed record TeamMemberResponse(string UserId, string Name, string Email, string Role, DateTimeOffset JoinedAt);

internal static class TicketContracts
{
    public static string Name(TicketStatus status) => status.ToString().ToLowerInvariant();

    public static string Name(TicketPriority priority) => priority.ToString().ToLowerInvariant();

    public static TicketStatus? ParseStatus(string? value) => value is null ? null : Enum.Parse<TicketStatus>(value, ignoreCase: true);

    public static TicketPriority? ParsePriority(string? value) => value is null ? null : Enum.Parse<TicketPriority>(value, ignoreCase: true);

    public static MessageResponse From(TicketMessage message) => new(
        message.Id,
        message.Author == MessageAuthor.Customer ? "customer" : "agent",
        message.AuthorName,
        message.Body,
        message.IsInternal,
        message.CreatedAt,
        [.. message.Attachments.Where(attachment => attachment.File is not null).Select(attachment => new AttachmentResponse(attachment.FileId, attachment.File!.FileName, attachment.File.ContentType, attachment.File.Size))]);
}

/// <summary>Turns a <see cref="DeskError"/> into a problem with a stable <c>code</c> for clients.</summary>
internal static class DeskProblems
{
    public static ProblemHttpResult For(DeskResult result) => result.Error switch
    {
        DeskError.DeskNotFound => Problem(StatusCodes.Status404NotFound, "desk_not_found", "Help desk not found", "There is no help desk at this address."),
        DeskError.TicketNotFound => Problem(StatusCodes.Status404NotFound, "ticket_not_found", "Ticket not found", "There is no such ticket."),
        DeskError.NotADesk => Problem(StatusCodes.Status404NotFound, "not_a_desk", "Not a help desk", "This organization has no help desk."),
        DeskError.TicketClosed => Problem(StatusCodes.Status409Conflict, "ticket_closed", "Ticket closed", "This request is closed. Open a new one from the help page."),
        DeskError.TicketLimitReached => Problem(StatusCodes.Status402PaymentRequired, "ticket_limit", "Plan limit reached", $"This desk reached its plan's limit of {result.Limit ?? 0} tickets this month.", ("meter", Meters.Tickets), ("limit", result.Limit)),
        DeskError.StorageLimitReached => Problem(StatusCodes.Status402PaymentRequired, "storage_limit", "Plan limit reached", $"This desk reached its plan's file storage limit of {(result.Limit ?? 0) / 1_048_576} MB.", ("meter", Meters.Storage), ("limit", result.Limit)),
        DeskError.TooManyFiles => Problem(StatusCodes.Status422UnprocessableEntity, "too_many_files", "Too many files", "Attach fewer files to one message."),
        DeskError.FileRefused => Problem(StatusCodes.Status422UnprocessableEntity, "file_refused", "File refused", result.Reason ?? "A file was refused."),
        DeskError.AssigneeNotMember => Problem(StatusCodes.Status422UnprocessableEntity, "assignee_not_member", "Not on the team", "Tickets can only be assigned to members of this desk."),
        DeskError.Stale => Problem(StatusCodes.Status409Conflict, "ticket_changed", "Ticket changed", "Someone changed this ticket at the same time. Reload it and try again."),
        DeskError.SlugTaken => Problem(StatusCodes.Status409Conflict, "slug_taken", "Address taken", "Another desk already uses this address. Pick another."),
        _ => throw new ArgumentOutOfRangeException(nameof(result), result.Error, null),
    };

    public static ProblemHttpResult For(DeskError error) => For(new DeskResult(error));

    private static ProblemHttpResult Problem(int status, string code, string title, string detail, params (string Key, object? Value)[] extra)
    {
        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code };
        foreach (var (key, value) in extra)
        {
            extensions[key] = value;
        }

        return TypedResults.Problem(detail, statusCode: status, title: title, extensions: extensions);
    }
}
