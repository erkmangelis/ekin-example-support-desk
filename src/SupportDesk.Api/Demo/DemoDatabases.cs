using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace SupportDesk.Api.Demo;

/// <summary>
/// One PostgreSQL database per visitor, made with <c>CREATE DATABASE ... TEMPLATE</c> from a template
/// that holds the migrated schema and the sample desks. PostgreSQL copies the template's files, which
/// takes well under a second, and no visitor can see or change another's data because they never
/// share a database. The main database keeps Hangfire, the data protection keys and nothing else.
/// </summary>
internal sealed partial class DemoDatabases(
    IOptions<DemoOptions> options,
    IOptions<DatabaseOptions> database,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<DemoDatabases> logger) : IDisposable
{
    private const string Prefix = "demo_";
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSeen = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _template;
    private DateTimeOffset _templateBuiltAt;

    private DemoOptions Options => options.Value;

    public void Dispose() => _lock.Dispose();

    public IEnumerable<string> ActiveSessions => _lastSeen.Keys;

    /// <summary>Drops every copy left from an earlier run and builds a fresh template.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        foreach (var name in await ListAsync(cancellationToken))
        {
            await DropAsync(name, cancellationToken);
        }

        _template = null;
        await BuildTemplateAsync(cancellationToken);
    }

    /// <summary>A new private copy, or null when the demo is full.</summary>
    public async Task<string?> CreateAsync(CancellationToken cancellationToken)
    {
        if (_lastSeen.Count >= Options.MaxSessions)
        {
            return null;
        }

        if (_template is null || time.GetUtcNow() - _templateBuiltAt > TimeSpan.FromHours(Options.TemplateMaxAgeHours))
        {
            await BuildTemplateAsync(cancellationToken);
        }

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        // PostgreSQL refuses to copy a template that another command is copying at the same moment.
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await ExecuteAsync($"CREATE DATABASE \"{NameFor(id)}\" TEMPLATE \"{_template}\"", cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        _lastSeen[id] = time.GetUtcNow();
        return id;
    }

    /// <summary>True, and the copy's idle timer starts again, when <paramref name="id"/> names a live copy.</summary>
    public bool TryTouch(string id)
    {
        if (!IsWellFormed(id) || !_lastSeen.ContainsKey(id))
        {
            return false;
        }

        _lastSeen[id] = time.GetUtcNow();
        return true;
    }

    public string ConnectionStringForSession(string id) => ConnectionStringFor(NameFor(id));

    /// <summary>Drops the copies nobody has used for <see cref="DemoOptions.IdleMinutes"/>.</summary>
    public async Task RemoveIdleAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow().AddMinutes(-Options.IdleMinutes);
        foreach (var (id, seen) in _lastSeen)
        {
            if (seen < cutoff && _lastSeen.TryRemove(id, out _))
            {
                await DropAsync(NameFor(id), cancellationToken);
            }
        }
    }

    public static bool IsWellFormed(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    private static string NameFor(string id) => $"{Prefix}{id}";

    private string ConnectionStringFor(string databaseName) =>
        new NpgsqlConnectionStringBuilder(database.Value.ConnectionString) { Database = databaseName }.ToString();

    private async Task BuildTemplateAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            // Another request may have built it while this one waited.
            if (_template is not null && time.GetUtcNow() - _templateBuiltAt < TimeSpan.FromHours(Options.TemplateMaxAgeHours))
            {
                return;
            }

            var previous = _template;
            var name = $"{Prefix}template_{time.GetUtcNow():yyyyMMddHHmmss}";
            await DropAsync(name, cancellationToken);
            await ExecuteAsync($"CREATE DATABASE \"{name}\"", cancellationToken);
            var connectionString = ConnectionStringFor(name);
            await using (var scope = scopes.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<DatabaseRouting>().ConnectionString = connectionString;
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync(cancellationToken);
                foreach (var module in scope.ServiceProvider.GetServices<ModuleDatabase>())
                {
                    await ((DbContext)scope.ServiceProvider.GetRequiredService(module.ContextType)).Database.MigrateAsync(cancellationToken);
                }
            }

            await SampleData.SeedAsync(
                () =>
                {
                    var scope = scopes.CreateAsyncScope();
                    scope.ServiceProvider.GetRequiredService<DatabaseRouting>().ConnectionString = connectionString;
                    return scope;
                },
                Options.SamplePassword,
                cancellationToken);

            // A template must have no open connections when it is copied.
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            _template = name;
            _templateBuiltAt = time.GetUtcNow();
            if (previous is not null)
            {
                await DropAsync(previous, cancellationToken);
            }

            LogTemplateBuilt(logger, name);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<string>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database.Value.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'demo\\_%'", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var names = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task DropAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await using (var connection = new NpgsqlConnection(ConnectionStringFor(name)))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            await ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", cancellationToken);
        }
        catch (NpgsqlException exception)
        {
            LogDropFailed(logger, exception, name);
        }
    }

    /// <summary>Runs a command on the main database. Names here are made by this class only, never from a request.</summary>
    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database.Value.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo template database {Name} built.")]
    private static partial void LogTemplateBuilt(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not drop demo database {Name}; the next start removes it.")]
    private static partial void LogDropFailed(ILogger logger, Exception exception, string name);
}
