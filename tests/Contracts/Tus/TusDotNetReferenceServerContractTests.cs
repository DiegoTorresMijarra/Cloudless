using DeviceCloud.Tests.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using tusdotnet;
using tusdotnet.Models;
using tusdotnet.Models.Configuration;
using tusdotnet.Models.Expiration;
using tusdotnet.Stores;
using Xunit;

namespace DeviceCloud.Contract.Tests.Tus;

/// <summary>The contract against a minimal tusdotnet server with <c>TusDiskStore</c>: the reference the Device Cloud endpoint must behave like.</summary>
public sealed class TusDotNetReferenceServerContractTests : TusServerContract
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-tus-contract", Guid.NewGuid().ToString("N"));
    private WebApplication? _app;

    protected override string CollectionPath => "/files";

    protected override async Task<TusTestClient> StartAsync()
    {
        Directory.CreateDirectory(_root);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseTus(_ => Task.FromResult(new DefaultTusConfiguration
        {
            UrlPath = CollectionPath,
            Store = new TusDiskStore(_root),
            Expiration = new SlidingExpiration(TimeSpan.FromMinutes(10)),
            MaxAllowedUploadSizeInBytes = 1 << 30,
        }));
        await _app.StartAsync();
        return new TusTestClient(_app.GetTestClient());
    }

    protected override async Task<(Uri Location, TusGeneratedData Data)> CreateResourceAsync(long size)
    {
        using var response = await Client.CreateAsync(CollectionPath, size);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return (new Uri(Client.Http.BaseAddress!, response.Headers.Location!), new TusGeneratedData(size));
    }

    protected override async Task StopAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
