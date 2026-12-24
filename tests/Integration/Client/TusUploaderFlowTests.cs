using System.Net;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using Xunit;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Tests.Tus;

namespace DeviceCloud.Integration.Tests.Client;

/// <summary>Issue 0190: the uploader against the server in process, through a proxy that cuts connections and discards responses.</summary>
public sealed class TusUploaderFlowTests(Identity.IdentityDatabaseFixture fixture) : IClassFixture<Identity.IdentityDatabaseFixture>, IAsyncLifetime
{
    private const long MiB = 1 << 20;

    private TusWorld _world = null!;
    private Proxy _proxy = null!;
    private DeviceCloudChannel _channel = null!;

    public async Task InitializeAsync()
    {
        _world = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxPatchBytes"] = (64 * MiB).ToString() });
        _proxy = new Proxy(_world.Host.Factory.Server.CreateHandler());
        var options = new DeviceCloudClientOptions([new Uri("https://localhost")], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null);
        _channel = new DeviceCloudChannel(options, new Session(_world.MovilToken), null, null, _proxy, null);
    }

    public async Task DisposeAsync()
    {
        _channel.Dispose();
        await _world.DisposeAsync();
    }

    private static TusUploadRequest RequestFor(TusWorld.Registered r, long chunk) => new(
        r.UploadId, r.Grant.CorrelationId, r.Grant.NodePath, "sha256:" + r.Grant.Sha256, r.Grant.Size, r.Grant.SourceMTime, 64 * MiB, chunk);

    private Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source) =>
        new TusUploader(_channel).UploadAsync(request, source, new BandwidthLimiter(null), null, new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);

    [Fact]
    public async Task A_cut_in_the_second_chunk_resumes_from_the_offset_of_the_server()
    {
        var upload = await _world.RegisterAsync(_world.Movil, 100 * MiB);
        var source = new GeneratedSource(upload.Data);
        _proxy.CutPatch = (number: 2, after: 5 * MiB);

        var outcome = await UploadAsync(RequestFor(upload, 32 * MiB), source);

        Assert.Equal(TusUploadResult.Created, outcome.Result);
        Assert.Equal("Committed", await _world.StateAsync(upload.UploadId));
        Assert.Contains("HEAD", _proxy.Methods);
        Assert.Equal(1, _proxy.Methods.Count(m => m == "POST"));
        Assert.InRange(source.Opened[2], 32 * MiB, 64 * MiB);
    }

    [Fact]
    public async Task A_resource_that_is_gone_is_created_again_with_the_same_upload_id_from_zero()
    {
        var upload = await _world.RegisterAsync(_world.Movil, 3 * MiB);
        var request = RequestFor(upload, MiB);
        Uri? location = null;
        var client = _world.Client(_world.MovilToken);
        using var created = await client.CreateAsync("/uploads", 3 * MiB, TusWorld.Metadata(upload));
        location = new Uri(created.Headers.Location!.ToString().TrimStart('/'), UriKind.Relative);
        using var deleted = await client.DeleteAsync(new Uri(client.Http.BaseAddress!, created.Headers.Location!));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var source = new GeneratedSource(upload.Data);

        var outcome = await UploadAsync(request with { Location = location }, source);

        Assert.Equal(TusUploadResult.Created, outcome.Result);
        Assert.Equal(["HEAD", "POST"], _proxy.Methods.Take(2));
        Assert.Equal(0, source.Opened[0]);
    }

    [Fact]
    public async Task Content_that_does_not_match_the_hash_is_a_hash_mismatch()
    {
        var upload = await _world.RegisterAsync(_world.Movil, 2 * MiB);

        var outcome = await UploadAsync(RequestFor(upload, MiB), new GeneratedSource(new TusGeneratedData(2 * MiB, seed: 99)));

        Assert.Equal(TusUploadResult.HashMismatch, outcome.Result);
        Assert.Equal("HashMismatch", await _world.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_lost_response_of_the_last_patch_reads_the_saved_result_without_uploading_again()
    {
        var upload = await _world.RegisterAsync(_world.Movil, 3 * MiB);
        var source = new GeneratedSource(upload.Data);
        _proxy.DiscardResponseOfPatch = 3;

        var outcome = await UploadAsync(RequestFor(upload, MiB), source);

        Assert.Equal(TusUploadResult.Created, outcome.Result);
        Assert.NotNull(outcome.VersionId);
        Assert.Equal(3, _proxy.Methods.Count(m => m == "PATCH"));
        Assert.Equal($"GET /api/uploads/{upload.UploadId}", _proxy.Requests[^1]);
    }

    [Fact]
    public async Task The_upload_of_another_device_is_not_found()
    {
        var upload = await _world.RegisterAsync(_world.Pc, MiB);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => UploadAsync(RequestFor(upload, MiB), new GeneratedSource(upload.Data)));

        Assert.Equal((HttpStatusCode.NotFound, "upload_not_found"), (error.Status, error.Code));
    }

    private sealed class Session(string token) : IDeviceSession
    {
        public DeviceSessionState State => DeviceSessionState.Active;

        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult(token);

        public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) => throw new NotSupportedException();

        public Task UnlinkAsync(bool revoke, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Proxy(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _patches;

        /// <summary>The PATCH with this number (from 1) loses its connection after sending these bytes.</summary>
        public (int number, long after)? CutPatch { get; set; }

        public int? DiscardResponseOfPatch { get; set; }

        public List<string> Requests { get; } = [];

        public IEnumerable<string> Methods => Requests.Select(r => r.Split(' ')[0]).ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var number = request.Method == HttpMethod.Patch ? ++_patches : 0;
            if (CutPatch is { } cut && cut.number == number)
                request.Content = new CutContent(request.Content!, cut.after);
            var response = await base.SendAsync(request, ct);
            if (number != 0 && number == DiscardResponseOfPatch)
            {
                response.Dispose();
                throw new HttpRequestException("The response was lost.");
            }
            return response;
        }
    }

    /// <summary>Lets the first bytes of a body through and then breaks, as a connection that drops.</summary>
    private sealed class CutContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly long _after;

        public CutContent(HttpContent inner, long after)
        {
            (_inner, _after) = (inner, after);
            foreach (var header in inner.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            _inner.CopyToAsync(new CuttingStream(stream, _after));

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return length > 0;
        }

        private sealed class CuttingStream(Stream target, long remaining) : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken ct) => target.FlushAsync(ct);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            {
                if (buffer.Length > remaining)
                {
                    await target.WriteAsync(buffer[..(int)remaining], ct);
                    await target.FlushAsync(ct);
                    throw new IOException("The connection was cut.");
                }
                remaining -= buffer.Length;
                await target.WriteAsync(buffer, ct);
            }
        }
    }
}
