using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

public sealed class FakeDeviceConditions : IDeviceConditions
{
    public ConditionState UnmeteredNetwork { get; set; } = ConditionState.Met;

    public ConditionState ExternalPower { get; set; } = ConditionState.Met;

    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(UnmeteredNetwork);
    }

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ExternalPower);
    }
}

public sealed class InMemoryStartupRegistration : IStartupRegistration
{
    private LocalPath? _executable;

    /// <summary>Registered, but turned off by the user in the system settings.</summary>
    public bool DisabledByUser { get; set; }

    public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var status = _executable is null ? StartupRegistrationStatus.NotRegistered
            : DisabledByUser ? StartupRegistrationStatus.Disabled
            : StartupRegistrationStatus.Registered;
        return Task.FromResult(new StartupRegistrationState(status, _executable));
    }

    public Task RegisterAsync(LocalPath executable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _executable = executable;
        return Task.CompletedTask;
    }

    public Task UnregisterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _executable = null;
        return Task.CompletedTask;
    }
}

/// <summary>The lock shared by the processes of one user.</summary>
public sealed class FakeInstanceLock
{
    private int _held;

    public IAsyncDisposable? TryAcquire() => Interlocked.CompareExchange(ref _held, 1, 0) == 0 ? new Lease(this) : null;

    private sealed class Lease(FakeInstanceLock owner) : IAsyncDisposable
    {
        private bool _released;

        public ValueTask DisposeAsync()
        {
            if (!_released)
                Volatile.Write(ref owner._held, 0);
            _released = true;
            return ValueTask.CompletedTask;
        }
    }
}

public sealed class FakeProcessEnvironment(FakeInstanceLock? instanceLock = null) : IProcessEnvironment
{
    private readonly FakeInstanceLock _lock = instanceLock ?? new();

    public bool LowPriority { get; private set; }

    public void EnterLowPriority() => LowPriority = true;

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_lock.TryAcquire());
    }

    public bool IsPrivilegedUser { get; set; }

    public string MachineId { get; set; } = "machine-1";

    public AgentPaths Paths { get; set; } = new(
        new LocalPath("/home/user/.local/state/devicecloud-agent"),
        new LocalPath("/home/user/.config/devicecloud-agent"),
        new LocalPath("/home/user/.local/state/devicecloud-agent/logs"),
        new LocalPath("/home/user/.local/share/devicecloud-agent/bin"));
}

public sealed class InMemoryTrashBin(InMemoryFileSystem fileSystem) : ITrashBin
{
    /// <summary>False where the volume has no trash.</summary>
    public bool Available { get; set; } = true;

    public List<LocalPath> Trashed { get; } = [];

    public async Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct)
    {
        if (await fileSystem.StatAsync(path, ct) is null)
            throw new FileNotFoundException("Nothing to move to the trash.", path.Value);
        if (!Available)
            return TrashResult.NotAvailable;

        fileSystem.Remove(path);
        Trashed.Add(path);
        return TrashResult.Moved;
    }
}

public sealed class InMemoryChangeWatcher(InMemoryFileSystem fileSystem) : IChangeWatcher
{
    private readonly List<Subscription> _subscriptions = [];

    /// <summary>Every live subscription loses changes.</summary>
    public void Overflow()
    {
        foreach (var subscription in _subscriptions)
            subscription.MarkOverflowed();
    }

    public IChangeSubscription Watch(LocalPath root)
    {
        var subscription = new Subscription(this, fileSystem, root);
        _subscriptions.Add(subscription);
        return subscription;
    }

    private sealed class Subscription : IChangeSubscription
    {
        private readonly InMemoryChangeWatcher _owner;
        private readonly InMemoryFileSystem _fileSystem;
        private readonly LocalPath _root;
        private readonly Lock _gate = new();
        private HashSet<LocalPath> _dirty = [];
        private HashSet<LocalPath> _new = [];
        private bool _overflowed;

        public Subscription(InMemoryChangeWatcher owner, InMemoryFileSystem fileSystem, LocalPath root)
        {
            _owner = owner;
            _fileSystem = fileSystem;
            _root = root;
            fileSystem.DirectoryChanged += OnChanged;
            fileSystem.DirectoryAppeared += OnAppeared;
        }

        public void MarkOverflowed()
        {
            lock (_gate)
                _overflowed = true;
        }

        public ChangeBatch Drain()
        {
            lock (_gate)
            {
                var batch = new ChangeBatch(_dirty, _overflowed, _new);
                _dirty = [];
                _new = [];
                _overflowed = false;
                return batch;
            }
        }

        public void Dispose()
        {
            _fileSystem.DirectoryChanged -= OnChanged;
            _fileSystem.DirectoryAppeared -= OnAppeared;
            _owner._subscriptions.Remove(this);
        }

        private void OnChanged(LocalPath directory) => Add(directory, appeared: false);

        private void OnAppeared(LocalPath directory) => Add(directory, appeared: true);

        private void Add(LocalPath directory, bool appeared)
        {
            for (var current = directory; current is not null; current = current.Parent)
            {
                if (current != _root)
                    continue;
                lock (_gate)
                    (appeared ? _new : _dirty).Add(directory);
                return;
            }
        }
    }
}
