using DeviceCloud.Authorization.Application.Ports;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// How often <see cref="ReconcileAcl"/> runs (<c>Authorization:Maintenance:ReconcileInterval</c>, authorization.md 7.9). The scheduler reads it here
/// because jobs call use cases and never the ports of an Application (architecture rule).
/// </summary>
public sealed class ReconcileAclSchedule(IAuthorizationSettings settings)
{
    public TimeSpan Interval => settings.Current.MaintenanceReconcileInterval;
}
