using System.Net;
using System.Net.Http.Headers;
using DeviceCloud.Client;
using Xunit;
using static DeviceCloud.Unit.Tests.Client.ClientTestKit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0215: a defective or hostile server cannot make the client hammer it.</summary>
public sealed class AgentSecurityRetryTests
{
    [Theory]
    [InlineData(429, 0, 1)]
    [InlineData(503, 0, 1)]
    [InlineData(503, -3600, 1)]
    [InlineData(503, 30, 30)]
    public async Task A_server_that_always_refuses_is_never_asked_twice_within_the_wait(int status, int retryAfter, int leastGap)
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ =>
        {
            var refused = FakeServer.Problem((HttpStatusCode)status, "rate_limited");
            refused.Headers.RetryAfter = retryAfter >= 0
                ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter))
                : new RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(retryAfter));
            return refused;
        });
        using var channel = Channel(server, time);

        var pending = channel.Http.SendAsync(new HttpRequestMessage(HttpMethod.Get, "api/backup/device/jobs"));
        for (var attempt = 1; attempt < 10; attempt++)
        {
            time.Advance(TimeSpan.FromSeconds(leastGap - 0.1));
            Assert.Equal(attempt, server.Requests.Count);
            time.Advance(TimeSpan.FromSeconds(0.1));
        }

        await Assert.ThrowsAsync<ProtocolException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(10, server.Requests.Count);
    }
}
