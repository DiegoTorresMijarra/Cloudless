using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>The concurrent-PATCH lease of a Device covers the transfer of the bytes, not the finalization that follows (issue 0134, final review).</summary>
public sealed class PatchLeaseTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_lease_is_released_when_the_bytes_are_in_and_not_when_the_finalization_ends()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "lease");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Store = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var patch = client.PatchAsync(location, 0, upload.Data.OpenAt(0), 4096);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var leaseReleased = await w.Gate.Left.WaitAsync(TimeSpan.FromSeconds(10));
        release.SetResult();
        using var response = await patch;
        Assert.True(leaseReleased, "the lease was still held while the upload was being finalized");
    }
}
