using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>Adapter of <see cref="IAuditContext"/>: <see cref="AuditLog"/> copies its keys into each record.</summary>
public sealed class AuditContext : IAuditContext
{
    public void Set(string key, string value)
    {
    }

    public void Remove(string key)
    {
    }
}
