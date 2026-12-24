using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Tests.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using tusdotnet;
using tusdotnet.Models;
using tusdotnet.Models.Configuration;
using tusdotnet.Stores;
using Xunit;

namespace DeviceCloud.Contract.Tests.Tus;

/// <summary>The uploader against the reference tusdotnet server, which confirms a completed upload with the header of Device Cloud.</summary>
public sealed class TusDotNetReferenceUploaderContractTests : TusUploaderContract
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-tus-contract", Guid.NewGuid().ToString("N"));
    private WebApplication? _app;

    protected override async Task<DeviceCloudChannel> StartAsync()
    {
        Directory.CreateDirectory(_root);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseTus(context => Task.FromResult(new DefaultTusConfiguration
        {
            UrlPath = "/uploads",
            Store = new TusDiskStore(_root),
            Events = new()
            {
                OnFileCompleteAsync = _ =>
                {
                    context.Response.Headers[ProtocolHeaders.UploadResult] = "created";
                    return Task.CompletedTask;
                },
            },
        }));
        await _app.StartAsync();
        var options = new DeviceCloudClientOptions([new Uri("https://localhost")], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null);
        return new DeviceCloudChannel(options, new StaticSession(), null, null, _app.GetTestServer().CreateHandler(), null);
    }

    protected override Task<(TusUploadRequest Request, TusGeneratedData Data)> PrepareAsync(long size, long chunk)
    {
        var data = new TusGeneratedData(size);
        var request = new TusUploadRequest("abcdefghijklmnopqrstuv", Guid.NewGuid(), "/DCIM/a.bin", "sha256:" + data.Sha256Hex(), size,
            new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), chunk, chunk);
        return Task.FromResult((request, data));
    }

    protected override async Task StopAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class StaticSession : IDeviceSession
    {
        public DeviceSessionState State => DeviceSessionState.Active;

        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult("token");

        public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) => throw new NotSupportedException();

        public Task UnlinkAsync(bool revoke, CancellationToken ct) => throw new NotSupportedException();
    }
}
