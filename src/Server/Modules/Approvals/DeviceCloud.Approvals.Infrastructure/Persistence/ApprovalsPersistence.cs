using DeviceCloud.Approvals.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Approvals.Infrastructure;

public sealed class ApprovalsPersistenceOptions
{
    public string ConnectionString { get; set; } = "";
}

public sealed class ApprovalsMigrator(IServiceScopeFactory scopes, ApprovalsPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApprovalsDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Approvals: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Approvals:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}

public static class ApprovalsPersistenceModule
{
    /// <summary>Registers the <c>approvals</c> schema, its repositories and the unit of work.</summary>
    public static IServiceCollection AddApprovalsPersistence(this IServiceCollection services, Action<ApprovalsPersistenceOptions> configure)
    {
        var options = new ApprovalsPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Approvals persistence needs a connection string (ConnectionStrings:DeviceCloud).");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<ApprovalsDbContext>((sp, o) =>
        {
            o.UseNpgsql(options.ConnectionString, n => n.MigrationsHistoryTable(ApprovalsDbContext.MigrationsHistoryTable, ApprovalsDbContext.Schema));
            var interceptors = sp.GetServices<IInterceptor>().ToArray();
            if (interceptors.Length > 0) o.AddInterceptors(interceptors);
        });
        services.AddScoped<IApprovalRepository, ApprovalRepository>();
        services.AddScoped<IConfirmationNonceStore, ConfirmationNonceStore>();
        services.AddScoped<IApprovalsUnitOfWork, ApprovalsUnitOfWork>();
        services.AddSingleton<ApprovalsMigrator>();
        return services;
    }
}
