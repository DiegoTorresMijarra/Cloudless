using DeviceCloud.Backup.Application.Ports;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class AgentHeaderDiagnostics(ILogger<AgentHeaderDiagnostics> logger) : IAgentHeaderDiagnostics
{
    public void Malformed(Guid deviceId) => logger.LogWarning("Ignored a malformed DeviceCloud-Agent header of Device {DeviceId}", deviceId);
}
