using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Authorization.Infrastructure;

/// <summary>Persistence settings of the module. The connection string is the only mandatory value.</summary>
public sealed class AuthorizationPersistenceOptions
{
    public string ConnectionString { get; set; } = "";

    /// <summary>Apply pending migrations when the Host starts. Configuration key <c>Authorization:ApplyMigrationsOnStartup</c>.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public static class AuthorizationPersistenceModule
{
    /// <summary>Registers the <c>authorization</c> schema context, the repositories, the unit of work and the migrator (issue 0076).</summary>
    public static IServiceCollection AddAuthorizationPersistence(this IServiceCollection services, Action<AuthorizationPersistenceOptions> configure)
    {
        var options = new AuthorizationPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Authorization: a PostgreSQL connection string is required.");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<AuthorizationDbContext>(o => o.UseNpgsql(options.ConnectionString,
            npgsql => npgsql.MigrationsHistoryTable(AuthorizationDbContext.MigrationsHistoryTable, AuthorizationDbContext.Schema)));
        services.AddScoped<INodeAclRepository, NodeAclRepository>();
        services.AddScoped<IGroupRepository, GroupRepository>();
        services.AddScoped<IAdminAssignmentRepository, AdminAssignmentRepository>();
        services.AddScoped<IAuthorizationUnitOfWork, AuthorizationUnitOfWork>();
        services.AddSingleton<AuthorizationMigrator>();
        return services;
    }
}

public sealed class AuthorizationMigrator(IServiceScopeFactory scopes, AuthorizationPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthorizationDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Authorization: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Authorization:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}
