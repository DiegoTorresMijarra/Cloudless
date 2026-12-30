using System.Data.Common;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>A cancellation that arrives at the commit of the unit of work can never leave the outcome unknown.</summary>
public sealed class StorageCommitCancellationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class CancelAtCommit : DbTransactionInterceptor
    {
        public CancellationTokenSource Source { get; } = new();

        /// <summary>Set right before the act, so that a commit of the setup does not cancel.</summary>
        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Armed) await Source.CancelAsync();
            return result;
        }
    }

    [Fact]
    public async Task A_cancellation_once_the_commit_has_started_returns_success_and_keeps_the_change()
    {
        var interceptor = new CancelAtCommit();
        await using var database = await fixture.CreateAsync(s => s.ConfigureDbContext<StorageDbContext>(o => o.AddInterceptors(interceptor)));
        await using var scope = database.Scope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE commit_probe (id int)");
        var uow = scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>();

        interceptor.Armed = true;
        var written = await uow.ExecuteAsync(token => db.Database.ExecuteSqlRawAsync("INSERT INTO commit_probe VALUES (1)", token), interceptor.Source.Token);

        Assert.True(interceptor.Source.IsCancellationRequested);
        Assert.Equal(1, written);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM commit_probe").SingleAsync());
    }

    [Fact]
    public async Task A_cancellation_before_the_commit_saves_nothing()
    {
        using var source = new CancellationTokenSource();
        await using var database = await fixture.CreateAsync();
        await using var scope = database.Scope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE commit_probe (id int)");
        var uow = scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uow.ExecuteAsync(async token =>
        {
            var rows = await db.Database.ExecuteSqlRawAsync("INSERT INTO commit_probe VALUES (1)", token);
            await source.CancelAsync();
            return rows;
        }, source.Token));

        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM commit_probe").SingleAsync());
    }
}
