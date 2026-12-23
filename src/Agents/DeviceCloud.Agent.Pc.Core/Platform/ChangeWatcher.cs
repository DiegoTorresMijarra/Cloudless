namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>Accelerator only (ADR-0031): the scan is the source of truth.</summary>
public interface IChangeWatcher
{
    IChangeSubscription Watch(LocalPath root);
}

public interface IChangeSubscription : IDisposable
{
    /// <summary>What changed since the previous call (or since the subscription started), and forgets it.</summary>
    ChangeBatch Drain();
}

/// <param name="Overflowed">Changes were lost (buffer, watch limit, watcher error): scan everything.</param>
public sealed record ChangeBatch(IReadOnlyCollection<LocalPath> DirtyDirectories, bool Overflowed);
