using System.ComponentModel.DataAnnotations;

namespace SupportDesk.Api.Demo;

/// <summary>
/// The public demo, bound from <c>Demo</c>. Off by default; nothing here runs in a real deployment.
/// When on, every visitor gets a private copy of the sample database that lives as long as their tab.
/// </summary>
internal sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; }

    /// <summary>How many visitors can hold a copy at once; the next one waits for a copy to expire.</summary>
    [Range(1, 10_000)]
    public int MaxSessions { get; set; } = 100;

    /// <summary>A copy nobody has used for this long is deleted.</summary>
    [Range(1, 1440)]
    public int IdleMinutes { get; set; } = 45;

    /// <summary>The sample data is rebuilt this often, so "two hours ago" in it stays two hours ago.</summary>
    [Range(1, 48)]
    public int TemplateMaxAgeHours { get; set; } = 6;

    /// <summary>The sample accounts' password, shown on the sign-in screen so visitors can sign in with one click.</summary>
    [Required]
    [MinLength(12)]
    public string SamplePassword { get; set; } = "Northwind-Demo-2026";

    /// <summary>New copies one address may ask for per minute.</summary>
    [Range(1, 1000)]
    public int SessionsPerMinute { get; set; } = 10;
}
