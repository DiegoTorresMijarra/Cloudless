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
        /// <summary>More folders than this between two drains are reported as lost changes.</summary>
        private const int MaxFolders = 4096;

        private readonly Lock _gate = new();
        private HashSet<LocalPath> _dirty = [];
        private HashSet<LocalPath> _new = [];
        private bool _overflowed;
        private bool _broken;
        private FileSystemWatcher? _watcher;
        private FileSystemWatcher? _parent;

        public void Start()
        {
            try
            {
                _watcher = new FileSystemWatcher(root.Value)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        | NotifyFilters.Size | NotifyFilters.Attributes | NotifyFilters.Security,
                };
                _watcher.Created += (_, e) => Changed(e.FullPath, appeared: true);
                _watcher.Changed += (_, e) => Changed(e.FullPath, itself: Directory.Exists(e.FullPath));
                _watcher.Deleted += (_, e) => Changed(e.FullPath);
                _watcher.Renamed += (_, e) =>
                {
                    Changed(e.OldFullPath);
                    Changed(e.FullPath, appeared: true);
                };
                _watcher.Error += (_, e) => Fail(e.GetException());
                _watcher.EnableRaisingEvents = true;
                WatchTheRootItself();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Missing or unreadable root: nothing is watched.
                Fail(e);
            }
        }

        /// <summary>
        /// The watcher does not say that its own root was renamed, deleted or replaced; the folder above does.
        /// </summary>
        private void WatchTheRootItself()
        {
            if (root.Parent is not { } parent)
                return;

            _parent = new FileSystemWatcher(parent.Value) { NotifyFilter = NotifyFilters.DirectoryName };
            _parent.Created += (_, e) => RootTouched(e.FullPath);
            _parent.Deleted += (_, e) => RootTouched(e.FullPath);
            _parent.Renamed += (_, e) =>
            {
                RootTouched(e.OldFullPath);
                RootTouched(e.FullPath);
            };
            _parent.Error += (_, e) => Fail(e.GetException());
            _parent.EnableRaisingEvents = true;
        }

        private void RootTouched(string path)
        {
            if (new LocalPath(path) == root)
                Fail(new IOException("The root of the source was moved, deleted or replaced."));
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
                var batch = new ChangeBatch(_dirty, _overflowed || _broken, _new);
                _dirty = [];
                _new = [];
                _overflowed = false;
                return batch;
            }
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            _parent?.Dispose();
            disposed(this);
        }

        /// <param name="itself">The path is a folder whose own content may have changed.</param>
        /// <param name="appeared">Created or moved here: a folder is new with all that hangs from it.</param>
        private void Changed(string path, bool itself = false, bool appeared = false)
        {
            var changed = new LocalPath(path);

            // The temporary files of a restore are not of the source.
            if (changed.Name.StartsWith(".dc-restore-", StringComparison.Ordinal)
                && changed.Name.EndsWith(".tmp", StringComparison.Ordinal))
            {
                return;
            }

            var folder = appeared && Directory.Exists(path);
            lock (_gate)
            {
                _dirty.Add(changed.Parent ?? changed);
                if (itself || folder)
                    _dirty.Add(changed);
                if (folder)
                    _new.Add(changed);
                if (_dirty.Count > MaxFolders)
                {
                    _overflowed = true;
                    _dirty.Clear();
                    _new.Clear();
                }
            }
        }
    }
}
