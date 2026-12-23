using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Releases;

public static class AgentReleaseErrorCodes
{
    public const string PackageNotFound = "package_not_found";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
}

/// <summary>Who may read the installers (Q97): a user in a Pwa Session or a Device. Refusals are audited.</summary>
public sealed class AgentReleaseAccess(IAuditLog audit, TimeProvider clock)
{
    public async Task<string?> CheckAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa } or { Type: PrincipalType.Device, SessionKind: SessionKind.Device })
            return null;

        var auditPrincipal = principal.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(principal.PrincipalId, principal.UserId),
            PrincipalType.Token => AuditPrincipal.Token(principal.PrincipalId, principal.UserId),
            _ => AuditPrincipal.User(principal.UserId),
        };
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), auditPrincipal, BackupAuditActions.AccessDenied, AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["reason"] = AgentReleaseErrorCodes.SessionKindNotAllowed, ["operation"] = operation }, sourceAddress), ct);
        return AgentReleaseErrorCodes.SessionKindNotAllowed;
    }
}

public sealed class GetAgentReleases(IAgentReleaseCatalog catalog, AgentReleaseAccess access)
{
    public const string Operation = "agent_releases.get";

    public async Task<JobOutcome<AgentReleaseSnapshot>> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var code = await access.CheckAsync(principal, Operation, sourceAddress, ct);
        return code is null ? JobOutcome.Ok(await catalog.GetAsync(ct)) : JobOutcome.Fail<AgentReleaseSnapshot>(code);
    }
}

public sealed class DownloadAgentPackage(IAgentReleaseCatalog catalog, AgentReleaseAccess access)
{
    public const string Operation = "agent_releases.download";

    public async Task<JobOutcome<AgentPackageContent>> ExecuteAsync(CurrentPrincipal principal, string fileName, string? sourceAddress, CancellationToken ct)
    {
        var code = await access.CheckAsync(principal, Operation, sourceAddress, ct);
        if (code is not null) return JobOutcome.Fail<AgentPackageContent>(code);
        var content = await catalog.OpenPackageAsync(fileName, ct);
        return content is null ? JobOutcome.Fail<AgentPackageContent>(AgentReleaseErrorCodes.PackageNotFound) : JobOutcome.Ok(content);
    }
}
