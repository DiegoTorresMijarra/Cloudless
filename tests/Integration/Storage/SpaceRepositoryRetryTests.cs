using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0050, optimistic concurrency of a Space across a retried unit of work (storage.md 6.4).</summary>
public sealed class SpaceRepositoryRetryTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static Space Touch(Space s, int minutes, long? quota = null) => Space.Rehydrate(s.Id, s.Name, s.Kind, s.OwnerUserId, s.CreatedByUserId, s.RootNodeId,
        quota ?? s.QuotaBytes, s.TrashDays, s.Versioning, s.State, s.OwnerInactiveSince, s.CreatedAt, s.UpdatedAt.AddMinutes(minutes));

    // A retry forgets what the failed attempt read: the update must still be checked against the version this writer loaded.
    [Fact]
    public async Task A_retried_unit_of_work_does_not_overwrite_a_change_made_by_another_writer()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        await using var first = db.Scope();
        var repo1 = first.ServiceProvider.GetRequiredService<ISpaceRepository>();
        var loaded = (await repo1.GetAsync(tree.Space.Id, CancellationToken.None))!;

        await using (var second = db.Scope())
        {
            var repo2 = second.ServiceProvider.GetRequiredService<ISpaceRepository>();
            var other = (await repo2.GetAsync(tree.Space.Id, CancellationToken.None))!;
            await repo2.UpdateAsync(Touch(other, 1, quota: 777), CancellationToken.None);
        }

        var attempts = 0;
        await Assert.ThrowsAsync<StorageConcurrencyException>(() => first.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            if (++attempts == 1)
                throw new PostgresException("forced", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            await repo1.UpdateAsync(Touch(loaded, 2, quota: 1), ct);
            return 0;
        }, CancellationToken.None));

        Assert.Equal(2, attempts);
        await using var check = db.Scope();
        Assert.Equal(777, (await check.ServiceProvider.GetRequiredService<ISpaceRepository>().GetAsync(tree.Space.Id, CancellationToken.None))!.QuotaBytes);
    }
}
