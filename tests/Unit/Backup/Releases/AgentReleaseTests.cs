using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Releases;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using Xunit;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Releases;

/// <summary>Issue 0181, application: who reads the catalogue and when a Device has an update available.</summary>
public sealed class AgentReleaseTests
{
    private static CurrentPrincipal Principal(PrincipalType type, SessionKind kind) =>
        new(type, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), kind);

    private static (JobWorld World, GetAgentReleases Get, DownloadAgentPackage Download) Create()
    {
        var w = new JobWorld();
        w.Releases.Publish("1.5.0");
        var access = new AgentReleaseAccess(w.Audit, w.Clock);
        return (w, new GetAgentReleases(w.Releases, access), new DownloadAgentPackage(w.Releases, access));
    }

    [Theory]
    [InlineData(PrincipalType.User, SessionKind.Pwa)]
    [InlineData(PrincipalType.Device, SessionKind.Device)]
    public async Task A_Pwa_Session_and_a_Device_read_the_catalogue_and_the_packages_without_audit(PrincipalType type, SessionKind kind)
    {
        var (w, get, download) = Create();

        var catalog = await get.ExecuteAsync(Principal(type, kind), null, default);
        var package = await download.ExecuteAsync(Principal(type, kind), "devicecloud-agent-1.5.0-win-x64.msi", null, default);

        Assert.True(catalog.IsOk, catalog.Code);
        Assert.Equal(3, catalog.Value!.Packages.Count);
        Assert.True(package.IsOk, package.Code);
        Assert.Empty(w.Audit.Records);
    }

    [Theory]
    [InlineData(PrincipalType.Token, SessionKind.OAuthClient)]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    public async Task Any_other_principal_is_refused_and_audited(PrincipalType type, SessionKind kind)
    {
        var (w, get, download) = Create();

        var catalog = await get.ExecuteAsync(Principal(type, kind), "192.0.2.1", default);
        var package = await download.ExecuteAsync(Principal(type, kind), "devicecloud-agent-1.5.0-win-x64.msi", "192.0.2.1", default);

        Assert.Equal("session_kind_not_allowed", catalog.Code);
        Assert.Equal("session_kind_not_allowed", package.Code);
        Assert.Equal([("backup.access.denied", AuditOutcome.Denied), ("backup.access.denied", AuditOutcome.Denied)],
            w.Audit.Records.Select(r => (r.Action, r.Outcome)).ToArray());
    }

    [Fact]
    public async Task A_name_that_is_not_in_the_catalogue_is_package_not_found()
    {
        var (_, _, download) = Create();

        var outcome = await download.ExecuteAsync(Principal(PrincipalType.User, SessionKind.Pwa), "otro.msi", null, default);

        Assert.Equal("package_not_found", outcome.Code);
    }

    [Theory]
    [InlineData("devicecloud-agent-pc", "1.4.2", "windows", "x64", "1.5.0", true)]
    [InlineData("devicecloud-agent-pc", "1.5.0", "linux", "x64", "1.5.0", false)]
    [InlineData("devicecloud-agent-pc", "1.6.0-rc.1", "windows", "x64", "1.5.0", false)]
    [InlineData("devicecloud-agent-pc", "1.5.0-rc.1", "windows", "x64", "1.5.0", true)]
    [InlineData("devicecloud-agent-pc", "1.4.2", "linux", "arm64", null, false)]
    [InlineData("devicecloud-android", "1.4.2", "android", "universal", null, false)]
    public async Task The_status_of_a_Device_compares_its_agent_with_the_package_of_its_platform(
        string product, string version, string os, string arch, string? latest, bool available)
    {
        var w = new JobWorld();
        w.Releases.Publish("1.5.0");
        w.States.Stored[w.DeviceId] = new DeviceBackupState
        {
            DeviceId = new DomainDeviceId(w.DeviceId), UserId = new DomainUserId(w.Owner), LastContactAt = JobWorld.Now, LastProtocolVersion = 1,
            UpdatedAt = JobWorld.Now, AgentProduct = product, AgentVersion = version, AgentOs = os, AgentArch = arch, AgentReportedAt = JobWorld.Now,
        };

        var status = await w.Query().GetDeviceStatusAsync(w.Pwa, w.DeviceId, null, default);

        Assert.True(status.IsOk, status.Code);
        Assert.Equal((latest, available), (status.Value!.LatestAgentVersion, status.Value.UpdateAvailable));
    }

    [Theory]
    [InlineData("1.0.0", "arm64", "1.1.0", true)]
    [InlineData("1.0.0", "arm", "1.1.0", true)]
    [InlineData("1.0.0", "x86", "1.1.0", true)]
    [InlineData("1.1.0", "arm64", "1.1.0", false)]
    public async Task The_universal_apk_is_the_update_of_an_Android_Device_of_any_architecture(string version, string arch, string latest, bool available)
    {
        var w = new JobWorld();
        w.Releases.PublishWithApk("1.1.0");
        w.States.Stored[w.DeviceId] = new DeviceBackupState
        {
            DeviceId = new DomainDeviceId(w.DeviceId), UserId = new DomainUserId(w.Owner), LastContactAt = JobWorld.Now, LastProtocolVersion = 1,
            UpdatedAt = JobWorld.Now, AgentProduct = "devicecloud-android", AgentVersion = version, AgentOs = "android", AgentArch = arch,
            AgentReportedAt = JobWorld.Now,
        };

        var status = await w.Query().GetDeviceStatusAsync(w.Pwa, w.DeviceId, null, default);

        Assert.True(status.IsOk, status.Code);
        Assert.Equal((latest, available), (status.Value!.LatestAgentVersion, status.Value.UpdateAvailable));
    }

    [Fact]
    public async Task A_Device_that_never_sent_the_agent_header_has_no_latest_version()
    {
        var w = new JobWorld();
        w.Releases.Publish("1.5.0");

        var status = await w.Query().GetDeviceStatusAsync(w.Pwa, w.DeviceId, null, default);

        Assert.True(status.IsOk, status.Code);
        Assert.Null(status.Value!.LatestAgentVersion);
        Assert.False(status.Value.UpdateAvailable);
    }
}
