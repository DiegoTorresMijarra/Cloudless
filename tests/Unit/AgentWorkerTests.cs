using DeviceCloud.Agent.Pc;
using Xunit;

namespace DeviceCloud.Unit.Tests;

public class AgentWorkerTests
{
    [Fact]
    public async Task Placeholder_worker_stops_when_the_host_requests_it()
    {
        using var worker = new AgentWorker();
        await worker.StartAsync(CancellationToken.None);

        var stopping = worker.StopAsync(CancellationToken.None);

        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
