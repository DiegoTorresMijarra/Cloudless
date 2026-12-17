using System.Net;
using DeviceCloud.Tests.Tus;
using Xunit;

namespace DeviceCloud.Contract.Tests.Tus;

/// <summary>
/// Contract of a tus 1.0.0 server with the extensions Device Cloud uses (creation, creation-with-upload, expiration,
/// termination), issue 0115 and ADR-0017. One subclass per implementation: Device Cloud (integration layer, linked file) and a
/// minimal tusdotnet server with <c>TusDiskStore</c> (the reference).
/// </summary>
public abstract class TusServerContract : IAsyncLifetime
{
    protected const long Size = 300_000;

    protected TusTestClient Client { get; private set; } = null!;

    /// <summary>Path that answers OPTIONS and accepts the creation requests.</summary>
    protected abstract string CollectionPath { get; }

    protected abstract Task<TusTestClient> StartAsync();

    /// <summary>Creates a resource of <paramref name="size"/> bytes ready to receive its first PATCH, with the content that goes with it.</summary>
    protected abstract Task<(Uri Location, TusGeneratedData Data)> CreateResourceAsync(long size);

    protected virtual Task StopAsync() => Task.CompletedTask;

    public async Task InitializeAsync() => Client = await StartAsync();

    public Task DisposeAsync() => StopAsync();

    private static long Header(HttpResponseMessage response, string name) => long.Parse(response.Headers.GetValues(name).Single());

    [Fact]
    public async Task Options_advertises_the_version_the_extensions_and_the_maximum_size()
    {
        using var response = await Client.OptionsAsync(CollectionPath);

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.OK });
        Assert.Equal("1.0.0", response.Headers.GetValues("Tus-Version").Single());
        var extensions = string.Join(',', response.Headers.GetValues("Tus-Extension")).Split(',', StringSplitOptions.TrimEntries);
        foreach (var expected in new[] { "creation", "creation-with-upload", "expiration", "termination" })
            Assert.Contains(expected, extensions);
        Assert.True(Header(response, "Tus-Max-Size") > 0);
    }

    [Fact]
    public async Task Head_of_a_new_resource_reports_offset_zero_its_length_and_no_caching()
    {
        var (location, _) = await CreateResourceAsync(Size);

        using var response = await Client.HeadAsync(location);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, Header(response, "Upload-Offset"));
        Assert.Equal(Size, Header(response, "Upload-Length"));
        Assert.Equal("1.0.0", response.Headers.GetValues("Tus-Resumable").Single());
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
    }

    [Fact]
    public async Task Patch_with_the_correct_offset_advances_it_and_reports_the_expiry()
    {
        var (location, data) = await CreateResourceAsync(Size);

        using var response = await Client.PatchAsync(location, 0, data.OpenAt(0).Limit(100_000), 100_000);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(100_000, Header(response, "Upload-Offset"));
        Assert.True(DateTimeOffset.TryParse(response.Headers.GetValues("Upload-Expires").Single(), out var expires));
        Assert.True(expires > DateTimeOffset.UtcNow);
        Assert.Equal(100_000, await Client.OffsetAsync(location));
    }

    [Fact]
    public async Task Patch_with_a_wrong_offset_is_a_conflict_and_changes_nothing()
    {
        var (location, data) = await CreateResourceAsync(Size);

        using var response = await Client.PatchAsync(location, 5, data.OpenAt(5).Limit(1000), 1000);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await Client.OffsetAsync(location));
    }

    [Fact]
    public async Task A_resumed_upload_completes_from_the_offset_the_server_reports()
    {
        var (location, data) = await CreateResourceAsync(Size);
        using (var first = await Client.PatchAsync(location, 0, data.OpenAt(0).Limit(120_000), 120_000))
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        var final = await Client.UploadAsync(location, Size, 100_000, data.OpenAt);

        Assert.Equal(Size, final);
        // Once the last chunk finalizes the file the resource is finished: it reports the full offset or is gone (410).
        using var head = await Client.HeadAsync(location);
        if (head.StatusCode == HttpStatusCode.OK) Assert.Equal(Size, Header(head, "Upload-Offset"));
        else Assert.Equal(HttpStatusCode.Gone, head.StatusCode);
    }

    [Fact]
    public async Task Termination_deletes_the_resource()
    {
        var (location, data) = await CreateResourceAsync(Size);
        using (var first = await Client.PatchAsync(location, 0, data.OpenAt(0).Limit(1000), 1000))
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        using var delete = await Client.DeleteAsync(location);
        using var head = await Client.HeadAsync(location);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
    }

    [Fact]
    public async Task An_unsupported_tus_version_is_412_and_lists_the_supported_ones()
    {
        var (location, data) = await CreateResourceAsync(Size);

        using var response = await Client.PatchAsync(location, 0, data.OpenAt(0).Limit(10), 10, tusVersion: "0.2.0");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("1.0.0", response.Headers.GetValues("Tus-Version").Single());
        Assert.Equal(0, await Client.OffsetAsync(location));
    }
}

internal static class TusContractStreams
{
    public static Stream Limit(this Stream source, long count) => new TusLimitedStream(source, count);
}
