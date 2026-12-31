using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DeviceCloud.Audit.Infrastructure;

/// <summary>Persistence settings of the module. The connection string is the only mandatory value.</summary>
public sealed class AuditPersistenceOptions
{
    public string ConnectionString { get; set; } = "";

    /// <summary>Apply pending migrations when the Host starts. Configuration key <c>Audit:ApplyMigrationsOnStartup</c>.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public static class AuditModule
{
    /// <summary>Registers the <c>audit</c> schema context factory, the append-only store, <see cref="IAuditLog"/> and the migrator.</summary>
    public static IServiceCollection AddAuditModule(this IServiceCollection services, Action<AuditPersistenceOptions> configure)
    {
        var options = new AuditPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Audit: a PostgreSQL connection string is required.");

        services.AddLogging();
        services.AddSingleton(options);
        services.AddDbContextFactory<AuditDbContext>(o => o.UseNpgsql(options.ConnectionString,
            npgsql => npgsql.MigrationsHistoryTable(AuditDbContext.MigrationsHistoryTable, AuditDbContext.Schema)));
        services.AddSingleton<IAuditEntryStore, EfAuditEntryStore>();
        services.AddAuditSettings();
        services.AddSingleton<IAuditSpaceResolver, ScopedSpaceResolver>();
        services.AddSingleton<AuditContext>();
        services.AddSingleton<IAuditContext>(sp => sp.GetRequiredService<AuditContext>());
        services.AddSingleton<IAuditLog>(sp => new ResilientAuditLog(
            new AuditLog(sp.GetRequiredService<IAuditEntryStore>(),
                sp.GetRequiredService<IOptions<AuditAggregationOptions>>().Value.ToSettings(),
                sp.GetRequiredService<IAuditSpaceResolver>(),
                sp.GetRequiredService<AuditContext>()),
            sp.GetRequiredService<ILogger<ResilientAuditLog>>()));
        services.AddSingleton<IAuditQueries, EfAuditQueries>();
        services.AddScoped(sp => new QueryAudit(
            sp.GetRequiredService<IAuditQueries>(),
            sp.GetRequiredService<DeviceCloud.Authorization.Contracts.IAdministrationScope>(),
            sp.GetRequiredService<DeviceCloud.Identity.Contracts.IIdentityQueries>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<IOptions<AuditAggregationOptions>>().Value.ToQuerySettings(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IAuditMaintenance, EfAuditMaintenance>();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AuditAggregationOptions>>().Value.ToRetentionSettings());
        services.AddSingleton<PurgeExpiredAuditSchedule>();
        services.AddScoped(sp => new PurgeExpiredAudit(
            sp.GetRequiredService<IAuditMaintenance>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<AuditRetentionSettings>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<AuditMigrator>();
        return services;
    }
}

/// <summary>Applies the module's migrations; connection problems fail with a message that says what to check.</summary>
public sealed class AuditMigrator(IDbContextFactory<AuditDbContext> contexts, AuditPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Audit: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Audit:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}
