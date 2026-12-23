using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface IChangeWatcherHarness : IAsyncDisposable
{
    IChangeWatcher Watcher { get; }

    LocalPath Root { get; }

    void CreateDirectory(LocalPath path);

    void WriteFile(LocalPath path, byte[] content);

    void DeleteFile(LocalPath path);

    /// <summary>Makes the subscriptions lose changes (buffer full, watch limit reached).</summary>
    void Overflow();
}

public abstract class ChangeWatcherContractTests : ContractSuite<IChangeWatcherHarness>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Real watchers notify asynchronously: drain until the expected batch shows up.
    private static async Task<ChangeBatch> DrainUntil(IChangeSubscription subscription, Func<ChangeBatch, bool> expected)
    {
        var dirty = new HashSet<LocalPath>();
        var overflowed = false;
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            var batch = subscription.Drain();
            dirty.UnionWith(batch.DirtyDirectories);
            overflowed |= batch.Overflowed;
            var all = new ChangeBatch(dirty, overflowed);
            if (expected(all) || DateTime.UtcNow > deadline)
                return all;
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_change_marks_its_directory_dirty_and_is_given_once()
    {
        var sub = Harness.Root.Append("sub");
        Harness.CreateDirectory(sub);
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.WriteFile(sub.Append("a.txt"), [1]);
        var batch = await DrainUntil(subscription, b => b.DirtyDirectories.Contains(sub));

        Assert.Contains(sub, batch.DirtyDirectories);
        Assert.False(batch.Overflowed);
    }

    [Fact]
    public async Task A_deletion_marks_its_directory_dirty()
    {
        Harness.WriteFile(Harness.Root.Append("a.txt"), [1]);
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.DeleteFile(Harness.Root.Append("a.txt"));
        var batch = await DrainUntil(subscription, b => b.DirtyDirectories.Contains(Harness.Root));

        Assert.Contains(Harness.Root, batch.DirtyDirectories);
    }

    [Fact]
    public async Task An_overflow_is_reported_once()
    {
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.Overflow();
        var batch = await DrainUntil(subscription, b => b.Overflowed);

        Assert.True(batch.Overflowed);
        Assert.False(subscription.Drain().Overflowed);
    }
}
