using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeviceCloud.Client;
using Xunit;
using static DeviceCloud.Unit.Tests.Client.ClientTestKit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0187: the handlers of cliente-dotnet.md 3.</summary>
public sealed class ChannelTests
{
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(10);

    private static Task<HttpResponseMessage> Send(DeviceCloudChannel channel, HttpMethod method, string path, CancellationToken ct = default) =>
        channel.Http.SendAsync(new HttpRequestMessage(method, path), ct);

    [Fact]
    public async Task Protocol_headers_go_only_where_the_protocol_asks_for_them()
    {
        var server = new FakeServer(_ => FakeServer.Ok());
        using var channel = Channel(server);

        await Send(channel, HttpMethod.Get, "api/backup/device/jobs");
        await Send(channel, HttpMethod.Options, "uploads");
        await Send(channel, HttpMethod.Get, "api/agent-releases");
        await Send(channel, HttpMethod.Post, "uploads");
        await Send(channel, HttpMethod.Get, "api/uploads/abc");

        var sent = server.Requests;
        Assert.Equal(["1", "-", "-", "1", "1"], sent.Select(r => r.Header("DeviceCloud-Protocol") ?? "-"));
        Assert.All(sent, r => Assert.Equal("devicecloud-agent-pc/1.4.2 (windows; x64)", r.Header("DeviceCloud-Agent")));
        Assert.All(sent, r => Assert.Equal("application/json", r.Header("Accept")));
    }

    [Fact]
    public async Task The_access_token_goes_to_the_api_but_not_to_the_token_endpoint_or_other_hosts()
    {
        var server = new FakeServer(_ => FakeServer.Ok());
        using var channel = Channel(server);

        await Send(channel, HttpMethod.Get, "api/backup/device/jobs");
        await Send(channel, HttpMethod.Post, "connect/token");
        await Send(channel, HttpMethod.Get, ".well-known/openid-configuration");
        await Send(channel, HttpMethod.Get, "https://elsewhere.example.net/api/backup/device/jobs");

        Assert.Equal(["Bearer access-token-1", "-", "-", "-"], server.Requests.Select(r => r.Header("Authorization") ?? "-"));
    }

    [Fact]
    public async Task A_401_discards_the_token_and_retries_once()
    {
        var session = new FakeSession("old", "new");
        var server = new FakeServer(r => r.Header("Authorization") == "Bearer new" ? FakeServer.Ok() : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var channel = Channel(server, session: session);

        var response = await Send(channel, HttpMethod.Get, "api/backup/device/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(1, session.Invalidations);
    }

    [Fact]
    public async Task A_second_401_is_an_error()
    {
        var server = new FakeServer(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var channel = Channel(server);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Get, "api/backup/device/jobs"));

        Assert.Equal(HttpStatusCode.Unauthorized, error.Status);
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_After_in_seconds_or_date_is_honoured(bool asDate)
    {
        var time = new ManualTimeProvider();
        var answers = 0;
        var server = new FakeServer(_ =>
        {
            if (++answers > 1) return FakeServer.Ok();
            var limited = FakeServer.Problem((HttpStatusCode)429, "rate_limited");
            limited.Headers.RetryAfter = asDate
                ? new RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(7))
                : new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return limited;
        });
        using var channel = Channel(server, time);

        var pending = Send(channel, HttpMethod.Get, "api/backup/device/jobs");
        time.Advance(TimeSpan.FromSeconds(6.9));
        Assert.Single(server.Requests);
        Assert.False(pending.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(0.1));
        var response = await pending.WaitAsync(Safety);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData(429, "run_limit_exceeded")]
    [InlineData(503, "storage_busy")]
    public async Task A_Retry_After_longer_than_the_longest_wait_is_left_to_the_caller(int status, string code)
    {
        var server = new FakeServer(_ =>
        {
            var limited = FakeServer.Problem((HttpStatusCode)status, code);
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return limited;
        });
        using var channel = Channel(server, new ManualTimeProvider());

        var pending = Send(channel, HttpMethod.Post, "api/backup/runs");

        // Nobody advances the clock: the answer cannot depend on a wait.
        Assert.Same(pending, await Task.WhenAny(pending, Task.Delay(Safety)));
        var error = await Assert.ThrowsAsync<ProtocolException>(() => pending);
        Assert.Equal((code, TimeSpan.FromHours(1)), (error.Code, error.RetryAfter));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_Retry_After_of_five_minutes_is_still_waited_for()
    {
        var time = new ManualTimeProvider();
        var answers = 0;
        var server = new FakeServer(_ =>
        {
            if (++answers > 1) return FakeServer.Ok();
            var limited = FakeServer.Problem((HttpStatusCode)429, "rate_limited");
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return limited;
        });
        using var channel = Channel(server, time);

        var pending = Send(channel, HttpMethod.Get, "api/backup/device/jobs");
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(HttpStatusCode.OK, (await pending.WaitAsync(Safety)).StatusCode);
    }

    [Fact]
    public async Task Without_Retry_After_the_wait_doubles_from_two_seconds_up_to_five_minutes_and_gives_up_after_ten_attempts()
    {
        var time = new ManualTimeProvider();
        var sentAt = new List<DateTimeOffset>();
        var server = new FakeServer(_ => { sentAt.Add(time.GetUtcNow()); return FakeServer.Problem(HttpStatusCode.ServiceUnavailable, "storage_busy"); });
        using var channel = Channel(server, time);

        var pending = Send(channel, HttpMethod.Get, "api/backup/device/jobs");
        for (var i = 0; i < 3600 && !pending.IsCompleted; i++)
            time.Advance(TimeSpan.FromSeconds(1));
        var error = await Assert.ThrowsAsync<ProtocolException>(() => pending.WaitAsync(Safety));

        Assert.Equal("storage_busy", error.Code);
        Assert.Equal([2, 4, 8, 16, 32, 64, 128, 256, 300], sentAt.Zip(sentAt.Skip(1), (a, b) => (int)(b - a).TotalSeconds));
    }

    [Theory]
    [InlineData("POST", "api/backup/runs")]
    [InlineData("POST", "api/backup/runs/r1/manifest")]
    [InlineData("POST", "api/backup/runs/r1/plan/close")]
    [InlineData("POST", "api/backup/runs/r1/replans")]
    [InlineData("POST", "api/backup/runs/r1/complete")]
    [InlineData("POST", "api/backup/runs/r1/cancel")]
    [InlineData("POST", "api/uploads/u1/finalize")]
    [InlineData("GET", "api/agent-releases")]
    public async Task Idempotent_protocol_requests_are_retried_on_network_errors_with_the_same_body(string method, string path)
    {
        var time = new ManualTimeProvider();
        var answers = 0;
        var server = new FakeServer(_ => ++answers == 1 ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : FakeServer.Ok());
        using var channel = Channel(server, time);

        var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "POST" ? JsonContent.Create(new { batchId = 7 }) : null };
        var pending = channel.Http.SendAsync(request);
        time.Advance(TimeSpan.FromSeconds(2));
        await pending.WaitAsync(Safety);

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(server.Requests[0].Body, server.Requests[1].Body);
    }

    [Theory]
    [InlineData("POST", "api/devices/me/unlink")]
    [InlineData("POST", "connect/token")]
    [InlineData("POST", "uploads")]
    [InlineData("PATCH", "uploads/abc")]
    [InlineData("GET", ".well-known/openid-configuration")]
    public async Task Requests_outside_the_closed_list_are_never_retried(string method, string path)
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ => throw new HttpRequestException(HttpRequestError.ResponseEnded));
        using var channel = Channel(server, time);

        var pending = Send(channel, new HttpMethod(method), path);
        time.Advance(TimeSpan.FromMinutes(10));

        await Assert.ThrowsAsync<HttpRequestException>(() => pending.WaitAsync(Safety));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_4xx_is_not_retried()
    {
        var server = new FakeServer(_ => FakeServer.Problem(HttpStatusCode.Conflict, "run_not_active"));
        using var channel = Channel(server);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Get, "api/backup/runs/r1"));

        Assert.Equal("run_not_active", error.Code);
        Assert.Equal(HttpStatusCode.Conflict, error.Status);
        Assert.False(error.Retryable);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(429, "rate_limited", "", true, "rate_limited")]
    [InlineData(409, "some_future_code", "", false, "some_future_code")]
    [InlineData(503, "another_new_code", "", true, "another_new_code")]
    [InlineData(409, "run_not_active", ",\"retryable\":true", true, "run_not_active")]
    [InlineData(500, null, "", false, null)]
    public async Task Errors_map_to_ProtocolException_and_unknown_codes_follow_the_status(int status, string? code, string extra, bool retryable, string? expected)
    {
        var server = new FakeServer(_ => code is null
            ? FakeServer.Json((HttpStatusCode)status, "<html>boom", "text/html")
            : FakeServer.Problem((HttpStatusCode)status, code, extra));
        using var channel = Channel(server);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Post, "api/devices/me/unlink"));

        Assert.Equal((status, expected, retryable), ((int)error.Status, error.Code, error.Retryable));
    }

    [Fact]
    public async Task The_OAuth_error_of_the_token_endpoint_is_the_code()
    {
        var server = new FakeServer(_ => FakeServer.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        using var channel = Channel(server);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Post, "connect/token"));

        Assert.Equal("invalid_grant", error.Code);
    }

    [Fact]
    public async Task Protocol_unsupported_stops_every_later_protocol_request()
    {
        var server = new FakeServer(r => r.Uri.AbsolutePath == "/api/agent-releases"
            ? FakeServer.Ok()
            : FakeServer.Problem((HttpStatusCode)426, "protocol_unsupported", ",\"minimum\":2,\"current\":2"));
        using var channel = Channel(server);

        var first = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Get, "api/backup/device/jobs"));
        Assert.Equal("protocol_unsupported", first.Code);
        Assert.Equal(2, first.Problem!.Value.GetProperty("minimum").GetInt32());
        Assert.True(channel.ProtocolUnsupported);

        var second = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Post, "api/backup/runs"));
        var third = await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Get, "api/uploads/u1"));
        Assert.Equal("protocol_unsupported", second.Code);
        Assert.Equal("protocol_unsupported", third.Code);
        Assert.Single(server.Requests);

        await Send(channel, HttpMethod.Get, "api/agent-releases");
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task At_most_80_percent_of_the_published_backup_limit_goes_out_in_a_minute()
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ => FakeServer.Ok());
        using var channel = Channel(server, time);

        var pending = Enumerable.Range(0, 100).Select(_ => Send(channel, HttpMethod.Get, "api/backup/device/jobs")).ToArray();
        Assert.Equal(48, server.Requests.Count);
        time.Advance(TimeSpan.FromSeconds(59.9));
        Assert.Equal(48, server.Requests.Count);

        for (var i = 0; i < 200 && !pending.All(p => p.IsCompleted); i++)
            time.Advance(TimeSpan.FromSeconds(1));
        await Task.WhenAll(pending).WaitAsync(Safety);
        Assert.Equal(100, server.Requests.Count);
    }

    [Fact]
    public async Task The_budget_follows_the_limits_of_the_protocol_endpoint_and_transfers_have_their_own()
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(r => r.Uri.AbsolutePath == "/api/backup/protocol"
            ? FakeServer.Json(HttpStatusCode.OK, """{"current":1,"minimum":1,"supported":[1],"limits":{"requestsPerMinute":10,"tusRequestsPerMinute":20}}""")
            : FakeServer.Ok());
        using var channel = Channel(server, time);

        var info = await Send(channel, HttpMethod.Get, "api/backup/protocol");
        Assert.Contains("requestsPerMinute", await info.Content.ReadAsStringAsync());

        var backup = Enumerable.Range(0, 20).Select(_ => Send(channel, HttpMethod.Get, "api/backup/device/jobs")).ToArray();
        var tus = Enumerable.Range(0, 30).Select(_ => Send(channel, HttpMethod.Post, "uploads")).ToArray();

        Assert.Equal(7, server.Requests.Count(r => r.Uri.AbsolutePath == "/api/backup/device/jobs"));
        Assert.Equal(16, server.Requests.Count(r => r.Uri.AbsolutePath == "/uploads"));
        Assert.Contains(backup.Concat(tus), t => !t.IsCompleted);
    }

    [Fact]
    public async Task The_alternative_URL_is_used_only_on_network_errors_and_remembered()
    {
        var server = new FakeServer(r => r.Uri.Host == Primary.Host ? throw new HttpRequestException(HttpRequestError.ConnectionError) : FakeServer.Ok());
        using var channel = Channel(server, options: Options(Primary, Alternative));

        await Send(channel, HttpMethod.Post, "api/devices/me/unlink");
        await Send(channel, HttpMethod.Get, "api/backup/device/jobs");

        Assert.Equal([Primary.Host, Alternative.Host, Alternative.Host], server.Requests.Select(r => r.Uri.Host));
        Assert.Equal("https://lan.example.org:8443/api/backup/device/jobs", server.Requests[^1].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task An_HTTP_error_does_not_change_the_URL_and_a_request_already_sent_is_not_sent_to_another()
    {
        var cut = false;
        var server = new FakeServer(_ => cut ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : FakeServer.Problem(HttpStatusCode.Conflict, "run_not_active"));
        using var channel = Channel(server, options: Options(Primary, Alternative));

        await Assert.ThrowsAsync<ProtocolException>(() => Send(channel, HttpMethod.Post, "api/devices/me/unlink"));
        cut = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => Send(channel, HttpMethod.Post, "api/devices/me/unlink"));

        Assert.Equal([Primary.Host, Primary.Host], server.Requests.Select(r => r.Uri.Host));
    }

    [Theory]
    [InlineData("http://nube.example.org")]
    [InlineData("ftp://nube.example.org")]
    [InlineData("https://user:secret@nube.example.org")]
    public void Only_https_or_loopback_http_is_accepted(string url)
    {
        Assert.Throws<ArgumentException>(() => Channel(new FakeServer(_ => FakeServer.Ok()), options: Options(new Uri(url))));
    }

    [Fact]
    public async Task No_secret_reaches_the_log()
    {
        var log = new List<string>();
        var server = new FakeServer(_ => FakeServer.Json(HttpStatusCode.OK, """{"access_token":"at-secret-2","refresh_token":"rt-secret-2"}"""));
        using var channel = Channel(server, session: new FakeSession("at-secret-1"), log: log);

        await channel.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "rt-secret-1", ["link_code"] = "lc-secret" }),
        });
        var upload = new HttpRequestMessage(HttpMethod.Post, "uploads?access_token=at-secret-3");
        upload.Headers.Add("Upload-Metadata", "nodePath dXBsb2FkLXNlY3JldA==");
        await channel.Http.SendAsync(upload);

        Assert.Contains(log, l => l.Contains("connect/token"));
        Assert.Contains(log, l => l.Contains("uploads"));
        var all = string.Join('\n', log);
        foreach (var secret in new[] { "at-secret", "rt-secret", "lc-secret", "dXBsb2FkLXNlY3JldA" })
            Assert.DoesNotContain(secret, all);
    }
}
