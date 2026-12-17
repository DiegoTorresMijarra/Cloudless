using System.Runtime.CompilerServices;
using DeviceCloud.Integration.Tests.Identity;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>
/// A disposed Host must be collectable: the rate limiters keep a replenishment timer in the static timer queue, and a timer that nobody disposes retains
/// the Host with its service provider and Npgsql pools (about 30 MB each), so a suite that starts hundreds of them ran out of memory.
/// </summary>
public sealed class DisposedHostLeakTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_disposed_host_is_released_by_the_garbage_collector(bool withTraffic)
    {
        var host = await RunAndDisposeAsync(fixture, withTraffic);
        for (var i = 0; i < 5; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Yield();
        }
        Assert.False(host.IsAlive, $"the disposed host is still reachable (traffic: {withTraffic})");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> RunAndDisposeAsync(IdentityDatabaseFixture fixture, bool withTraffic)
    {
        var world = await TusWorld.StartAsync(fixture);
        if (withTraffic)
        {
            var client = world.Client(world.MovilToken);
            var upload = await world.RegisterAsync(world.Movil, 4096, name: "x");
            using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
            var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
            using var patched = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 4096);
        }
        var reference = new WeakReference(world.Host.Factory.Services);
        await world.DisposeAsync();
        return reference;
    }
}
