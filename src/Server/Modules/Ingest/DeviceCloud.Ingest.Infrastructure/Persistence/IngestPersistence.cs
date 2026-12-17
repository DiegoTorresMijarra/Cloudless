using DeviceCloud.Ingest.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Ingest.Infrastructure;

public sealed class IngestPersistenceOptions
{
    public string ConnectionString { get; set; } = "";
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

/// <summary>Test seam: called right after a lock or an insert so a test can pause a transaction. Production registers <see cref="NoIngestLockHook"/>.</summary>
public interface IIngestLockHook
{
    Task AfterLockAsync(string point, string key, CancellationToken ct);
}

public static class IngestLockPoints
{
    public const string Upload = "upload";
    public const string Insert = "insert";
    /// <summary>After each row of the activation update, with the 1-based index of the row as key (fault injection of the atomicity test).</summary>
    public const string ActivateRow = "activate-row";
    /// <summary>Right after the staging admission advisory lock is taken (key: ingest:staging-admission).</summary>
    public const string Admission = "admission";
}

public sealed class NoIngestLockHook : IIngestLockHook
{
    public Task AfterLockAsync(string point, string key, CancellationToken ct) => Task.CompletedTask;
}

public sealed class IngestMigrator(IServiceScopeFactory scopes, IngestPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IngestDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Ingest: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Ingest:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}

public static class IngestPersistenceModule
{
    /// <summary>Registers the <c>ingest</c> schema, its repository, the unit of work and the maintenance lock.</summary>
    public static IServiceCollection AddIngestPersistence(this IServiceCollection services, Action<IngestPersistenceOptions> configure)
    {
        var options = new IngestPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Ingest persistence needs a connection string (ConnectionStrings:DeviceCloud).");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIngestLockHook, NoIngestLockHook>();
        services.AddDbContext<IngestDbContext>((sp, o) =>
        {
            o.UseNpgsql(options.ConnectionString, n => n.MigrationsHistoryTable(IngestDbContext.MigrationsHistoryTable, IngestDbContext.Schema));
            var interceptors = sp.GetServices<IInterceptor>().ToArray();
            if (interceptors.Length > 0) o.AddInterceptors(interceptors);
        });
        services.AddScoped<IUploadRepository, UploadRepository>();
        services.AddScoped<IIngestUnitOfWork, IngestUnitOfWork>();
        services.AddSingleton<IIngestMaintenanceLock, IngestMaintenanceLock>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.IIngestMaintenanceRuns, IngestMaintenanceRuns>();
        services.AddSingleton<IngestMigrator>();
        return services;
    }
}
