using DeviceCloud.Contract.Tests.Engines;
using DeviceCloud.Storage.Application;

namespace DeviceCloud.Contract.Tests;

/// <summary>Starts one container of an S3 engine per test class (Testcontainers) and gives every test its own S3 container.</summary>
public abstract class S3EngineFixture(S3EngineSpec spec) : IAsyncLifetime
{
    public S3EngineContainer Engine { get; private set; } = null!;

    public async Task InitializeAsync() => Engine = await S3EngineContainer.StartAsync(spec);

    public async Task DisposeAsync()
    {
        if (Engine is not null)
            await Engine.DisposeAsync();
    }
}

public sealed class SeaweedFsFixture() : S3EngineFixture(S3EngineSpec.SeaweedFs);

public sealed class RustFsFixture() : S3EngineFixture(S3EngineSpec.RustFs);

/// <summary>Scenario "the suite is runnable against each S3 engine": the results are reported per engine (class name and trait).</summary>
[Trait("Engine", "seaweedfs")]
public sealed class SeaweedFsBlobStoreContractTests(SeaweedFsFixture fixture) : IBlobStoreContractTests, IClassFixture<SeaweedFsFixture>
{
    protected override async Task<IBlobStore> CreateStoreAsync() => await fixture.Engine.CreateStoreAsync(listPageSize: 100); // 1,500 Blobs = 15 pages
}

[Trait("Engine", "rustfs")]
public sealed class RustFsBlobStoreContractTests(RustFsFixture fixture) : IBlobStoreContractTests, IClassFixture<RustFsFixture>
{
    protected override async Task<IBlobStore> CreateStoreAsync() => await fixture.Engine.CreateStoreAsync(listPageSize: 100); // 1,500 Blobs = 15 pages
}
