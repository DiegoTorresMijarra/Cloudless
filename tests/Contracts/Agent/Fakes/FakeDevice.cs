using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

public sealed class FakeDeviceConditions : IDeviceConditions
{
    public ConditionState UnmeteredNetwork { get; set; } = ConditionState.Met;

    public ConditionState ExternalPower { get; set; } = ConditionState.Met;

    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => Task.FromResult(UnmeteredNetwork);

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) => Task.FromResult(ExternalPower);
}

public sealed class InMemoryStartupRegistration : IStartupRegistration
{
    public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct) =>
        Task.FromResult(new StartupRegistrationState(StartupRegistrationStatus.Disabled));

    public Task RegisterAsync(LocalPath executable, CancellationToken ct) => Task.CompletedTask;

    public Task UnregisterAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The lock shared by the processes of one user.</summary>
public sealed class FakeInstanceLock
{
}

public sealed class FakeProcessEnvironment(FakeInstanceLock? instanceLock = null) : IProcessEnvironment
{
    private readonly FakeInstanceLock _lock = instanceLock ?? new();

    public FakeInstanceLock InstanceLock => _lock;

    public void EnterLowPriority() { }

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable?>(null);

    public bool IsPrivilegedUser { get; set; }

    public string MachineId { get; set; } = "";

    public AgentPaths Paths { get; set; } = new(new(""), new(""), new(""), new(""));
}

public sealed class InMemoryTrashBin(InMemoryFileSystem fileSystem) : ITrashBin
{
    public bool Available { get; set; } = true;

    public InMemoryFileSystem FileSystem { get; } = fileSystem;

    public List<LocalPath> Trashed { get; } = [];

    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct) => Task.FromResult(TrashResult.Moved);
}

public sealed class InMemoryChangeWatcher(InMemoryFileSystem fileSystem) : IChangeWatcher
{
    public InMemoryFileSystem FileSystem { get; } = fileSystem;

    public void Overflow() { }

    public IChangeSubscription Watch(LocalPath root) => new Subscription();

    private sealed class Subscription : IChangeSubscription
    {
        public ChangeBatch Drain() => new([], false);
        public void Dispose() { }
    }
}
