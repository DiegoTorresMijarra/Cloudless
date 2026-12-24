using System.Net;
using DeviceCloud.Client;
using Xunit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0188, unit layer: the credential of the Device against a fake server, with virtual time.</summary>
public sealed class DeviceSessionTests
{
    private static readonly Guid Device = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private sealed class FakeSink : ICredentialSink
    {
        public DeviceCredential? Stored;
        public int FailuresLeft;
        public int Attempts;
        public int Clears;
        public List<string> Persisted { get; } = [];

        public static FakeSink With(string refresh) => new() { Stored = new DeviceCredential(refresh, Device, DateTimeOffset.UnixEpoch) };

        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(Stored);

        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
        {
            Attempts++;
            if (FailuresLeft-- > 0)
                throw new IOException("disk full");
            Stored = credential;
            Persisted.Add(credential.RefreshToken);
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct)
        {
            Clears++;
            Stored = null;
            return Task.CompletedTask;
        }
    }

    /// <summary>Discovery answers, every token request gets the next pair, the API accepts anything.</summary>
    private sealed class Script
    {
        private int _issued;

        public ManualTimeProvider Time { get; } = new();
        public List<(TimeSpan At, string Refresh)> Presented { get; } = [];
        public DateTimeOffset Start { get; }

        public Script()
        {
            // Without the context of xunit the continuations run where the response or the timer completes them, so the virtual clock
            // does not run ahead of work that is still queued.
            SynchronizationContext.SetSynchronizationContext(null);
            Start = Time.GetUtcNow();
        }

        public TimeSpan Now => Time.GetUtcNow() - Start;

        public HttpResponseMessage Tokens()
        {
            var n = ++_issued;
            return FakeServer.Json(HttpStatusCode.OK,
                $$"""{"access_token":"A{{n}}","refresh_token":"R{{n + 1}}","expires_in":900,"token_type":"Bearer","device_id":"{{Device}}"}""");
        }

        public FakeServer Server(Func<SentRequest, int, Task<HttpResponseMessage?>>? token = null, Func<SentRequest, HttpResponseMessage?>? other = null) =>
            new(async (request, _) =>
            {
                if (other?.Invoke(request) is { } answer)
                    return answer;
                if (request.Uri.AbsolutePath == "/connect/token")
                {
                    int attempt;
                    lock (Presented)
                    {
                        Presented.Add((Now, Form(request).GetValueOrDefault("refresh_token", "")));
                        attempt = Presented.Count;
                    }
                    return (token is null ? null : await token(request, attempt)) ?? Tokens();
                }
                return FakeServer.Ok();
            });

        public DeviceCloudChannel Channel(FakeServer server, ICredentialSink sink) =>
            new(ClientTestKit.Options(), sink, Time, null, server, random: () => 0.5);

        /// <summary>Moves the virtual clock until <paramref name="until"/> holds.</summary>
        public async Task Drive(Func<bool> until)
        {
            for (var i = 0; i < 20_000 && !until(); i++)
            {
                await Task.Yield();
                if (i % 20 == 19)
                    await Task.Delay(1); // real time for the other threads on a busy machine
                if (!until())
                    Time.Advance(TimeSpan.FromMilliseconds(100));
            }
            Assert.True(until(), $"Nothing happened after {Now} of virtual time.");
        }

        public async Task<T> Drive<T>(Task<T> task)
        {
            await Drive(() => task.IsCompleted);
            return await task;
        }
    }

    private static Dictionary<string, string> Form(SentRequest request) =>
        request.Body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    private static int Count(FakeServer server, string path) => server.Requests.Count(r => r.Uri.AbsolutePath == path);

    // Escenario: vincular
    [Fact]
    public async Task Linking_persists_the_refresh_token_before_returning_the_device()
    {
        var script = new Script();
        var server = script.Server();
        var sink = new FakeSink();
        using var channel = script.Channel(server, sink);

        var result = await channel.Session.LinkAsync(ClientTestKit.Primary, "ABCD-1234", "Portátil", "windows", default);

        Assert.Equal(Device, result.DeviceId);
        Assert.Equal(["R2"], sink.Persisted);
        Assert.Equal(DeviceSessionState.Active, channel.Session.State);
        var form = Form(Assert.Single(server.Requests));
        Assert.Equal("urn:devicecloud:params:oauth:grant-type:device_link_code", form["grant_type"]);
        Assert.Equal("devicecloud-agent", form["client_id"]);
        Assert.Equal("ABCD-1234", form["link_code"]);
        Assert.Equal("Portátil", form["device_name"]);
        Assert.Equal("windows", form["platform"]);
        Assert.Equal("offline_access dc.api", form["scope"]);
        Assert.Equal("A1", await channel.Session.GetAccessTokenAsync(default));
    }

    [Fact]
    public async Task Linking_to_a_plain_http_server_is_refused_without_sending_the_code()
    {
        var script = new Script();
        var server = script.Server();
        using var channel = script.Channel(server, new FakeSink());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            channel.Session.LinkAsync(new Uri("http://nube.example.org"), "ABCD-1234", "Portátil", "linux", default));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_access_token_is_reused_until_a_third_of_its_life_remains()
    {
        var script = new Script();
        var server = script.Server();
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        Assert.Equal("A1", await channel.Session.GetAccessTokenAsync(default));
        script.Time.Advance(TimeSpan.FromSeconds(599));
        Assert.Equal("A1", await channel.Session.GetAccessTokenAsync(default));
        script.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("A2", await channel.Session.GetAccessTokenAsync(default));

        Assert.Equal(["R1", "R2"], script.Presented.Select(p => p.Refresh));
        Assert.Equal(["R2", "R3"], sink.Persisted);
    }

    // Escenario: refresco cancelado por timeout dentro de la gracia
    [Fact]
    public async Task A_timed_out_refresh_is_repeated_with_the_same_token_and_its_late_response_is_never_used()
    {
        var script = new Script();
        var server = script.Server(async (_, attempt) =>
        {
            if (attempt != 1)
                return null;
            await Task.Delay(TimeSpan.FromSeconds(6), script.Time);
            return FakeServer.Json(HttpStatusCode.OK, """{"access_token":"LATE","refresh_token":"R-late","expires_in":900}""");
        });
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        var token = await script.Drive(channel.Session.GetAccessTokenAsync(default));
        script.Time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal("A1", token);
        Assert.Equal(["R1", "R1"], script.Presented.Select(p => p.Refresh));
        Assert.InRange(script.Presented[1].At - script.Presented[0].At, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9));
        Assert.Equal(["R2"], sink.Persisted);
    }

    [Fact]
    public async Task At_most_two_retries_happen_inside_the_grace_and_then_the_client_backs_off()
    {
        var script = new Script();
        var server = script.Server(async (_, attempt) =>
        {
            if (attempt > 3)
                return null;
            await Task.Delay(Timeout.InfiniteTimeSpan, script.Time);
            return null;
        });
        using var channel = script.Channel(server, FakeSink.With("R1"));

        await script.Drive(channel.Session.GetAccessTokenAsync(default));

        var at = script.Presented.Select(p => p.At).ToArray();
        Assert.Equal(4, at.Length);
        Assert.True(at[2] - at[0] <= TimeSpan.FromSeconds(9), $"Second retry at {at[2] - at[0]}.");
        Assert.True(at[3] - at[0] > TimeSpan.FromSeconds(12), $"No backoff: {at[3] - at[0]}.");
        Assert.All(script.Presented, p => Assert.Equal("R1", p.Refresh));
    }

    // Escenario: error, la persistencia falla y se recupera (N4)
    [Fact]
    public async Task While_the_new_token_cannot_be_persisted_nothing_else_is_sent()
    {
        var script = new Script();
        var server = script.Server();
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);
        Assert.Equal("A1", await channel.Session.GetAccessTokenAsync(default));
        script.Time.Advance(TimeSpan.FromSeconds(700));
        sink.FailuresLeft = 2;
        sink.Attempts = 0;

        var first = channel.Http.GetAsync("api/backup/device/jobs");
        var second = channel.Http.GetAsync("api/backup/device/jobs");

        Assert.Equal(DeviceSessionState.CredentialNotPersisted, channel.Session.State);
        var sentWhileFailing = server.Requests.Count;
        // Not even a request that needs no token leaves.
        var anonymous = channel.Http.GetAsync(".well-known/openid-configuration");
        Assert.Equal(0, Count(server, "/api/backup/device/jobs"));
        script.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, sink.Attempts);
        Assert.Equal(sentWhileFailing, server.Requests.Count);

        await script.Drive(() => first.IsCompleted && second.IsCompleted && anonymous.IsCompleted);

        Assert.Equal(3, sink.Attempts);
        Assert.Equal(["R2", "R3"], sink.Persisted);
        Assert.Equal(DeviceSessionState.Active, channel.Session.State);
        Assert.All(server.Requests.Where(r => r.Uri.AbsolutePath == "/api/backup/device/jobs"), r => Assert.Equal("Bearer A2", r.Header("Authorization")));
        Assert.Equal(2, Count(server, "/connect/token"));
    }

    [Fact]
    public async Task A_failed_link_does_not_leave_the_rotated_token_off_the_disk()
    {
        var script = new Script();
        var server = script.Server(other: r => r.Body.Contains("link_code", StringComparison.Ordinal)
            ? FakeServer.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
            : null);
        var sink = FakeSink.With("R1");
        sink.FailuresLeft = 1;
        using var channel = script.Channel(server, sink);
        using var caller = new CancellationTokenSource();
        var waiting = channel.Session.GetAccessTokenAsync(caller.Token);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        await Assert.ThrowsAsync<ProtocolException>(() =>
            channel.Session.LinkAsync(ClientTestKit.Primary, "WRONG", "Portátil", "linux", default));
        await script.Drive(() => sink.Persisted.Count > 0);

        Assert.Equal("R2", sink.Persisted[0]);
        Assert.Equal(DeviceSessionState.Active, channel.Session.State);
    }

    // Escenario: error, conexión rechazada al refrescar (N5)
    [Fact]
    public async Task The_refresh_token_is_not_presented_while_the_server_refuses_the_connection()
    {
        var script = new Script();
        var server = script.Server(other: _ => script.Now < TimeSpan.FromSeconds(30)
            ? throw new HttpRequestException(HttpRequestError.ConnectionError)
            : null);
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        var token = await script.Drive(channel.Session.GetAccessTokenAsync(default));

        Assert.Equal("A1", token);
        var presented = Assert.Single(script.Presented);
        Assert.Equal("R1", presented.Refresh);
        Assert.True(presented.At >= TimeSpan.FromSeconds(30));
        Assert.True(Count(server, "/.well-known/openid-configuration") > 1);
        Assert.Equal(DeviceSessionState.Active, channel.Session.State);
    }

    [Fact]
    public async Task A_refresh_that_never_left_does_not_open_the_grace()
    {
        var script = new Script();
        var server = script.Server((_, attempt) => attempt == 1
            ? throw new HttpRequestException(HttpRequestError.ConnectionError)
            : Task.FromResult<HttpResponseMessage?>(null));
        using var channel = script.Channel(server, FakeSink.With("R1"));

        var token = await script.Drive(channel.Session.GetAccessTokenAsync(default));

        Assert.Equal("A1", token);
        Assert.Equal(["R1", "R1"], script.Presented.Select(p => p.Refresh));
        Assert.True(script.Presented[1].At > TimeSpan.Zero, "It waits before trying again.");
        Assert.Equal(2, Count(server, "/.well-known/openid-configuration"));
    }

    // Escenario: permiso denegado, credencial reutilizada
    [Fact]
    public async Task Invalid_grant_leaves_the_session_in_RelinkRequired_and_nothing_else_is_asked()
    {
        var script = new Script();
        var server = script.Server((_, _) => Task.FromResult<HttpResponseMessage?>(
            FakeServer.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")));
        using var channel = script.Channel(server, FakeSink.With("R1"));

        var first = await Assert.ThrowsAsync<ProtocolException>(() => channel.Session.GetAccessTokenAsync(default));
        var sent = server.Requests.Count;
        var again = await Assert.ThrowsAsync<ProtocolException>(() => channel.Session.GetAccessTokenAsync(default));
        script.Time.Advance(TimeSpan.FromHours(1));

        Assert.Equal("invalid_grant", first.Code);
        Assert.Equal("invalid_grant", again.Code);
        Assert.Equal(DeviceSessionState.RelinkRequired, channel.Session.State);
        Assert.Equal(sent, server.Requests.Count);
        Assert.Single(script.Presented);
    }

    // Escenario: un solo refresco a la vez
    [Fact]
    public async Task Ten_concurrent_requests_cause_one_refresh()
    {
        var script = new Script();
        var held = new TaskCompletionSource<HttpResponseMessage?>();
        var server = script.Server((_, _) => held.Task);
        using var channel = script.Channel(server, FakeSink.With("R1"));

        var requests = Enumerable.Range(0, 10).Select(_ => channel.Http.GetAsync("api/backup/device/jobs")).ToArray();
        held.SetResult(null);
        await script.Drive(() => requests.All(r => r.IsCompleted));

        Assert.Single(script.Presented);
        Assert.Equal(10, Count(server, "/api/backup/device/jobs"));
    }

    [Fact]
    public async Task A_401_gets_one_new_token_and_one_resend()
    {
        var script = new Script();
        var server = script.Server(other: r => r.Header("Authorization") == "Bearer A1"
            ? FakeServer.Problem(HttpStatusCode.Unauthorized, "invalid_token")
            : null);
        using var channel = script.Channel(server, FakeSink.With("R1"));

        var response = await channel.Http.GetAsync("api/backup/device/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["R1", "R2"], script.Presented.Select(p => p.Refresh));
        Assert.Equal(2, Count(server, "/api/backup/device/jobs"));
    }

    [Fact]
    public async Task A_caller_that_gives_up_does_not_abandon_the_refresh_already_sent()
    {
        var script = new Script();
        var held = new TaskCompletionSource<HttpResponseMessage?>();
        var server = script.Server((_, _) => held.Task);
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);
        using var caller = new CancellationTokenSource();

        var waiting = channel.Session.GetAccessTokenAsync(caller.Token);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        held.SetResult(null);
        await script.Drive(() => sink.Persisted.Count == 1);

        Assert.Equal(["R2"], sink.Persisted);
        Assert.Single(script.Presented);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unlinking_tells_the_server_and_forgets_the_credential(bool revoke)
    {
        var script = new Script();
        var server = script.Server();
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        await channel.Session.UnlinkAsync(revoke, default);

        var sent = Assert.Single(server.Requests, r => r.Uri.AbsolutePath == "/api/devices/me/unlink");
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal($$"""{"revoke":{{(revoke ? "true" : "false")}}}""", sent.Body);
        Assert.Equal("Bearer A1", sent.Header("Authorization"));
        Assert.Equal(1, sink.Clears);
        Assert.Equal(DeviceSessionState.None, channel.Session.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_token", false)]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_token", true)]
    [InlineData(HttpStatusCode.Conflict, "device_not_active", false)]
    public async Task An_unlink_that_had_already_been_applied_counts_as_success(HttpStatusCode status, string code, bool sessionRevoked)
    {
        var script = new Script();
        // With the Session revoked, the refresh that follows the 401 is refused too.
        var server = script.Server(
            (_, attempt) => Task.FromResult(sessionRevoked && attempt > 1
                ? FakeServer.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
                : null),
            r => r.Uri.AbsolutePath == "/api/devices/me/unlink" ? FakeServer.Problem(status, code) : null);
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        await channel.Session.UnlinkAsync(false, default);

        Assert.Equal(1, sink.Clears);
        Assert.Equal(DeviceSessionState.None, channel.Session.State);
    }

    [Fact]
    public async Task An_unlink_the_server_fails_keeps_the_credential_and_is_not_repeated()
    {
        var script = new Script();
        var server = script.Server(other: r => r.Uri.AbsolutePath == "/api/devices/me/unlink"
            ? FakeServer.Problem(HttpStatusCode.ServiceUnavailable, "unavailable")
            : null);
        var sink = FakeSink.With("R1");
        using var channel = script.Channel(server, sink);

        await Assert.ThrowsAsync<ProtocolException>(() => channel.Session.UnlinkAsync(false, default));

        Assert.Equal(0, sink.Clears);
        Assert.Equal(1, Count(server, "/api/devices/me/unlink"));
        Assert.Equal(DeviceSessionState.Active, channel.Session.State);
    }
}
