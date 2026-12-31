using System.Net;
using System.Net.Http.Json;
using System.Text;
using DeviceCloud.Integration.Tests.Identity;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0264: the transport, the switch and the body limit of <c>/mcp</c>.</summary>
public sealed class McpEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const int MiB = 1024 * 1024;

    [Fact]
    public async Task Without_the_test_harness_every_call_is_rejected()
    {
        await using var mcp = await McpHost.StartAsync(fixture, harness: false);
        await SeedUserAsync(mcp.Host, "sara", GlobalRole.Superadmin);
        var session = await LoginAsync(mcp.Host, "sara");
        var http = mcp.Host.SecureClient();

        using var anonymous = await http.SendAsync(McpTestHarness.Request(HttpMethod.Post, McpTestHarness.ListTools, principal: false));
        var request = McpTestHarness.Request(HttpMethod.Post, McpTestHarness.ListTools, principal: false);
        request.Headers.Authorization = new("Bearer", session);
        using var withSession = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withSession.StatusCode);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    public async Task Only_POST_exists_and_no_response_has_a_session_id(string method)
    {
        await using var mcp = await McpHost.StartAsync(fixture);
        var http = mcp.Host.SecureClient();

        using var post = await http.SendAsync(McpTestHarness.Request(HttpMethod.Post, McpTestHarness.ListTools));
        using var other = await http.SendAsync(McpTestHarness.Request(new HttpMethod(method)));

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, other.StatusCode);
        Assert.False(post.Headers.Contains("Mcp-Session-Id"));
        Assert.False(other.Headers.Contains("Mcp-Session-Id"));
    }

    [Fact]
    public async Task Turning_the_switch_off_from_the_settings_api_makes_mcp_disappear_without_a_restart()
    {
        await using var mcp = await McpHost.StartAsync(fixture);
        await SeedUserAsync(mcp.Host, "sara", GlobalRole.Superadmin);
        var superadmin = await LoginAsync(mcp.Host, "sara");
        var http = mcp.Host.SecureClient();
        using var before = await http.SendAsync(McpTestHarness.Request(HttpMethod.Post, McpTestHarness.ListTools));
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        var edit = new HttpRequestMessage(HttpMethod.Put, "/api/admin/settings/Mcp:Enabled") { Content = JsonContent.Create(new { value = false }) };
        edit.Headers.Authorization = new("Bearer", superadmin);
        edit.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var edited = await http.SendAsync(edit);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        foreach (var (method, principal) in new[] { (HttpMethod.Post, true), (HttpMethod.Post, false), (HttpMethod.Get, true), (HttpMethod.Delete, false) })
        {
            using var after = await http.SendAsync(McpTestHarness.Request(method, method == HttpMethod.Post ? McpTestHarness.ListTools : null, principal));
            Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
            Assert.Empty(await after.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task A_body_over_the_limit_is_413_without_being_read_to_the_end()
    {
        await using var mcp = await McpHost.StartAsync(fixture);
        var body = new CountingStream(17 * MiB);
        var request = McpTestHarness.Request(HttpMethod.Post);
        request.Content = new StreamContent(body);
        request.Content.Headers.ContentType = new("application/json");
        request.Content.Headers.ContentLength = body.Length;

        using var response = await mcp.Host.SecureClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task A_chunked_body_over_the_limit_is_413_over_Kestrel()
    {
        await using var mcp = await McpHost.StartAsync(fixture, kestrel: true,
            settings: new() { ["Mcp:MaxRequestBodyBytes"] = (2 * MiB).ToString(), ["Mcp:WriteFile:MaxBytes"] = MiB.ToString() });
        var request = McpTestHarness.Request(HttpMethod.Post);
        request.Content = new StreamContent(new CountingStream(3 * MiB, seekable: false));
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.TransferEncodingChunked = true;

        using var response = await mcp.Host.Client().SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    /// <summary>A JSON string of blanks of the given size that counts what has been read.</summary>
    private sealed class CountingStream(long length, bool seekable = true) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => seekable;
        public override bool CanWrite => false;
        public override long Length => seekable ? length : throw new NotSupportedException();
        public override long Position { get => _position; set => _position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - _position);
            buffer.AsSpan(offset, read).Fill((byte)' ');
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => _position = offset;
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
