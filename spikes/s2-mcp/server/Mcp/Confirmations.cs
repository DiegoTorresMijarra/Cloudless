namespace S2.McpServer.Mcp;

/// <summary>Lets a test hold two redemptions of the same token right before either consumes it.</summary>
public interface IRedemptionGate
{
    Task WaitAsync(CancellationToken cancellationToken);
}

public sealed class OpenRedemptionGate : IRedemptionGate
{
    public Task WaitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
