using System.Reflection;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>An implementation of an interface where the test supplies only the members it needs; any other call fails loudly.</summary>
internal class Fake<T> : DispatchProxy where T : class
{
    public Dictionary<string, Func<object?[], object?>> Members { get; } = [];
    public List<string> Calls { get; } = [];

    public static (T Instance, Fake<T> Fake) Create()
    {
        var instance = Create<T, Fake<T>>();
        return (instance, (Fake<T>)(object)instance);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        Calls.Add(method!.Name);
        if (!Members.TryGetValue(method.Name, out var handler))
            throw new NotImplementedException($"{typeof(T).Name}.{method.Name} is not part of this test");
        var result = handler(args ?? []);
        var returns = method.ReturnType;
        if (returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>) && result is not Task)
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(returns.GenericTypeArguments[0]).Invoke(null, [result]);
        if (returns == typeof(Task) && result is null)
            return Task.CompletedTask;
        return result;
    }
}

internal sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset current = now;
    public override DateTimeOffset GetUtcNow() => current;
    public void Advance(TimeSpan by) => current += by;
}

internal sealed class MemoryJobs : IBackupJobRepository
{
    public Task<IReadOnlyList<BackupJob>> ListAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<BackupJob>>(Stored.Where(j => !j.IsDeleted).ToList());
    public List<BackupJob> Stored { get; } = [];
    public int Added { get; private set; }
    public int Updated { get; private set; }

    public Task<BackupJob?> GetAsync(BackupJobId id, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(j => j.Id == id));

    public Task<IReadOnlyList<BackupJob>> ListByDeviceAsync(DeviceId device, bool includeDeleted, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupJob>>([.. Stored.Where(j => j.DeviceId == device && (includeDeleted || !j.IsDeleted))]);

    public Task<IReadOnlyList<BackupJob>> ListByOwnerAsync(DomainUserId owner, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupJob>>([.. Stored.Where(j => j.OwnerUserId == owner && !j.IsDeleted)]);

    public Task<bool> SourceNameTakenAsync(DeviceId device, NodeId deviceRoot, string normalizedName, BackupJobId? except, CancellationToken ct) =>
        Task.FromResult(Stored.Any(j => !j.IsDeleted && j.DeviceId == device && j.DeviceRootNodeId == deviceRoot && j.Id != except
            && j.Sources.Any(s => s.NormalizedName == normalizedName)));

    public Task<int> CountActiveByDeviceAsync(DeviceId device, CancellationToken ct) => Task.FromResult(Stored.Count(j => j.DeviceId == device && !j.IsDeleted));

    public Task AddAsync(BackupJob job, CancellationToken ct)
    {
        Added++;
        Stored.Add(job);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(BackupJob job, CancellationToken ct)
    {
        Updated++;
        return Task.CompletedTask;
    }

    public IAsyncEnumerable<BackupJob> ListOverdueCandidatesAsync(DateTimeOffset now, CancellationToken ct) =>
        Stored.Where(j => j.Enabled && !j.IsDeleted && j.CreatedAt <= now).OrderBy(j => j.CreatedAt).ToList().ToAsyncEnumerable();
}

internal sealed class InlineUnitOfWork : IBackupUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}

internal sealed class RecordingDeviceLock : IBackupDeviceLock
{
    public List<DeviceId> Taken { get; } = [];

    /// <summary>Runs when the lock is taken (a test uses it to interleave another change or to fail).</summary>
    public Action<DeviceId>? OnAcquire { get; set; }
    public CancellationTokenSource? ThrowIfCancelled { get; set; }

    public Task AcquireAsync(DeviceId device, CancellationToken ct)
    {
        Taken.Add(device);
        OnAcquire?.Invoke(device);
        ThrowIfCancelled?.Token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

internal static class Snapshot
{
    public static IBackupSettings Settings(int maxJobs = 20, int maxRuns = 10, int linkBatchSize = 200, TimeSpan? linkTimeBudget = null) =>
        new FixedSettings(new BackupSettingsSnapshot { MaxJobsPerDevice = maxJobs, MaxRunsPerDevicePerDay = maxRuns, LinkBatchSize = linkBatchSize, LinkTimeBudget = linkTimeBudget ?? TimeSpan.FromSeconds(20) });

    private sealed class FixedSettings(BackupSettingsSnapshot value) : IBackupSettings
    {
        public BackupSettingsSnapshot Current => value;
    }
}

/// <summary>The world of a Job use case: one Device of <see cref="Owner"/> whose Space has a target folder, with every collaborator replaceable.</summary>
internal sealed class JobWorld
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    public Guid Owner { get; } = Guid.NewGuid();
    public Guid DeviceId { get; } = Guid.NewGuid();
    public Guid Space { get; } = Guid.NewGuid();
    public Guid Target { get; } = Guid.NewGuid();
    public Guid ExistingRoot { get; set; } = Guid.Empty;
    public Guid CreatedRoot { get; } = Guid.NewGuid();

    public IdentityDeviceStatus DeviceStatus { get; set; } = IdentityDeviceStatus.Active;
    public DateTimeOffset? RelinkedAt { get; set; }
    /// <summary>The state of the DeviceRoot of the stored Job; null means the node does not exist.</summary>
    public StorageNodeState? RootState { get; set; } = StorageNodeState.Active;
    public MemoryRuns Runs { get; } = new();
    public RecordingEvents Events { get; } = new();
    public List<(Guid Correlation, string Reason)> CancelledUploads { get; } = [];
    public List<(string Kind, Guid Holder, string Reason)> Released { get; } = [];
    public Exception? UploadsFailure { get; set; }
    public Guid? DeviceOwner { get; set; }
    public Func<CurrentPrincipal, string, Guid, AuthorizationDecision> Rule { get; set; } = (_, _, _) => new AuthorizationDecision.Allowed(false);
    public DeviceRootResult? EnsureResult { get; set; }
    public List<(CurrentPrincipal Principal, string Action, Guid Node)> Authorized { get; } = [];
    public int EnsureCalls { get; private set; }
    public FakeAuditLog Audit { get; } = new();
    public IBackupUnitOfWork UnitOfWork { get; set; } = new InlineUnitOfWork();
    public FakeReleases Releases { get; } = new();
    public MemoryJobs Jobs { get; } = new();
    public RecordingDeviceLock Lock { get; } = new();
    public FakeClock Clock { get; } = new(Now);
    public IBackupSettings Settings { get; set; } = Snapshot.Settings();

    public CurrentPrincipal Pwa => new(PrincipalType.User, Owner, Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>Every Device that Identity lists as not revoked (backup overview, issue 0280).</summary>
    public List<IdentityDeviceSummary> OtherDevices { get; } = [];
    public MemoryPendings Pendings { get; } = new();
    public GetBackupOverview Overview() => new(Support(), AuthorizationQueries(), Identity(), Jobs, Runs, Pendings, States);

    public IIdentityQueries Identity()
    {
        var (identity, i) = Fake<IIdentityQueries>.Create();
        i.Members[nameof(IIdentityQueries.ListActiveDevicesAsync)] = a => (IReadOnlyList<IdentityDeviceSummary>)
            [.. OtherDevices.Prepend(new IdentityDeviceSummary(DeviceId, DeviceOwner ?? Owner, "Móvil", IdentityDevicePlatform.Android, DeviceStatus, RelinkedAt))
                .Where(d => d.Status != IdentityDeviceStatus.Revoked).Skip((int)a[0]!).Take((int)a[1]!)];
        return identity;
    }

    public JobSupport Support()
    {
        var (identity, i) = Fake<IIdentityQueries>.Create();
        i.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
            (Guid)a[0]! == DeviceId ? new IdentityDeviceSummary(DeviceId, DeviceOwner ?? Owner, "Móvil", IdentityDevicePlatform.Android, DeviceStatus, RelinkedAt) : null;

        var (storage, s) = Fake<IStorageQueries>.Create();
        s.Members[nameof(IStorageQueries.GetNodeLocationAsync)] = a =>
            (Guid)a[0]! == CreatedRoot
                ? (RootState is { } state ? new NodeLocation(Space, Owner, StorageNodeKind.DeviceRoot, DeviceId, state) : null)
                : (Guid)a[0]! == Target || (Guid)a[0]! == ExistingRoot
                    ? new NodeLocation(Space, Owner, (Guid)a[0]! == Target ? StorageNodeKind.Folder : StorageNodeKind.DeviceRoot, null, StorageNodeState.Active) : null;
        s.Members[nameof(IStorageQueries.ListDeviceRootIdsAsync)] = _ => (IReadOnlyList<Guid>)(ExistingRoot == Guid.Empty ? [] : [ExistingRoot]);
        s.Members[nameof(IStorageQueries.GetNodeLocationsManyAsync)] = a =>
            (IReadOnlyDictionary<Guid, NodeLocation>)((IReadOnlyCollection<Guid>)a[0]!).Where(id => id == ExistingRoot)
                .ToDictionary(id => id, _ => new NodeLocation(Space, Owner, StorageNodeKind.DeviceRoot, DeviceId, StorageNodeState.Active));
        s.Members[nameof(IStorageQueries.GetAncestorIdsAsync)] = a => (IReadOnlyList<Guid>)[(Guid)a[0]!, Space];
        s.Members[nameof(IStorageQueries.GetNodeNamesAsync)] = a =>
            (IReadOnlyDictionary<Guid, string>)((IReadOnlyCollection<Guid>)a[0]!).ToDictionary(id => id, id => id == Space ? "Familia" : "Móvil");

        var (ingestion, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ValidateName)] = a =>
            string.IsNullOrWhiteSpace((string)a[0]!) ? new NameValidationResult.Invalid("invalid_name") : new NameValidationResult.Ok(((string)a[0]!).Trim().ToUpperInvariant());

        var (roots, r) = Fake<IDeviceRootProvisioning>.Create();
        r.Members[nameof(IDeviceRootProvisioning.EnsureDeviceRootAsync)] = _ =>
        {
            EnsureCalls++;
            return EnsureResult ?? new DeviceRootResult.Ok(ExistingRoot == Guid.Empty ? CreatedRoot : ExistingRoot);
        };

        var (authorization, z) = Fake<IAuthorizationService>.Create();
        z.Members[nameof(IAuthorizationService.AuthorizeAsync)] = a =>
        {
            Authorized.Add(((CurrentPrincipal)a[0]!, (string)a[1]!, (Guid)a[2]!));
            return Rule((CurrentPrincipal)a[0]!, (string)a[1]!, (Guid)a[2]!);
        };
        return new JobSupport(identity, authorization, storage, ingestion, roots, Settings, Audit, Clock);
    }

    /// <summary>The batched decision: the same <see cref="Rule"/> Node by Node.</summary>
    public IAuthorizationQueries AuthorizationQueries()
    {
        var (queries, q) = Fake<IAuthorizationQueries>.Create();
        q.Members[nameof(IAuthorizationQueries.AuthorizeManyAsync)] = a =>
        {
            var ids = (IReadOnlyCollection<Guid>)a[2]!;
            foreach (var id in ids) Authorized.Add(((CurrentPrincipal)a[0]!, (string)a[1]!, id));
            return (IReadOnlyDictionary<Guid, AuthorizationDecision>)ids.Distinct().ToDictionary(id => id, id => Rule((CurrentPrincipal)a[0]!, (string)a[1]!, id));
        };
        return queries;
    }

    public RunTerminator Terminator()
    {
        var (uploads, u) = Fake<IIngestUploads>.Create();
        u.Members[nameof(IIngestUploads.CancelAsync)] = a =>
        {
            CancelledUploads.Add(((Guid)a[0]!, (string)a[1]!));
            if (UploadsFailure is not null) throw UploadsFailure;
            return 0;
        };
        var (ingestion, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ReleaseQuotaReservationAsync)] = a =>
        {
            Released.Add(((string)a[0]!, (Guid)a[1]!, (string)a[2]!));
            return ReleasedBytes;
        };
        return new RunTerminator(Runs, UnitOfWork, uploads, ingestion, Events, Audit, Clock);
    }

    public OpenRun Open() => new(Support(), Jobs, Runs, new InlineUnitOfWork(), Lock, Terminator(), Plan);
    public FakeAdministrationScope Scope { get; } = new();
    public long ReleasedBytes { get; set; }
    public GetRun Get() => new(Support(), Runs, Scope);
    public QueryJobs QueryJobs() => new(Support(), Jobs, Runs, Scope, AuthorizationQueries());
    public QueryRuns Query() => new(Support(), Jobs, Runs, Plan, States, Scope, Releases);
    public MemoryPlan Plan { get; } = new();
    public MemoryStates States { get; } = new();
    public HashSet<string> CommittedIds { get; } = [];
    public List<IReadOnlyCollection<string>> IngestReads { get; } = [];
    public Func<IReadOnlyCollection<string>, IReadOnlyList<UploadStatus>> IngestStatuses { get; set; } = _ => [];

    public CompleteRun Complete(MemoryPlan plan)
    {
        var (queries, q) = Fake<IIngestQueries>.Create();
        q.Members[nameof(IIngestQueries.GetManyAsync)] = a =>
        {
            var ids = (IReadOnlyCollection<string>)a[0]!;
            IngestReads.Add(ids);
            return IngestStatuses(ids);
        };
        return new CompleteRun(Support(), Runs, Jobs, plan, queries, new InlineUnitOfWork(), Terminator());
    }

    public CancelRun Cancel() => new(Support(), Runs, Terminator(), Scope);
    public ManageJob Manage() => new(Support(), Jobs, UnitOfWork, Runs, Terminator());
    public CurrentPrincipal DevicePrincipal => new(PrincipalType.Device, DeviceId, Owner, GlobalRole.User, null, null, SessionKind.Device);

    public CreateJob Create() => new(Support(), Jobs, UnitOfWork, Lock);

    public CreateJobCommand Command(string name = "Fotos", params string[] sources) => new(DeviceId,
        new JobDefinition(name, Target, [.. (sources.Length == 0 ? ["DCIM"] : sources).Select(n => new SourceInput(n, "/storage/emulated/0/" + n))],
            new ScheduleInput("interval", 60, null, "Europe/Madrid"), null, "keep"));

    public Task<BackupJob> StoredJobAsync(string name = "Fotos", DeleteMode mode = DeleteMode.Keep)
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(DeviceId), new DomainUserId(Owner), name, name.ToUpperInvariant(),
            new SpaceId(Space), new NodeId(Target), new NodeId(CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), mode, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DomainUserId(Owner), Now));
        Jobs.Stored.Add(job);
        return Task.FromResult(job);
    }
}

internal sealed class RecordingEvents : IBackupEventPublisher
{
    public List<IBackupEvent> Published { get; } = [];

    public Task PublishAsync(IBackupEvent @event, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Published.Add(@event);
        return Task.CompletedTask;
    }
}

internal sealed class MemoryRuns : IBackupRunRepository
{
    public Task<IReadOnlyList<BackupRun>> ListLatestByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct) => Task.FromResult<IReadOnlyList<BackupRun>>(
        Stored.Where(r => jobs.Contains(r.JobId)).GroupBy(r => r.JobId).Select(g => g.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id.Value).First()).ToList());
    public List<BackupRun> Stored { get; } = [];
    /// <summary>Starts counted for the Device in the window, beyond the stored Runs.</summary>
    public int ExtraStarted { get; set; }
    public DateTimeOffset? LastSince { get; private set; }
    /// <summary>Runs inside TryAddAsync before the check, to simulate a concurrent insert.</summary>
    public Action? OnTryAdd { get; set; }

    public Task<BackupRun?> GetAsync(BackupRunId id, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(r => r.Id == id));
    /// <summary>Runs inside LockAsync once the row is found, to simulate a write that wins the race for the lock.</summary>
    public Action<BackupRun>? OnLock { get; set; }

    public async Task<BackupRun?> LockAsync(BackupRunId id, CancellationToken ct)
    {
        var run = await GetAsync(id, ct);
        if (run is not null) OnLock?.Invoke(run);
        return run;
    }

    public Task<BackupRun?> FindActiveByJobAsync(BackupJobId job, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(r => r.JobId == job && r.IsActive));

    public Task<RunInsertResult> TryAddAsync(BackupRun run, CancellationToken ct)
    {
        OnTryAdd?.Invoke();
        var active = Stored.FirstOrDefault(r => r.JobId == run.JobId && r.IsActive);
        if (active is not null) return Task.FromResult(RunInsertResult.AlreadyActive(active));
        Stored.Add(run);
        return Task.FromResult(RunInsertResult.Added);
    }

    public Task<int> CountStartedSinceAsync(DeviceId device, DateTimeOffset since, CancellationToken ct)
    {
        LastSince = since;
        return Task.FromResult(ExtraStarted + Stored.Count(r => r.DeviceId == device && r.StartedAt >= since));
    }

    public Task UpdateAsync(BackupRun run, CancellationToken ct) => Task.CompletedTask;
    public Task<Page<BackupRun>> ListByJobAsync(BackupJobId job, RunQuery query, CancellationToken ct)
    {
        var ordered = Stored.Where(r => r.JobId == job && (query.State is null || r.State == query.State)).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id.Value).ToList();
        var start = 0;
        if (query.Cursor is not null)
        {
            var at = ordered.FindIndex(r => $"{r.StartedAt.UtcTicks}.{r.Id.Value:N}" == query.Cursor);
            if (at < 0 && !(query.Cursor.Contains('.') && long.TryParse(query.Cursor.Split('.')[0], out _))) throw new FormatException("cursor");
            start = at + 1;
        }
        var items = ordered.Skip(start).Take(query.Limit).ToList();
        var next = start + items.Count < ordered.Count && items.Count > 0 ? $"{items[^1].StartedAt.UtcTicks}.{items[^1].Id.Value:N}" : null;
        return Task.FromResult(new Page<BackupRun>(items, next));
    }
    public IAsyncEnumerable<BackupRun> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct) => throw new NotImplementedException();
    public IAsyncEnumerable<BackupRun> ListActiveByDeviceAsync(DeviceId device, CancellationToken ct) => Snapshot(Stored.Where(r => r.DeviceId == device && r.IsActive));
    public IAsyncEnumerable<BackupRun> ListActiveByUserAsync(DomainUserId user, CancellationToken ct) => Snapshot(Stored.Where(r => r.UserId == user && r.IsActive));
    public IAsyncEnumerable<BackupRun> ListActiveDevicesRunsAsync(CancellationToken ct) => Snapshot(Stored.Where(r => r.IsActive));

    private static async IAsyncEnumerable<BackupRun> Snapshot(IEnumerable<BackupRun> runs)
    {
        foreach (var run in runs.ToList()) yield return run;
        await Task.CompletedTask;
    }
    public IAsyncEnumerable<BackupRun> ListTerminalWithPendingCleanupAsync(CancellationToken ct) => Snapshot(Stored.Where(r => r.IsTerminal && r.CleanupCompletedAt is null));
}

/// <summary>An in-memory <see cref="IPendingDeletionRepository"/> for the unit tests of issue 0121.</summary>
internal sealed class MemoryPendings : IPendingDeletionRepository
{
    public List<PendingDeletion> Stored { get; } = [];
    public Dictionary<PendingDeletionId, List<PendingDeletionItem>> Items { get; } = [];

    public Task<PendingDeletion?> GetAsync(PendingDeletionId id, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(p => p.Id == id));
    public Task<PendingDeletion?> LockAsync(PendingDeletionId id, CancellationToken ct) => GetAsync(id, ct);
    public int BatchReads { get; private set; }
    public Task<IReadOnlyList<PendingDeletion>> ListPendingByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct)
    {
        BatchReads++;
        return Task.FromResult<IReadOnlyList<PendingDeletion>>([.. Stored.Where(p => jobs.Contains(p.JobId) && p.State == PendingDeletionState.Pending)]);
    }
    public Task<PendingDeletion?> FindPendingByJobAsync(BackupJobId job, CancellationToken ct) =>
        Task.FromResult(Stored.FirstOrDefault(p => p.JobId == job && p.State == PendingDeletionState.Pending));
    public Task AddAsync(PendingDeletion value, IReadOnlyList<PendingDeletionItem> items, CancellationToken ct)
    {
        Stored.Add(value);
        Items[value.Id] = [.. items];
        return Task.CompletedTask;
    }
    public Task UpdateAsync(PendingDeletion value, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<PendingDeletionItem>> ListItemsAsync(PendingDeletionId id, int offset, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PendingDeletionItem>>([.. Items.GetValueOrDefault(id, []).OrderBy(i => i.Seq).Skip(offset).Take(limit)]);
    public Task<IReadOnlyList<PendingDeletion>> ListByJobAsync(BackupJobId job, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PendingDeletion>>([.. Stored.Where(p => p.JobId == job)]);
    public Task<int> CountItemsAsync(PendingDeletionId id, CancellationToken ct) => Task.FromResult(Items.GetValueOrDefault(id, []).Count);
    public Task UpdateItemsAsync(IReadOnlyList<PendingDeletionItem> items, CancellationToken ct) => Task.CompletedTask;
    public async IAsyncEnumerable<PendingDeletion> ListExpiredAsync(DateTimeOffset now, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var p in Stored.Where(p => p.State == PendingDeletionState.Pending && p.ExpiresAt <= now).ToList()) { await Task.Yield(); yield return p; }
    }
}

internal sealed class MemoryStates : IDeviceBackupStateStore
{
    public Task<IReadOnlyList<DeviceBackupState>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeviceBackupState>>(Stored.Values.ToList());
    public Dictionary<Guid, DeviceBackupState> Stored { get; } = [];

    public Task<bool> TouchAsync(DeviceId device, DomainUserId user, int protocolVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> RecordRejectionAsync(DeviceId device, DomainUserId user, int? rejectedVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct) => Task.FromResult(true);

    public Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct) => Task.FromResult(Stored.GetValueOrDefault(device.Value));
}

internal sealed class FakeReleases : IAgentReleaseCatalog
{
    public AgentReleaseSnapshot Snapshot { get; set; } = new(null, null, null, [], [], null);

    /// <summary>Publishes <paramref name="version"/> with the windows, deb and rpm x64 packages.</summary>
    public void Publish(string version) => Snapshot = new(version, new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), new(1, 1),
        [Package("windows", "msi", $"devicecloud-agent-{version}-win-x64.msi"), Package("linux", "deb", $"devicecloud-agent_{version}_amd64.deb"),
            Package("linux", "rpm", $"devicecloud-agent-{version}.x86_64.rpm")], [], null);

    /// <summary>Publishes <paramref name="version"/> with the universal APK (backup.md 16.2) next to the PC packages.</summary>
    public void PublishWithApk(string version)
    {
        Publish(version);
        Snapshot = Snapshot with
        {
            Packages = [.. Snapshot.Packages, new("devicecloud-android", "android", "universal", "apk", $"devicecloud-android-{version}.apk", 3,
                "sha256:" + new string('a', 64), $"devicecloud-android-{version}.apk.minisig", 10100, 29, "AA:BB")],
        };
    }

    private static AgentReleasePackage Package(string os, string kind, string name) =>
        new("devicecloud-agent-pc", os, "x64", kind, name, 3, "sha256:" + new string('a', 64), name + ".minisig");

    public Task<AgentReleaseSnapshot> GetAsync(CancellationToken ct) => Task.FromResult(Snapshot);

    public Task<AgentPackageContent?> OpenPackageAsync(string fileName, CancellationToken ct) => Task.FromResult(
        Snapshot.Packages.Any(p => p.FileName == fileName || p.SignatureFileName == fileName)
            ? new AgentPackageContent(new MemoryStream([1, 2, 3]), "sha256:" + new string('a', 64)) : null);
}
