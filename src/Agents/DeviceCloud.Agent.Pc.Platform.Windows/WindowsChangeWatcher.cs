using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>ReadDirectoryChangesW through <see cref="FileSystemWatcher"/>. Anything lost is reported as an overflow.</summary>
public sealed class WindowsChangeWatcher : IChangeWatcher
{
    private readonly List<Subscription> _subscriptions = [];

    public IChangeSubscription Watch(LocalPath root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var subscription = new Subscription(root, Remove);
        lock (_subscriptions)
            _subscriptions.Add(subscription);
        subscription.Start();
        return subscription;
    }

    /// <summary>What an error of the watcher does, for every live subscription.</summary>
    internal void Fail(Exception error)
    {
        lock (_subscriptions)
            _subscriptions.ForEach(s => s.Fail(error));
    }

    private void Remove(Subscription subscription)
    {
        lock (_subscriptions)
            _subscriptions.Remove(subscription);
    }

    private sealed class Subscription(LocalPath root, Action<Subscription> disposed) : IChangeSubscription
    {
        private readonly Lock _gate = new();
        private HashSet<LocalPath> _dirty = [];
        private bool _overflowed;
        private bool _broken;
        private FileSystemWatcher? _watcher;

        public void Start()
        {
            try
            {
                _watcher = new FileSystemWatcher(root.Value)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        | NotifyFilters.Size,
                };
                _watcher.Created += (_, e) => Changed(e.FullPath, itself: Directory.Exists(e.FullPath));
                _watcher.Changed += (_, e) => Changed(e.FullPath);
                _watcher.Deleted += (_, e) => Changed(e.FullPath);
                _watcher.Renamed += (_, e) =>
                {
                    Changed(e.OldFullPath);
                    Changed(e.FullPath, itself: Directory.Exists(e.FullPath));
                };
                _watcher.Error += (_, e) => Fail(e.GetException());
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Missing or unreadable root: nothing is watched.
                Fail(e);
            }
        }

        public void Fail(Exception error)
        {
            lock (_gate)
            {
                if (error is InternalBufferOverflowException)
                    _overflowed = true;
                else
                    _broken = true;
            }
        }

        public ChangeBatch Drain()
        {
            lock (_gate)
            {
                var batch = new ChangeBatch(_dirty, _overflowed || _broken);
                _dirty = [];
                _overflowed = false;
                return batch;
            }
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            disposed(this);
        }

        private void Changed(string path, bool itself = false)
        {
            var changed = new LocalPath(path);
            lock (_gate)
            {
                _dirty.Add(changed.Parent ?? changed);
                if (itself)
                    _dirty.Add(changed);
            }
        }
    }
}
