using System.Net;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Tests.Tus;
using Xunit;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0126 (backup.md 9, 10; ADR-0013, ADR-0018), integration layer (ADR-0017): per-Device limits of the protocol and of tus.
/// The framework fixed-window limiter has no clock: each partition's window starts at its first request and the tests make all their
/// requests within seconds, so no test depends on a window boundary.
/// </summary>
public sealed class RequestLimitsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Jobs = "/api/backup/device/jobs";

    // The minimum of each validated range (10 and 60): the documented 60 and 600 would need up to 600 requests inside one window, which is
    // not guaranteed when the suite runs under load (the framework limiter has no clock to control). The mechanism is the same.
    private const int Protocol = 10;
    private const int Tus = 60;
    private static readonly Dictionary<string, string> Limits = new()
    {
        ["Backup:ProtocolRequestsPerMinute"] = Protocol.ToString(), ["Backup:TusRequestsPerMinute"] = Tus.ToString(),
    };

    private static async Task<HttpResponseMessage> GetJobsAsync(TusWorld w, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Jobs);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static async Task ExhaustAsync(TusWorld w, string token, int allowed)
    {
        for (var i = 0; i < allowed; i++)
        {
            using var ok = await GetJobsAsync(w, token);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    // Escenario: limite por Device
    [Fact]
    public async Task The_next_protocol_request_of_a_Device_in_a_minute_is_429_rate_limited_with_Retry_After()
    {
        await using var w = await TusWorld.StartAsync(fixture, Limits);
        await ExhaustAsync(w, w.MovilToken, Protocol);

        using var limited = await GetJobsAsync(w, w.MovilToken);
        await TusWorld.AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retry));
        var seconds = int.Parse(retry!.Single(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 1, 60);
    }

    // Escenario: un Device no agota el limite de otro
    [Fact]
    public async Task A_limited_Device_does_not_exhaust_the_limit_of_another()
    {
        await using var w = await TusWorld.StartAsync(fixture, Limits);
        await ExhaustAsync(w, w.MovilToken, Protocol);
        using var limited = await GetJobsAsync(w, w.MovilToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        using var other = await GetJobsAsync(w, w.PcToken);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    // Escenario: tus no cuenta contra el limite del protocolo (Q76)
    [Fact]
    public async Task A_PATCH_to_its_own_upload_is_204_when_the_Device_has_used_its_protocol_limit()
    {
        await using var w = await TusWorld.StartAsync(fixture, Limits);
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, 1024);
        await ExhaustAsync(w, w.MovilToken, Protocol);
        using var limited = await GetJobsAsync(w, w.MovilToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        using var patch = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 1024);
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
    }

    // Escenario: el permiso se deniega antes que el limitador
    [Fact]
    public async Task A_non_Device_Session_is_denied_before_the_limiter_and_consumes_no_quota()
    {
        await using var w = await TusWorld.StartAsync(fixture, Limits);
        for (var i = 0; i < Protocol + 1; i++)
        {
            using var denied = new HttpRequestMessage(HttpMethod.Post, "/api/backup/runs");
            denied.Headers.Authorization = new("Bearer", w.LuciaPwa);
            denied.Content = System.Net.Http.Json.JsonContent.Create(new { jobId = Guid.NewGuid(), trigger = "manual" });
            using var response = await w.Host.SecureClient().SendAsync(denied);
            await TusWorld.AssertProblemAsync(response, HttpStatusCode.Forbidden, "device_session_required");
        }

        await ExhaustAsync(w, w.MovilToken, Protocol);
        using var limited = await GetJobsAsync(w, w.MovilToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    // Escenario: limite propio de tus (Q76)
    [Fact]
    public async Task The_next_tus_creation_is_429_rate_limited_and_a_PATCH_still_gets_204()
    {
        await using var w = await TusWorld.StartAsync(fixture, Limits);
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, 1024);
        for (var i = 1; i < Tus; i++)
        {
            using var create = await client.CreateAsync("/uploads", 1024);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, create.StatusCode);
        }

        using var limited = await client.CreateAsync("/uploads", 1024);
        await TusWorld.AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"));

        using var patch = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 1024);
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
    }
}
