namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>Technical log of the executor. It takes no content: neither results nor messages of exceptions.</summary>
public interface IExecutionLog
{
    void Warn(Guid approvalId, string operation, string problem, string? errorType = null);
}
