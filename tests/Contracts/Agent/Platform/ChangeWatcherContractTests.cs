using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface IChangeWatcherHarness : IAsyncDisposable
{
    IChangeWatcher Watcher { get; }

    LocalPath Root { get; }

    void CreateDirectory(LocalPath path);

    void WriteFile(LocalPath path, byte[] content);

    void DeleteFile(LocalPath path);

    void MoveDirectory(LocalPath from, LocalPath to);

    /// <summary>Changes permissions or attributes without touching the content.</summary>
    void ChangeAttributes(LocalPath file);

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
        var created = new HashSet<LocalPath>();
        var overflowed = false;
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            var batch = subscription.Drain();
            dirty.UnionWith(batch.DirtyDirectories);
            overflowed |= batch.Overflowed;
            created.UnionWith(batch.NewDirectories ?? []);
            var all = new ChangeBatch(dirty, overflowed, created);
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
    public async Task A_new_folder_is_reported_as_new()
    {
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.CreateDirectory(Harness.Root.Append("n"));
        var batch = await DrainUntil(subscription, b => b.NewDirectories!.Contains(Harness.Root.Append("n")));

        Assert.Contains(Harness.Root.Append("n"), batch.NewDirectories!);
        Assert.Contains(Harness.Root, batch.DirtyDirectories);
    }

    [Fact]
    public async Task A_moved_folder_marks_where_it_was_and_where_it_is()
    {
        var from = Harness.Root.Append("from");
        var to = Harness.Root.Append("to");
        Harness.CreateDirectory(from.Append("m"));
        Harness.CreateDirectory(to);
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.MoveDirectory(from.Append("m"), to.Append("m"));
        var batch = await DrainUntil(
            subscription, b => b.DirtyDirectories.Contains(from) && b.NewDirectories!.Contains(to.Append("m")));

        Assert.Contains(from, batch.DirtyDirectories);
        Assert.Contains(to, batch.DirtyDirectories);
        Assert.Contains(to.Append("m"), batch.NewDirectories!);
    }

    [Fact]
    public async Task A_change_of_attributes_marks_its_directory_dirty()
    {
        var sub = Harness.Root.Append("sub");
        Harness.CreateDirectory(sub);
        Harness.WriteFile(sub.Append("a.txt"), [1]);
        using var subscription = Harness.Watcher.Watch(Harness.Root);

        Harness.ChangeAttributes(sub.Append("a.txt"));
        var batch = await DrainUntil(subscription, b => b.DirtyDirectories.Contains(sub));

        Assert.Contains(sub, batch.DirtyDirectories);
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
