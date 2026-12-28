using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace SupportDesk.Api.Features.Desk;

/// <summary>Settings for the desk, bound from <c>Desk</c>.</summary>
internal sealed class DeskOptions
{
    public const string SectionName = "Desk";

    /// <summary>Where people open the web app, such as <c>https://desk.example.com</c>. Email links start with it.</summary>
    [Required]
    [Url]
    public string PublicUrl { get; set; } = "http://localhost:8080";

    /// <summary>Tickets one address may open through help pages per minute.</summary>
    [Range(1, 1000)]
    public int PublicTicketsPerMinute { get; set; } = 5;

    /// <summary>Messages one address may post through customer links per minute.</summary>
    [Range(1, 1000)]
    public int PublicRepliesPerMinute { get; set; } = 20;

    /// <summary>Files on one message.</summary>
    [Range(1, 20)]
    public int MaxFilesPerMessage { get; set; } = 5;

    /// <summary>Days a solved ticket waits for the customer before it closes.</summary>
    [Range(1, 365)]
    public int AutoCloseDays { get; set; } = 7;
}

/// <summary>
/// The customer's private link to a ticket. The secret is random; the ticket keeps its SHA-256 to
/// find it, and an encrypted copy so later emails can carry the same link.
/// </summary>
internal sealed class TicketLinks(IDataProtectionProvider dataProtection, IOptions<DeskOptions> options)
{
    private const int TokenBytes = 32;
    private readonly IDataProtector _protector = dataProtection.CreateProtector("SupportDesk.TicketLink.v1");

    public (string Token, byte[] Hash, string Protected) New()
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(TokenBytes));
        return (token, Hash(token), _protector.Protect(token));
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Whether the text could be a link secret at all, so junk is turned away before any query.</summary>
    public static bool LooksValid(string token) =>
        token.Length == 43 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public string UrlFor(Ticket ticket) =>
        $"{options.Value.PublicUrl.TrimEnd('/')}/t/{_protector.Unprotect(ticket.AccessTokenProtected)}";

    public string AgentUrlFor(Ticket ticket) =>
        $"{options.Value.PublicUrl.TrimEnd('/')}/app/tickets/{ticket.Number}?org={ticket.OrganizationId}";

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
