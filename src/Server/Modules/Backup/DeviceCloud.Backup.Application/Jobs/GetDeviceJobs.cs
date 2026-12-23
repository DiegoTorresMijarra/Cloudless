using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

using DeviceCloud.Backup.Application.Devices;
namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>A Job as the agent reads it (protocolo-backup.md 4.2): no domain types; <c>Filters</c> is null when the Job has none.</summary>
public sealed record AgentJobView(Guid Id, string Name, int Revision, bool Enabled, Guid DeviceRootNodeId, string DeleteMode, ScheduleInput Schedule,
    IReadOnlyList<SourceInput> Sources, FiltersInput? Filters, bool RunRequested);

/// <summary>The answer of <c>GetDeviceJobs</c>. When <see cref="NotModified"/> the list is empty and the caller answers 304.</summary>
public sealed record DeviceJobsView(Guid DeviceId, DateTimeOffset ServerTime, string ETag, bool NotModified, IReadOnlyList<AgentJobView> Jobs,
    long? UploadBandwidthLimitBytesPerSecond = null);

/// <summary>
/// Issue 0110 (backup.md 6.2, protocolo-backup.md 4.2): the Jobs of the calling Device. The ETag covers every Job of the Device, deleted ones
/// included, so creating, changing or deleting a Job always invalidates the agent's copy. Every call counts as a contact.
/// </summary>
public sealed class GetDeviceJobs
{
    private const string Operation = "device.jobs";

    private readonly JobSupport _support;
    private readonly IBackupJobRepository _jobs;
    private readonly IDeviceBackupStateStore _state;

    private readonly IDeviceBackupSettingsStore _settings;
    private readonly AgentHeaderReader _agents;

    public GetDeviceJobs(JobSupport support, IBackupJobRepository jobs, IDeviceBackupStateStore state, IDeviceBackupSettingsStore settings,
        AgentHeaderReader agents)
    {
        _settings = settings;
        _support = support;
        _jobs = jobs;
        _state = state;
        _agents = agents;
    }

    public async Task<JobOutcome<DeviceJobsView>> ExecuteAsync(CurrentPrincipal principal, string? ifNoneMatch, int protocolVersion, string? sourceAddress,
        string? agentHeader, CancellationToken ct)
    {
        var (device, code) = await _support.LoadOwnDeviceAsync(principal, principal.PrincipalId, requireActive: true, Operation, sourceAddress, ct);
        if (code is not null) return JobOutcome.Fail<DeviceJobsView>(code);

        var now = _support.Now;
        await _state.TouchAsync(new DomainDeviceId(device!.Id), new DomainUserId(device.UserId), protocolVersion, _agents.Read(device.Id, agentHeader), now, _support.Settings.LastContactWriteThrottle, ct);

        var all = await _jobs.ListByDeviceAsync(new DomainDeviceId(device.Id), includeDeleted: true, ct);
        var deviceSettings = await _settings.GetAsync(new DomainDeviceId(device.Id), ct);
        var etag = ETagOf(all, deviceSettings?.Version ?? 0);
        if (Matches(ifNoneMatch, etag))
            return JobOutcome.Ok(new DeviceJobsView(device.Id, now, etag, true, [], deviceSettings?.UploadBandwidthLimitBytesPerSecond));

        var views = all.Where(j => !j.IsDeleted).OrderBy(j => j.Id.Value).Select(ToView).ToList();
        return JobOutcome.Ok(new DeviceJobsView(device.Id, now, etag, false, views, deviceSettings?.UploadBandwidthLimitBytesPerSecond));
    }

    private static AgentJobView ToView(BackupJob j)
    {
        static FiltersInput? Map(JobFilters? f) => f is null || f.Equals(JobFilters.None) ? null : new FiltersInput(f.Include, f.Exclude, f.MaxFileSizeBytes, f.ExcludeHidden);
        var s = j.Schedule;
        return new AgentJobView(j.Id.Value, j.Name, j.Revision, j.Enabled, j.DeviceRootNodeId.Value, JobView.Snake(j.DeleteMode),
            new ScheduleInput(JobView.Snake(s.Kind), s.IntervalMinutes, s.CronExpression, s.TimeZoneId, s.WifiOnly, s.ChargingOnly),
            [.. j.Sources.Select(x => new SourceInput(x.Name, x.ClientPath, Map(x.Filters)))], Map(j.Filters), j.RunRequestedAt is not null);
    }

    /// <summary>A truncated SHA-256 (16 hex characters) of the version of the Device settings and the ordered
    /// (Id, Revision, Enabled, DeletedAt, RunRequestedAt) of every Job of the Device.</summary>
    private static string ETagOf(IReadOnlyList<BackupJob> jobs, int settingsVersion)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"settings|{settingsVersion}\n") + string.Join('\n', jobs.OrderBy(j => j.Id.Value).Select(j => string.Create(CultureInfo.InvariantCulture,
            $"{j.Id.Value:N}|{j.Revision}|{(j.Enabled ? 1 : 0)}|{j.DeletedAt?.UtcTicks}|{j.RunRequestedAt?.UtcTicks}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }

    /// <summary>True when any entity tag of <c>If-None-Match</c> (weak or strong, quoted or not) is the current one, or it is <c>*</c>.</summary>
    private static bool Matches(string? header, string etag) =>
        !string.IsNullOrWhiteSpace(header)
        && header.Split(',').Select(t => t.Trim()).Any(t => t == "*" || (t.StartsWith("W/", StringComparison.Ordinal) ? t[2..] : t).Trim('"') == etag);
}
