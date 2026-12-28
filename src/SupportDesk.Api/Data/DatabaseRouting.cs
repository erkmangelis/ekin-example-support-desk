namespace SupportDesk.Api.Data;

/// <summary>
/// Which database this scope's contexts open. Null means the configured one. Only the demo sets it,
/// to give each visitor a database of their own; set it before anything in the scope asks for a context.
/// </summary>
internal sealed class DatabaseRouting
{
    public string? ConnectionString { get; set; }
}
