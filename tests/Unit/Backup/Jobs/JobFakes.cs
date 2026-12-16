using System.Reflection;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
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
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class MemoryJobs : IBackupJobRepository
{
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

    public IAsyncEnumerable<BackupJob> ListOverdueCandidatesAsync(DateTimeOffset now, CancellationToken ct) => throw new NotImplementedException();
}

internal sealed class InlineUnitOfWork : IBackupUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}

internal sealed class RecordingDeviceLock : IBackupDeviceLock
{
    public List<DeviceId> Taken { get; } = [];

    public Task AcquireAsync(DeviceId device, CancellationToken ct)
    {
        Taken.Add(device);
        return Task.CompletedTask;
    }
}

internal static class Snapshot
{
    public static IBackupSettings Settings(int maxJobs = 20) => new FixedSettings(new BackupSettingsSnapshot { MaxJobsPerDevice = maxJobs });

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
    public Guid? DeviceOwner { get; set; }
    public Func<CurrentPrincipal, string, Guid, AuthorizationDecision> Rule { get; set; } = (_, _, _) => new AuthorizationDecision.Allowed(false);
    public DeviceRootResult? EnsureResult { get; set; }
    public List<(CurrentPrincipal Principal, string Action, Guid Node)> Authorized { get; } = [];
    public int EnsureCalls { get; private set; }
    public FakeAuditLog Audit { get; } = new();
    public MemoryJobs Jobs { get; } = new();
    public RecordingDeviceLock Lock { get; } = new();
    public FakeClock Clock { get; } = new(Now);
    public IBackupSettings Settings { get; set; } = Snapshot.Settings();

    public CurrentPrincipal Pwa => new(PrincipalType.User, Owner, Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public JobSupport Support()
    {
        var (identity, i) = Fake<IIdentityQueries>.Create();
        i.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
            (Guid)a[0]! == DeviceId ? new IdentityDeviceSummary(DeviceId, DeviceOwner ?? Owner, "Móvil", IdentityDevicePlatform.Android, DeviceStatus) : null;

        var (storage, s) = Fake<IStorageQueries>.Create();
        s.Members[nameof(IStorageQueries.GetNodeLocationAsync)] = a =>
            (Guid)a[0]! == Target || (Guid)a[0]! == CreatedRoot || (Guid)a[0]! == ExistingRoot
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

    public CreateJob Create() => new(Support(), Jobs, new InlineUnitOfWork(), Lock);

    public CreateJobCommand Command(string name = "Fotos", params string[] sources) => new(DeviceId,
        new JobDefinition(name, Target, [.. (sources.Length == 0 ? ["DCIM"] : sources).Select(n => new SourceInput(n, "/storage/emulated/0/" + n))],
            new ScheduleInput("interval", 60, null, "Europe/Madrid"), null, "keep"));

    public Task<BackupJob> StoredJobAsync(string name = "Fotos")
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(DeviceId), new DomainUserId(Owner), name, name.ToUpperInvariant(),
            new SpaceId(Space), new NodeId(Target), new NodeId(CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DomainUserId(Owner), Now));
        Jobs.Stored.Add(job);
        return Task.FromResult(job);
    }
}
