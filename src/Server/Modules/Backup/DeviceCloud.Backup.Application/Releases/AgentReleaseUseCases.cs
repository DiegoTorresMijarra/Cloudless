using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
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
    public Task<string?> CheckAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        _ = (audit, clock);
        return Task.FromResult<string?>("not_implemented");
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
