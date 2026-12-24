using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using Xunit;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Tests.Tus;

namespace DeviceCloud.Integration.Tests.Client;

/// <summary>The contract of the uploader against the endpoint of Device Cloud (issue 0190).</summary>
public sealed class TusUploaderContractTests(Identity.IdentityDatabaseFixture fixture)
    : TusUploaderContract, IClassFixture<Identity.IdentityDatabaseFixture>
{
    private TusWorld? _world;

    protected override async Task<DeviceCloudChannel> StartAsync()
    {
        _world = await TusWorld.StartAsync(fixture);
        var options = new DeviceCloudClientOptions([new Uri("https://localhost")], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null);
        return new DeviceCloudChannel(options, new Session(_world.MovilToken), null, null, _world.Host.Factory.Server.CreateHandler(), null);
    }

    protected override async Task<(TusUploadRequest Request, TusGeneratedData Data)> PrepareAsync(long size, long chunk)
    {
        var r = await _world!.RegisterAsync(_world.Movil, size);
        return (new TusUploadRequest(r.UploadId, r.Grant.CorrelationId, r.Grant.NodePath, "sha256:" + r.Grant.Sha256, size,
            r.Grant.SourceMTime, chunk, chunk), r.Data);
    }

    protected override async Task StopAsync()
    {
        if (_world is not null) await _world.DisposeAsync();
    }

    private sealed class Session(string token) : IDeviceSession
    {
        public DeviceSessionState State => DeviceSessionState.Active;

        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult(token);

        public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) => throw new NotSupportedException();

        public Task UnlinkAsync(bool revoke, CancellationToken ct) => throw new NotSupportedException();
    }
}
