using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>Audits and publishes the removal of assignments done by the cleanup (issue 0091): system principal, one record and one event per assignment.</summary>
internal static class AssignmentRemovals
{
    public static async Task NotifyAsync(
        IAuditLog audit, IAuthorizationEventPublisher events, TimeProvider time, IEnumerable<AssignmentRow> removed, string origin, CancellationToken ct)
    {
        foreach (var row in removed)
        {
            var type = row.TargetType == AdminTargetType.Space ? "space" : "user";
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, AuthorizationAuditActions.AdminAssignmentRemoved,
                AuditOutcome.Succeeded, null, row.AdminUserId,
                new Dictionary<string, string>
                {
                    ["targetType"] = type,
                    ["targetId"] = row.TargetId.ToString(),
                    ["origin"] = origin,
                }, null), ct);
            await events.PublishAsync(new AdminAssignmentChanged(row.AdminUserId, type, row.TargetId, false, origin), ct);
        }
    }
}
