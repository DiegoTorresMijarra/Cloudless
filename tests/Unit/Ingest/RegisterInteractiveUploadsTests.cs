using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Interactive;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

/// <summary>Registration and cancellation of interactive uploads (ingest.md 12.3 and 12.7, issue 0146).</summary>
public class RegisterInteractiveUploadsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class PassThrough : IIngestUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    }

    private sealed class Settings(IngestSettingsSnapshot snapshot) : IIngestSettings
    {
        public IngestSettingsSnapshot Current { get; } = snapshot;
    }

    private sealed class World
    {
        public Guid User { get; } = Guid.NewGuid();
        public Guid Parent { get; } = Guid.NewGuid();
        public Guid Space { get; } = Guid.NewGuid();
        public List<Upload> Rows { get; } = [];
        public List<(Guid Space, Guid User, long Bytes)> QuotaChecks { get; } = [];
        public List<QuotaShortfall> Shortfalls { get; } = [];
        public InteractiveAuthorizationResult Authorization { get; set; }
        public List<IReadOnlyCollection<string>> Cancelled { get; } = [];
        public FakeAuditLog Audit { get; } = new();
        public IngestSettingsSnapshot Snapshot { get; set; } = new();
        public int Open { get; set; }

        public World() => Authorization = new InteractiveAuthorizationResult.Allowed(Space, 128);

        public CurrentPrincipal Principal => new(PrincipalType.User, User, User, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

        private IUploadRepository Repository()
        {
            var (repository, fake) = Fake<IUploadRepository>.Create();
            fake.Members["LockUserRegistrationAsync"] = _ => null;
            fake.Members["CountOpenInteractiveAsync"] = _ => Open;
            fake.Members["AddManyAsync"] = a => { Rows.AddRange((IReadOnlyList<Upload>)a[0]!); return (IReadOnlyList<Upload>)a[0]!; };
            fake.Members["GetAsync"] = a => Rows.FirstOrDefault(u => u.Id == (UploadId)a[0]!);
            fake.Members["ListByCorrelationAsync"] = a => (IReadOnlyList<Upload>)[.. Rows.Where(u => u.CorrelationId == (CorrelationId)a[0]!)];
            return repository;
        }

        public RegisterInteractiveUploads Register()
        {
            var (storage, fake) = Fake<IStorageIngestion>.Create();
            fake.Members["AuthorizeInteractiveUploadAsync"] = _ => Authorization;
            fake.Members["ValidateName"] = a => (string)a[0]! is ".." or "." ? new NameValidationResult.Invalid("invalid_name") : new NameValidationResult.Ok((string)a[0]!);
            fake.Members["CheckQuotaAsync"] = a =>
            {
                QuotaChecks.Add(((Guid)a[0]!, (Guid)a[1]!, (long)a[2]!));
                return (IReadOnlyList<QuotaShortfall>)Shortfalls;
            };
            return new(Repository(), new PassThrough(), storage, new Settings(Snapshot), new FakeClock(T0));
        }

        public CancelInteractiveUploads Cancel()
        {
            var (ingest, fake) = Fake<IIngestUploads>.Create();
            fake.Members["CancelUploadsAsync"] = a =>
            {
                Cancelled.Add((IReadOnlyCollection<string>)a[0]!);
                Assert.Equal(CancelReasons.UserCancelled, a[1]);
                return ((IReadOnlyCollection<string>)a[0]!).Count;
            };
            return new(Repository(), ingest, Audit, new FakeClock(T0));
        }

        public RegisterInteractiveCommand Command(params (string Key, string Path, long Size)[] items) => new(Principal, Parent,
            [.. items.Select(i => new RegisterInteractiveElement(i.Key, i.Path, i.Size, "2026-02-01T00:00:00Z", "AddVersion", null))]);
    }

    private static async Task<RegisterInteractiveResult.Rejected> Rejected(World world, RegisterInteractiveCommand command)
    {
        var result = await world.Register().ExecuteAsync(command, default);
        Assert.Empty(world.Rows);
        return Assert.IsType<RegisterInteractiveResult.Rejected>(result);
    }

    [Fact]
    public async Task Valid_elements_are_registered_Ready_and_invalid_ones_answer_their_code()
    {
        var world = new World();

        var result = await world.Register().ExecuteAsync(world.Command(("1", "a.pdf", 1), ("2", "x/../y.txt", 2), ("3", "a.pdf", 3), ("4", "img/b.jpg", 4)), default);

        var registered = Assert.IsType<RegisterInteractiveResult.Registered>(result);
        Assert.Equal([null, "invalid_path", "duplicate_entry", null], registered.Items.Select(i => i.ErrorCode));
        Assert.Equal(["a.pdf", "img/b.jpg"], world.Rows.Select(u => u.NodePath));
        Assert.Equal([registered.Items[0].UploadId, registered.Items[3].UploadId], world.Rows.Select(u => u.Id.Value));
        Assert.Null(registered.Items[1].UploadId);
        Assert.All(world.Rows, u =>
        {
            Assert.Equal(UploadKind.Interactive, u.Kind);
            Assert.Equal(UploadState.Ready, u.State);
            Assert.Equal(registered.BatchId, u.CorrelationId.Value);
            Assert.Equal(world.User, u.UserId.Value);
            Assert.Equal(world.Parent, u.BaseNodeId.Value);
        });
        Assert.Equal([(world.Space, world.User, 5L)], world.QuotaChecks);
    }

    [Fact]
    public async Task A_shape_error_or_a_missing_parent_is_invalid_batch()
    {
        var world = new World();
        Assert.Equal("invalid_batch", (await Rejected(world, world.Command() with { ParentNodeId = world.Parent })).Code);
        Assert.Equal("invalid_batch", (await Rejected(world, world.Command(("1", "a", 1)) with { ParentNodeId = null })).Code);
        Assert.Equal("invalid_batch", (await Rejected(world, world.Command(("1", "a", 1), ("1", "b", 1)))).Code);
    }

    [Fact]
    public async Task A_batch_over_the_maximum_is_batch_too_large()
    {
        var world = new World { Snapshot = new IngestSettingsSnapshot { InteractiveBatchMaxItems = 1 } };
        Assert.Equal("batch_too_large", (await Rejected(world, world.Command(("1", "a", 1), ("2", "b", 1)))).Code);
    }

    [Theory]
    [InlineData("node_not_found")]
    [InlineData("node_action_denied")]
    [InlineData("not_a_folder")]
    [InlineData("node_in_trash")]
    [InlineData("space_deleting")]
    [InlineData("storage_busy")]
    public async Task A_folder_Storage_refuses_rejects_the_whole_batch_with_its_code(string code)
    {
        var world = new World { Authorization = new InteractiveAuthorizationResult.Rejected(code) };
        Assert.Equal(code, (await Rejected(world, world.Command(("1", "a", 1)))).Code);
    }

    [Fact]
    public async Task The_quota_pre_check_rejects_the_whole_batch_with_the_missing_bytes()
    {
        var world = new World();
        world.Shortfalls.Add(new QuotaShortfall("space", 100, 40, 60));

        var rejected = await Rejected(world, world.Command(("1", "a", 100)));

        Assert.Equal("quota_exceeded", rejected.Code);
        Assert.Equal(world.Shortfalls, rejected.Missing);
    }

    [Fact]
    public async Task Too_many_registered_uploads_counts_the_open_ones_and_the_batch()
    {
        var world = new World { Snapshot = new IngestSettingsSnapshot { MaxRegisteredUploadsPerUser = 3 }, Open = 2 };
        Assert.Equal("too_many_registered_uploads", (await Rejected(world, world.Command(("1", "a", 1), ("2", "b", 1)))).Code);

        Assert.IsType<RegisterInteractiveResult.Registered>(await world.Register().ExecuteAsync(world.Command(("1", "a", 1)), default));
    }

    private static async Task<(World World, Guid Batch, IReadOnlyList<string> Ids)> Registered()
    {
        var world = new World();
        var result = Assert.IsType<RegisterInteractiveResult.Registered>(
            await world.Register().ExecuteAsync(world.Command(("1", "a", 1), ("2", "b", 1)), default));
        return (world, result.BatchId, [.. result.Items.Select(i => i.UploadId!)]);
    }

    [Fact]
    public async Task The_owner_cancels_one_upload_or_the_batch_without_its_terminal_ones()
    {
        var (world, batch, ids) = await Registered();

        Assert.True(await world.Cancel().CancelUploadAsync(world.Principal, ids[0], null, default));
        world.Rows[0].Cancel(CancelReasons.UserCancelled, T0);
        Assert.True(await world.Cancel().CancelBatchAsync(world.Principal, batch, null, default));

        Assert.Equal([ids[0]], world.Cancelled[0]);
        Assert.Equal([ids[1]], world.Cancelled[^1]);
        Assert.Empty(world.Audit.Records);
    }

    [Fact]
    public async Task Another_user_finds_nothing_and_the_attempt_is_audited()
    {
        var (world, batch, ids) = await Registered();
        var other = Guid.NewGuid();
        var stranger = world.Principal with { PrincipalId = other, UserId = other };

        Assert.False(await world.Cancel().CancelUploadAsync(stranger, ids[0], "10.0.0.9", default));
        Assert.False(await world.Cancel().CancelBatchAsync(stranger, batch, "10.0.0.9", default));
        Assert.False(await world.Cancel().CancelUploadAsync(world.Principal, "unknown", null, default));
        Assert.False(await world.Cancel().CancelBatchAsync(world.Principal, Guid.NewGuid(), null, default));

        Assert.Empty(world.Cancelled);
        Assert.Equal(2, world.Audit.Records.Count);
        Assert.All(world.Audit.Records, r =>
        {
            Assert.Equal("ingest.access.denied", r.Action);
            Assert.Equal(DeviceCloud.Audit.Contracts.AuditOutcome.Denied, r.Outcome);
        });
    }

    [Fact]
    public async Task A_backup_upload_is_not_found_by_the_cancellation_routes()
    {
        var world = new World();
        var backup = UploadTests.NewUpload();
        world.Rows.Add(backup);
        var owner = world.Principal with { PrincipalId = backup.UserId.Value, UserId = backup.UserId.Value };

        Assert.False(await world.Cancel().CancelUploadAsync(owner, backup.Id.Value, null, default));
        Assert.False(await world.Cancel().CancelBatchAsync(owner, backup.CorrelationId.Value, null, default));
        Assert.Empty(world.Cancelled);
    }
}
