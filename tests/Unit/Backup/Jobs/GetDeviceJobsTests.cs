using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0110 (backup.md 6.2, protocolo-backup.md 4.2), Application layer with fakes (ADR-0017).</summary>
public sealed class GetDeviceJobsTests
{
    private sealed class StateStore : IDeviceBackupStateStore
    {
        public Task<IReadOnlyList<DeviceBackupState>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public List<AgentInfo?> Agents { get; } = [];
        public Task<bool> RecordRejectionAsync(DeviceId device, DeviceCloud.Backup.Domain.UserId user, int? rejectedVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct) => throw new NotSupportedException();
        public List<(Guid Device, Guid User, int Version, DateTimeOffset Now, TimeSpan Throttle)> Touches { get; } = [];

        public Task<bool> TouchAsync(DeviceId device, DeviceCloud.Backup.Domain.UserId user, int protocolVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct)
        {
            Agents.Add(agent);
            Touches.Add((device.Value, user.Value, protocolVersion, now, throttle));
            return Task.FromResult(true);
        }

        public Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct) => throw new NotImplementedException();
    }

    private static CurrentPrincipal DevicePrincipal(JobWorld w, Guid? device = null) =>
        new(PrincipalType.Device, device ?? w.DeviceId, w.Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static GetDeviceJobs UseCase(JobWorld w, StateStore state) => new(w.Support(), w.Jobs, state, new MemoryDeviceSettings(), new DeviceCloud.Backup.Application.Devices.AgentHeaderReader(new FakeClock(DateTimeOffset.UnixEpoch), new DeviceCloud.Unit.Tests.Backup.Agents.CapturingDiagnostics()));

    private static async Task<BackupJob> AddAsync(JobWorld w, string name, Guid? device = null)
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(device ?? w.DeviceId), new DeviceCloud.Backup.Domain.UserId(w.Owner), name,
            name.ToUpperInvariant(), new SpaceId(w.Space), new NodeId(w.Target), new NodeId(w.CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep,
            JobFilters.None, [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DeviceCloud.Backup.Domain.UserId(w.Owner), JobWorld.Now));
        w.Jobs.Stored.Add(job);
        return await Task.FromResult(job);
    }

    // Escenario: el agente lee sus Jobs
    [Fact]
    public async Task It_returns_only_the_non_deleted_Jobs_of_the_Device_with_the_protocol_shape()
    {
        var w = new JobWorld();
        var kept = await AddAsync(w, "Fotos");
        var disabled = await AddAsync(w, "Docs");
        disabled.Disable(new DeviceCloud.Backup.Domain.UserId(w.Owner), JobWorld.Now);
        var deleted = await AddAsync(w, "Viejo");
        deleted.Delete(new DeviceCloud.Backup.Domain.UserId(w.Owner), JobWorld.Now);
        await AddAsync(w, "Ajeno", Guid.NewGuid());

        var outcome = await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(w.DeviceId, outcome.Value!.DeviceId);
        Assert.Equal(JobWorld.Now, outcome.Value.ServerTime);
        Assert.Equal(["Docs", "Fotos"], outcome.Value.Jobs.Select(j => j.Name).Order().ToArray());
        var job = outcome.Value.Jobs.Single(j => j.Id == kept.Id.Value);
        Assert.Equal(1, job.Revision);
        Assert.True(job.Enabled);
        Assert.False(job.RunRequested);
        Assert.Equal(w.CreatedRoot, job.DeviceRootNodeId);
        Assert.Equal("keep", job.DeleteMode);
        Assert.Null(job.Filters);
        Assert.Equal("interval", job.Schedule.Kind);
        Assert.Equal("/storage/emulated/0/DCIM", Assert.Single(job.Sources).ClientPath);
        Assert.False(outcome.Value.Jobs.Single(j => j.Name == "Docs").Enabled);
    }

    // Escenario: pedir ahora marca runRequested
    [Fact]
    public async Task A_requested_run_shows_as_runRequested_and_changes_the_ETag()
    {
        var w = new JobWorld();
        var job = await AddAsync(w, "Fotos");
        var before = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;

        job.RequestRun(new DeviceCloud.Backup.Domain.UserId(w.Owner), JobWorld.Now);
        var after = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;

        Assert.True(Assert.Single(after.Jobs).RunRequested);
        Assert.NotEqual(before.ETag, after.ETag);
    }

    // Escenario: sin cambios responde 304
    [Fact]
    public async Task A_matching_If_None_Match_is_not_modified_and_a_stale_one_is_not()
    {
        var w = new JobWorld();
        await AddAsync(w, "Fotos");
        var first = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;
        Assert.False(string.IsNullOrEmpty(first.ETag));

        var same = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), first.ETag, 1, null, null, default)).Value!;
        var quoted = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), $"\"{first.ETag}\"", 1, null, null, default)).Value!;
        var stale = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), "\"other\"", 1, null, null, default)).Value!;

        Assert.True(same.NotModified);
        Assert.True(quoted.NotModified);
        Assert.False(stale.NotModified);
        Assert.Single(stale.Jobs);
    }

    // Escenario: crear o borrar un Job cambia el ETag
    [Fact]
    public async Task Creating_and_deleting_a_Job_change_the_ETag_even_though_a_deleted_one_is_not_listed()
    {
        var w = new JobWorld();
        var job = await AddAsync(w, "Fotos");
        var one = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;
        await AddAsync(w, "Docs");
        var two = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), one.ETag, 1, null, null, default)).Value!;
        job.Delete(new DeviceCloud.Backup.Domain.UserId(w.Owner), JobWorld.Now);
        var afterDelete = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), two.ETag, 1, null, null, default)).Value!;

        Assert.False(two.NotModified);
        Assert.Equal(2, two.Jobs.Count);
        Assert.False(afterDelete.NotModified);
        Assert.Equal("Docs", Assert.Single(afterDelete.Jobs).Name);
        Assert.NotEqual(two.ETag, afterDelete.ETag);
    }

    [Fact]
    public async Task The_ETag_does_not_depend_on_the_order_of_the_repository_nor_on_other_Devices()
    {
        var w = new JobWorld();
        await AddAsync(w, "Fotos");
        await AddAsync(w, "Docs");
        var a = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;
        w.Jobs.Stored.Reverse();
        await AddAsync(w, "Ajeno", Guid.NewGuid());
        var b = (await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;

        Assert.Equal(a.ETag, b.ETag);
    }

    // Escenario: el contacto se anota con límite de frecuencia
    [Fact]
    public async Task The_contact_is_touched_with_the_throttle_and_the_protocol_version_even_on_304()
    {
        var w = new JobWorld();
        await AddAsync(w, "Fotos");
        var state = new StateStore();
        var first = (await UseCase(w, state).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default)).Value!;
        await UseCase(w, state).ExecuteAsync(DevicePrincipal(w), first.ETag, 1, null, null, default);

        Assert.Equal(2, state.Touches.Count);
        Assert.All(state.Touches, t =>
        {
            Assert.Equal((w.DeviceId, w.Owner, 1, JobWorld.Now, TimeSpan.FromSeconds(60)), t);
        });
    }

    [Fact]
    public async Task A_revoked_Device_is_device_not_active_and_is_not_touched()
    {
        var w = new JobWorld { DeviceStatus = IdentityDeviceStatus.Revoked };
        var state = new StateStore();
        var outcome = await UseCase(w, state).ExecuteAsync(DevicePrincipal(w), null, 1, null, null, default);

        Assert.Equal("device_not_active", outcome.Code);
        Assert.Empty(state.Touches);
    }

    [Fact]
    public async Task An_unknown_Device_is_device_not_found()
    {
        var w = new JobWorld();
        var outcome = await UseCase(w, new StateStore()).ExecuteAsync(DevicePrincipal(w, Guid.NewGuid()), null, 1, null, null, default);

        Assert.Equal("device_not_found", outcome.Code);
    }
}
