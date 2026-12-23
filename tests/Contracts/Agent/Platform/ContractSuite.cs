using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

/// <summary>One harness per test: an isolated scratch area that is cleaned up on dispose.</summary>
public abstract class ContractSuite<THarness> : IAsyncLifetime
    where THarness : IAsyncDisposable
{
    protected THarness Harness { get; private set; } = default!;

    protected static CancellationToken Ct => CancellationToken.None;

    protected abstract Task<THarness> CreateHarnessAsync();

    public async Task InitializeAsync() => Harness = await CreateHarnessAsync();

    public async Task DisposeAsync() => await Harness.DisposeAsync();
}
