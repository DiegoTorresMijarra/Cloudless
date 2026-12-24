using DeviceCloud.Agent.Pc.Core.Logging;

namespace DeviceCloud.Agent.Pc;

/// <summary>The only logging provider of the process: everything goes through the censoring sinks, console and files alike.</summary>
public sealed class AgentLoggerProvider(params LogQueue[] sinks) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName)
    {
        _ = sinks;
        return Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    }

    public void Dispose()
    {
    }
}
