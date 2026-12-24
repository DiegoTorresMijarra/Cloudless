namespace DeviceCloud.Agent.Pc.Core.Background;

public sealed class BackgroundAgent(BackgroundAgentServices services, BackgroundAgentOptions options)
{
    public Task<BackgroundExit> RunAsync(CancellationToken stopping)
    {
        _ = (services, options, stopping);
        return Task.FromResult(BackgroundExit.Stopped);
    }
}
