using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.FeatureManagement.AspNetCore;

namespace SupportDesk.Api.Features.Desk;

internal static class DeskEndpoints
{
    public const string PublicTicketLimit = "desk-public-tickets";
    public const string PublicReplyLimit = "desk-public-replies";

    public static IServiceCollection AddDesk(this IServiceCollection services)
    {
        services.AddOptions<DeskOptions>().BindConfiguration(DeskOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<TicketLinks>();
        services.AddScoped<TicketService>();
        services.AddScoped<DeskEvents>();
        services.AddScoped<TicketReader>();
        services.AddScoped<TicketEmailTemplates>();
        services.AddScoped<SendTicketEmailJob>();
        services.AddScoped<AutoCloseTicketsJob>();
        services.AddRecurringJob<AutoCloseTicketsJob>(AutoCloseTicketsJob.Name, AutoCloseTicketsJob.Cron);

        // Tighter limits than the global one for the anonymous writes: per address, a few a minute.
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(PublicTicketLimit, context => PerAddress(context, desk => desk.PublicTicketsPerMinute));
            options.AddPolicy(PublicReplyLimit, context => PerAddress(context, desk => desk.PublicRepliesPerMinute));
        });
        return services;
    }

    /// <summary>The help page and the customer's link: no account, so no organization header either.</summary>
    public static RouteGroupBuilder MapPublicDeskEndpoints(this IEndpointRouteBuilder routes)
    {
        var maxBody = UploadLimit(routes);
        var help = routes.MapGroup("/help").WithTags("Help page").AllowAnonymous();
        help.MapGet("/{slug}", GetHelpPageAsync).WithName("GetHelpPage").WithSummary("A desk's public help page");
        help.MapPost("/{slug}/tickets", OpenTicketAsync)
            .RequireRateLimiting(PublicTicketLimit)
            .WithMetadata(new RequestSizeLimitAttribute(maxBody))
            .WithFormOptions(multipartBodyLengthLimit: maxBody)
            .DisableAntiforgery()
            .WithName("OpenTicket")
            .WithSummary("Open a ticket (multipart form: name, email, subject, message, files)");

        var portal = routes.MapGroup("/portal/{token}").WithTags("Customer link").AllowAnonymous();
        portal.MapGet("/", GetCustomerTicketAsync).WithName("GetCustomerTicket").WithSummary("A ticket, by the secret in its customer link");
        portal.MapPost("/messages", CustomerReplyAsync)
            .RequireRateLimiting(PublicReplyLimit)
            .WithMetadata(new RequestSizeLimitAttribute(maxBody))
            .WithFormOptions(multipartBodyLengthLimit: maxBody)
            .DisableAntiforgery()
            .WithName("CustomerReply")
            .WithSummary("Reply as the customer (multipart form: body, files)");
        portal.MapGet("/files/{fileId:guid}", CustomerDownloadAsync).WithName("CustomerDownload").WithSummary("Download a file on a public message of the ticket");
        return help;
    }

    /// <summary>The team's side. Every route works in the organization the request names, which must be a desk.</summary>
    public static RouteGroupBuilder MapDeskEndpoints(this IEndpointRouteBuilder routes)
    {
        var desks = routes.MapGroup("/desks").WithTags("Desks").RequireAuthorization();
        desks.MapGet("/", ListMyDesksAsync).WithName("ListMyDesks").WithSummary("The desks you work in, with your role");
        desks.MapPost("/", CreateDeskAsync).WithName("CreateDesk").WithSummary("Start a new company desk; you become its owner").WithIdempotency();

        var desk = routes.MapGroup("/desk").WithTags("Desks").RequireAuthorization().RequireOrganization().AddEndpointFilter(RequireDeskAsync);
        desk.MapGet("/", GetDeskAsync).WithName("GetDesk").WithSummary("The desk's name, help page address and your role");
        desk.MapPut("/", UpdateDeskAsync).WithName("UpdateDesk").WithSummary("Change the desk's name, address or greeting (owners and admins)");
        desk.MapGet("/team", TeamAsync).WithName("ListTeam").WithSummary("The desk's members with names, for assigning tickets");

        var maxBody = UploadLimit(routes);
        var tickets = routes.MapGroup("/tickets").WithTags("Tickets").RequireAuthorization().RequireOrganization().AddEndpointFilter(RequireDeskAsync);
        tickets.MapGet("/", ListTicketsAsync).WithName("ListTickets").WithSummary("The queue: filter by status, assignee, priority and text; newest activity first");
        // The flag is operations' switch for everyone; the entitlement is what the desk's plan pays for.
        tickets.MapGet("/export", Export).WithFeatureGate(FeatureFlags.TicketExport).RequireEntitlement(PlanFeatures.TicketExport)
            .WithName("ExportTickets").WithSummary("Every ticket as CSV (Team and Business plans)");
        tickets.MapGet("/counts", CountsAsync).WithName("CountTickets").WithSummary("How many tickets in each view of the queue");
        tickets.MapGet("/{number:int}", GetTicketAsync).WithName("GetTicket").WithSummary("A ticket with every message, internal notes and history");
        tickets.MapPatch("/{number:int}", UpdateTicketAsync).WithName("UpdateTicket").WithSummary("Change status, priority, assignee or subject");
        tickets.MapPost("/{number:int}/messages", AgentReplyAsync)
            .WithMetadata(new RequestSizeLimitAttribute(maxBody))
            .WithFormOptions(multipartBodyLengthLimit: maxBody)
            // Bearer tokens only reach here; a cookie session is still checked by BrowserSessions.
            .DisableAntiforgery()
            .WithName("AgentReply")
            .WithSummary("Reply to the customer or add an internal note (multipart form: body, internal, status, files)");
        tickets.MapGet("/{number:int}/files/{fileId:guid}", AgentDownloadAsync).WithName("AgentDownload").WithSummary("Download a file on the ticket");
        return tickets;
    }

    private static RateLimitPartition<string> PerAddress(HttpContext context, Func<DeskOptions, int> perMinute)
    {
        if (!context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var limit = perMinute(context.RequestServices.GetRequiredService<IOptions<DeskOptions>>().Value);
        return RateLimitPartition.GetFixedWindowLimiter(
            $"ip:{context.Connection.RemoteIpAddress}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    private static long UploadLimit(IEndpointRouteBuilder routes)
    {
        var files = routes.ServiceProvider.GetRequiredService<IOptions<FilesOptions>>().Value;
        var desk = routes.ServiceProvider.GetRequiredService<IOptions<DeskOptions>>().Value;
        return (files.MaxSizeBytes * desk.MaxFilesPerMessage) + (256 * 1024);
    }

    private static async ValueTask<object?> RequireDeskAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        return await db.HelpDesks.AnyAsync(context.HttpContext.RequestAborted) ? await next(context) : DeskProblems.For(DeskError.NotADesk);
    }

    // ---- Help page and customer link ----

    private static async Task<Results<Ok<HelpPageResponse>, ProblemHttpResult>> GetHelpPageAsync(
        string slug, TicketReader reader, IOptions<FilesOptions> files, IOptions<DeskOptions> options, CancellationToken cancellationToken)
    {
        var desk = await reader.EnterBySlugAsync(slug, cancellationToken);
        return desk is null
            ? DeskProblems.For(DeskError.DeskNotFound)
            : TypedResults.Ok(new HelpPageResponse(desk.Slug, desk.Name, desk.Greeting, options.Value.MaxFilesPerMessage, files.Value.MaxSizeBytes, files.Value.AllowedTypes));
    }

    private static async Task<Results<Created<OpenedTicketResponse>, ValidationProblem, ProblemHttpResult>> OpenTicketAsync(
        string slug, HttpRequest request, TicketReader reader, TicketService service, TicketLinks links, CancellationToken cancellationToken)
    {
        var (form, attachments, invalid) = await FormReader.ReadAsync(request, fields => new OpenTicketForm
        {
            Name = fields["name"].ToString(),
            Email = fields["email"].ToString(),
            Subject = fields["subject"].ToString(),
            Message = fields["message"].ToString(),
        }, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        if (await reader.EnterBySlugAsync(slug, cancellationToken) is null)
        {
            return DeskProblems.For(DeskError.DeskNotFound);
        }

        var (result, token) = await service.OpenAsync(form!.Name, form.Email, form.Subject, form.Message, attachments, cancellationToken);
        if (result.Ticket is not { } ticket)
        {
            return DeskProblems.For(result);
        }

        return TypedResults.Created((string?)null, new OpenedTicketResponse(ticket.Number, $"/t/{token}"));
    }

    private static async Task<Results<Ok<CustomerTicketResponse>, ProblemHttpResult>> GetCustomerTicketAsync(
        string token, TicketReader reader, CancellationToken cancellationToken)
    {
        var ticket = await reader.EnterByTokenAsync(token, cancellationToken);
        return ticket is null ? DeskProblems.For(DeskError.TicketNotFound) : TypedResults.Ok(await reader.CustomerViewAsync(ticket, cancellationToken));
    }

    private static async Task<Results<Ok<CustomerTicketResponse>, ValidationProblem, ProblemHttpResult>> CustomerReplyAsync(
        string token, HttpRequest request, TicketReader reader, TicketService service, CancellationToken cancellationToken)
    {
        var (form, attachments, invalid) = await FormReader.ReadAsync(request, fields => new ReplyForm { Body = fields["body"].ToString() }, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        var ticket = await reader.EnterByTokenAsync(token, cancellationToken, tracked: true);
        if (ticket is null)
        {
            return DeskProblems.For(DeskError.TicketNotFound);
        }

        var result = await service.ReplyAsCustomerAsync(ticket, form!.Body, attachments, cancellationToken);
        return result.Error == DeskError.None ? TypedResults.Ok(await reader.CustomerViewAsync(ticket, cancellationToken)) : DeskProblems.For(result);
    }

    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> CustomerDownloadAsync(
        string token, Guid fileId, TicketReader reader, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var ticket = await reader.EnterByTokenAsync(token, cancellationToken);
        // Only files on the customer's side of the conversation: never on an internal note.
        var file = ticket is null ? null : await reader.FileAsync(ticket.Id, fileId, includeInternal: false, cancellationToken);
        return await StreamAsync(file, storage, cancellationToken);
    }

    // ---- The team's side ----

    private static async Task<Ok<DeskResponse[]>> ListMyDesksAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        // The caller's own memberships, across organizations: the one list that is not in one organization.
        var desks = await db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId)
            .Join(db.HelpDesks.IgnoreQueryFilters([TenantFilter.Name]), membership => membership.OrganizationId, desk => desk.OrganizationId, (membership, desk) => new { desk, membership.Role })
            .OrderBy(item => item.desk.Name)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(desks.Select(item => new DeskResponse(item.desk.OrganizationId, item.desk.Name, item.desk.Slug, item.desk.Greeting, item.Role)).ToArray());
    }

    private static async Task<Results<Created<DeskResponse>, ProblemHttpResult>> CreateDeskAsync(
        CreateDeskRequest request, ClaimsPrincipal user, AppDbContext db, TenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var organizationId = Guid.CreateVersion7(now);
        if (await db.HelpDesks.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(desk => desk.Slug == request.Slug, cancellationToken))
        {
            return DeskProblems.For(DeskError.SlugTaken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Organizations.Add(new Organization { Id = organizationId, Name = request.Name.Trim() });
        db.Memberships.Add(new Membership { OrganizationId = organizationId, UserId = user.GetUserId(), Role = OrganizationRoles.Owner, JoinedAt = now });
        tenant.Enter(organizationId, OrganizationRoles.Owner);
        db.HelpDesks.Add(new HelpDesk { OrganizationId = organizationId, Name = request.Name.Trim(), Slug = request.Slug, CreatedAt = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            return DeskProblems.For(DeskError.SlugTaken);
        }

        return TypedResults.Created((string?)null, new DeskResponse(organizationId, request.Name.Trim(), request.Slug, null, OrganizationRoles.Owner));
    }

    private static async Task<Ok<DeskResponse>> GetDeskAsync(AppDbContext db, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var desk = await db.HelpDesks.AsNoTracking().FirstAsync(cancellationToken);
        return TypedResults.Ok(new DeskResponse(desk.OrganizationId, desk.Name, desk.Slug, desk.Greeting, tenant.Role ?? OrganizationRoles.Member));
    }

    private static async Task<Results<Ok<DeskResponse>, ProblemHttpResult>> UpdateDeskAsync(
        DeskSettingsRequest request, AppDbContext db, ITenantContext tenant, CancellationToken cancellationToken)
    {
        if (tenant.Role is not { } role || !OrganizationRoles.CanManage(role))
        {
            return NotAllowed();
        }

        var desk = await db.HelpDesks.FirstAsync(cancellationToken);
        desk.Name = request.Name.Trim();
        desk.Slug = request.Slug;
        desk.Greeting = string.IsNullOrWhiteSpace(request.Greeting) ? null : request.Greeting.Trim();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            return DeskProblems.For(DeskError.SlugTaken);
        }

        return TypedResults.Ok(new DeskResponse(desk.OrganizationId, desk.Name, desk.Slug, desk.Greeting, role));
    }

    private static async Task<Ok<IReadOnlyList<TeamMemberResponse>>> TeamAsync(TicketReader reader, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reader.TeamAsync(cancellationToken));

    private static async Task<Ok<PagedResult<TicketSummaryResponse>>> ListTicketsAsync(
        TicketReader reader,
        ClaimsPrincipal user,
        CancellationToken cancellationToken,
        [RegularExpression("^(active|open|pending|solved|closed|all)$")] string status = "active",
        [StringLength(450)] string? assignee = null,
        [RegularExpression("^(low|normal|high|urgent)$")] string? priority = null,
        [StringLength(100)] string? q = null,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize) =>
        TypedResults.Ok(await reader.ListAsync(user.GetUserId(), status, assignee, priority, q, page, pageSize, cancellationToken));

    /// <summary>Streamed row by row, so a large desk's export never sits in memory whole.</summary>
    private static PushStreamHttpResult Export(AppDbContext db) => TypedResults.Stream(
        async stream =>
        {
            await using var writer = new StreamWriter(stream, leaveOpen: true);
            await writer.WriteLineAsync("number,subject,customer,email,status,priority,opened_at,last_activity_at");
            await foreach (var ticket in db.Tickets.AsNoTracking().OrderBy(item => item.Number).AsAsyncEnumerable())
            {
                await writer.WriteLineAsync(string.Join(',',
                    ticket.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), Csv(ticket.Subject), Csv(ticket.CustomerName), Csv(ticket.CustomerEmail),
                    TicketContracts.Name(ticket.Status), TicketContracts.Name(ticket.Priority), ticket.OpenedAt.ToString("O"), ticket.LastActivityAt.ToString("O")));
            }
        },
        "text/csv; charset=utf-8",
        "tickets.csv");

    /// <summary>Quotes a CSV field, and defuses text a spreadsheet would run as a formula.</summary>
    private static string Csv(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }

    private static async Task<Ok<TicketCountsResponse>> CountsAsync(TicketReader reader, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reader.CountsAsync(user.GetUserId(), cancellationToken));

    private static async Task<Results<Ok<TicketResponse>, ProblemHttpResult>> GetTicketAsync(int number, TicketReader reader, CancellationToken cancellationToken)
    {
        var ticket = await reader.FindAsync(number, tracked: false, cancellationToken);
        return ticket is null ? DeskProblems.For(DeskError.TicketNotFound) : TypedResults.Ok(await reader.AgentViewAsync(ticket, cancellationToken));
    }

    private static async Task<Results<Ok<TicketResponse>, ProblemHttpResult>> UpdateTicketAsync(
        int number, UpdateTicketRequest request, TicketReader reader, TicketService service, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var ticket = await reader.FindAsync(number, tracked: true, cancellationToken);
        if (ticket is null)
        {
            return DeskProblems.For(DeskError.TicketNotFound);
        }

        var change = new TicketChange(
            TicketContracts.ParseStatus(request.Status),
            TicketContracts.ParsePriority(request.Priority),
            string.IsNullOrEmpty(request.AssigneeId) ? null : request.AssigneeId,
            Unassign: request.AssigneeId is "",
            request.Subject);
        var result = await service.ChangeAsync(ticket, user, change, cancellationToken);
        return result.Error == DeskError.None ? TypedResults.Ok(await reader.AgentViewAsync(ticket, cancellationToken)) : DeskProblems.For(result);
    }

    private static async Task<Results<Ok<TicketResponse>, ValidationProblem, ProblemHttpResult>> AgentReplyAsync(
        int number, HttpRequest request, TicketReader reader, TicketService service, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var (form, attachments, invalid) = await FormReader.ReadAsync(request, fields => new ReplyForm
        {
            Body = fields["body"].ToString(),
            Internal = bool.TryParse(fields["internal"].ToString(), out var isInternal) && isInternal,
            Status = fields["status"].Count == 0 || fields["status"].ToString().Length == 0 ? null : fields["status"].ToString(),
        }, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        var ticket = await reader.FindAsync(number, tracked: true, cancellationToken);
        if (ticket is null)
        {
            return DeskProblems.For(DeskError.TicketNotFound);
        }

        var name = await reader.AgentNameAsync(user.GetUserId(), cancellationToken);
        var result = await service.ReplyAsAgentAsync(ticket, user, name, form!.Body, form.Internal, TicketContracts.ParseStatus(form.Status), attachments, cancellationToken);
        return result.Error == DeskError.None ? TypedResults.Ok(await reader.AgentViewAsync(ticket, cancellationToken)) : DeskProblems.For(result);
    }

    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> AgentDownloadAsync(
        int number, Guid fileId, TicketReader reader, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var ticket = await reader.FindAsync(number, tracked: false, cancellationToken);
        var file = ticket is null ? null : await reader.FileAsync(ticket.Id, fileId, includeInternal: true, cancellationToken);
        return await StreamAsync(file, storage, cancellationToken);
    }

    /// <summary>Always as an attachment, never inline, so an uploaded HTML or SVG file cannot run on this site.</summary>
    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> StreamAsync(StoredFile? file, IObjectStorage storage, CancellationToken cancellationToken)
    {
        if (file is null || await storage.OpenReadAsync(file.ObjectKey, cancellationToken) is not { } content)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "File not found", detail: "There is no such file on this ticket.");
        }

        return TypedResults.File(content, file.ContentType, file.FileName);
    }

    private static ProblemHttpResult NotAllowed() => TypedResults.Problem(
        statusCode: StatusCodes.Status403Forbidden, title: "Not allowed", detail: "Only owners and admins can change this.");
}

/// <summary>Reads a multipart form into a contract, validates it like the built-in validation would, and copies out its files.</summary>
internal static class FormReader
{
    public static async Task<(T? Form, IReadOnlyList<IncomingFile> Files, ValidationProblem? Problem)> ReadAsync<T>(
        HttpRequest request, Func<IFormCollection, T> map, CancellationToken cancellationToken)
        where T : class
    {
        if (!request.HasFormContentType)
        {
            return (null, [], Invalid("body", "Send a multipart/form-data form."));
        }

        var fields = await request.ReadFormAsync(cancellationToken);
        var form = map(fields);
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(form, new ValidationContext(form), results, validateAllProperties: true))
        {
            var errors = results
                .SelectMany(result => result.MemberNames.DefaultIfEmpty("").Select(member => (Member: JsonNamingPolicy.CamelCase.ConvertName(member), Message: Messages.Translate(result.ErrorMessage ?? ""))))
                .GroupBy(error => error.Member, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray(), StringComparer.Ordinal);
            return (null, [], TypedResults.ValidationProblem(errors));
        }

        var files = fields.Files.GetFiles("files").Where(file => file.Length > 0)
            .Select(file => new IncomingFile(file.FileName, file.ContentType, file.OpenReadStream()))
            .ToList();
        return (form, files, null);
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
