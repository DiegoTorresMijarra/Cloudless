using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0050 (storage.md 5.2, 6.1, 7.1, 7.2): create and administer Spaces, with fakes of every port.</summary>
public class SpaceUseCasesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeUsageCounters _usage = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeAdministrationScope Scope = new();
    private readonly SpaceUseCases _sut;

    public SpaceUseCasesTests()
    {
        var authorization = new FakeAuthorization(_spaces);
        var time = new FakeTimeProvider(Now);
        _sut = new SpaceUseCases(_spaces, new FakeUnitOfWork(), _usage, _identity, new StorageAdministrationGate(Scope), new FixedStorageSettings(), authorization,
            new NodeAccessGuard(authorization, _audit, time), _audit, _events, time);
    }

    private static CurrentPrincipal Principal(IdentityUserSummary user, SessionKind kind = SessionKind.Pwa) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), kind);

    private static CurrentPrincipal TokenOf(IdentityUserSummary user) =>
        new(PrincipalType.Token, Guid.NewGuid(), user.Id, user.Role, null, null, null);

    private async Task<SpaceView> Familia(IdentityUserSummary admin, IdentityUserSummary owner) =>
        await _sut.CreateAsync(Principal(admin), new CreateSpaceCommand("Familia", owner.Id), null, default);

    private static async Task<SpaceException> Fails(Func<Task> action) => await Assert.ThrowsAsync<SpaceException>(action);

    [Fact]
    public async Task The_superadmin_creates_a_Space_with_root_Node_default_policy_trash_and_a_zero_counter()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");

        var view = await Familia(root, lucia);

        Assert.Equal("Familia", view.Name);
        Assert.Equal("shared", view.Kind);
        Assert.Equal(lucia.Id, view.OwnerUserId);
        Assert.Equal(10, view.Versioning.MaxVersions);
        Assert.Equal(90, view.Versioning.MaxAgeDays);
        Assert.Equal(30, view.TrashDays);
        Assert.Equal(0, view.UsedBytes);
        var space = _spaces.Spaces[new SpaceId(view.Id)];
        Assert.Equal("Familia", _spaces.Roots[space.Id].Name.Value);
        Assert.Equal(space.RootNodeId, _spaces.Roots[space.Id].Id);
        Assert.Equal(0, _usage.Used[UsageScope.ForSpace(space.Id)]);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.SpaceCreated, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(root.Id), record.Principal);
        var created = Assert.IsType<SpaceCreated>(Assert.Single(_events.Published));
        Assert.Equal(view.Id, created.SpaceId);
        Assert.Equal("shared", created.Kind);
    }

    [Fact]
    public async Task An_admin_creates_a_Space_for_a_user_and_for_themselves()
    {
        var admin = _identity.Add("ana", GlobalRole.Admin);
        var lucia = _identity.Add("lucia");

        Assert.Equal(lucia.Id, (await Familia(admin, lucia)).OwnerUserId);
        var own = await _sut.CreateAsync(Principal(admin), new CreateSpaceCommand("Mia", admin.Id), null, default);
        Assert.Equal(admin.Id, own.OwnerUserId);
    }

    [Fact]
    public async Task An_admin_cannot_create_a_Space_for_another_admin()
    {
        var admin = _identity.Add("ana", GlobalRole.Admin);
        var other = _identity.Add("otto", GlobalRole.Admin);
        Scope.Restrict();

        var error = await Fails(() => Familia(admin, other));

        Assert.Equal("space_not_manageable", error.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Empty(_spaces.Spaces);
    }

    [Fact]
    public async Task A_user_cannot_create_a_Space()
    {
        var lucia = _identity.Add("lucia");

        var error = await Fails(() => Familia(lucia, lucia));

        Assert.Equal("space_not_manageable", error.Code);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task A_Token_of_the_superadmin_cannot_create_a_Space()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");

        var error = await Fails(() => _sut.CreateAsync(TokenOf(root), new CreateSpaceCommand("Familia", lucia.Id), null, default));

        Assert.Equal("interactive_session_required", error.Code);
    }

    [Fact]
    public async Task A_name_that_differs_only_in_case_is_taken()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        await Familia(root, lucia);

        var error = await Fails(() => _sut.CreateAsync(Principal(root), new CreateSpaceCommand("FAMILIA", lucia.Id), null, default));

        Assert.Equal("space_name_taken", error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    public async Task An_invalid_name_is_rejected(string name)
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");

        var error = await Fails(() => _sut.CreateAsync(Principal(root), new CreateSpaceCommand(name, lucia.Id), null, default));

        Assert.Equal("invalid_name", error.Code);
    }

    [Fact]
    public async Task A_deactivated_owner_is_not_active_and_an_unknown_owner_is_not_found()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var gone = _identity.Add("gone", status: IdentityUserStatus.Deactivated);

        Assert.Equal("owner_not_active", (await Fails(() => Familia(root, gone))).Code);
        var unknown = new IdentityUserSummary(Guid.NewGuid(), "x", "x", GlobalRole.User, IdentityUserStatus.Active, null);
        Assert.Equal("owner_not_found", (await Fails(() => Familia(root, unknown))).Code);
    }

    [Fact]
    public async Task An_invalid_policy_or_trash_days_or_quota_is_rejected_on_create()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var p = Principal(root);

        Assert.Equal("invalid_policy", (await Fails(() => _sut.CreateAsync(p,
            new CreateSpaceCommand("A", lucia.Id, Versioning: new VersioningInput(true, 0, 90)), null, default))).Code);
        Assert.Equal("invalid_trash_days", (await Fails(() => _sut.CreateAsync(p,
            new CreateSpaceCommand("B", lucia.Id, TrashDays: 0), null, default))).Code);
        Assert.Equal("invalid_quota", (await Fails(() => _sut.CreateAsync(p,
            new CreateSpaceCommand("C", lucia.Id, QuotaBytes: -1), null, default))).Code);
    }

    [Fact]
    public async Task The_owner_reads_usage_quota_and_policy()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        await _sut.SetQuotaAsync(Principal(root), created.Id, 1000, null, default);
        _usage.Used[UsageScope.ForSpace(new SpaceId(created.Id))] = 250;

        var view = await _sut.GetAsync(Principal(lucia), created.Id, null, default);

        Assert.Equal(250, view.UsedBytes);
        Assert.Equal(1000, view.QuotaBytes);
        Assert.Equal(25.0, view.UsedPercent);
        Assert.Equal(10, view.Versioning.MaxVersions);
    }

    [Fact]
    public async Task An_unrelated_user_is_denied_and_audited_and_an_unknown_Space_is_not_found()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();

        var error = await Fails(() => _sut.GetAsync(Principal(pablo), created.Id, null, default));

        Assert.Equal("node_action_denied", error.Code);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Equal("space_not_found", (await Fails(() => _sut.GetAsync(Principal(pablo), Guid.NewGuid(), null, default))).Code);
    }

    [Fact]
    public async Task A_superadmin_reading_a_foreign_Space_is_audited_as_superadmin_access()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();

        await _sut.GetAsync(Principal(root), created.Id, null, default);

        Assert.Equal(StorageAuditActions.SuperadminAccess, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Listing_returns_the_Spaces_the_principal_may_read_without_auditing()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        await Familia(root, lucia);
        await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Fotos", pablo.Id), null, default);
        _audit.Records.Clear();

        Assert.Equal(["Familia"], (await _sut.ListAsync(Principal(lucia), null, null, null, default)).Select(s => s.Name));
        Assert.Empty(_audit.Records);
        Assert.Equal(2, (await _sut.ListAsync(Principal(root), null, null, null, default)).Count);
    }

    // Finding 9: one aggregated entry per call, only when foreign Spaces are listed
    [Fact]
    public async Task A_superadmin_listing_foreign_Spaces_leaves_one_aggregated_audit_entry()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        await Familia(root, lucia);
        await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Fotos", pablo.Id), null, default);
        await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Mia", root.Id), null, default);
        _audit.Records.Clear();

        Assert.Equal(3, (await _sut.ListAsync(Principal(root), null, null, "10.0.0.1", default)).Count);

        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.SuperadminAccess, record.Action);
        Assert.Equal("list", record.Details!["operation"]);
        Assert.Equal("2", record.Details["foreignSpaces"]);

        _audit.Records.Clear();
        await _sut.ListAsync(Principal(root), root.Id, null, null, default); // only their own Space: nothing to audit
        Assert.Empty(_audit.Records);
    }

    // Finding 4: filters of GET /api/spaces
    [Fact]
    public async Task Listing_filters_by_owner_and_by_owner_inactive_and_shows_the_mark()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        var familia = await Familia(root, lucia);
        await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Fotos", pablo.Id), null, default);
        var id = new SpaceId(familia.Id);
        var s = _spaces.Spaces[id];
        var since = Now.AddDays(-2);
        _spaces.Spaces[id] = Space.Rehydrate(s.Id, s.Name, s.Kind, s.OwnerUserId, s.CreatedByUserId, s.RootNodeId, s.QuotaBytes, s.TrashDays,
            s.Versioning, s.State, since, s.CreatedAt, s.UpdatedAt);

        Assert.Equal(["Fotos"], (await _sut.ListAsync(Principal(root), pablo.Id, null, null, default)).Select(v => v.Name));
        var inactive = Assert.Single(await _sut.ListAsync(Principal(root), null, true, null, default));
        Assert.Equal("Familia", inactive.Name);
        Assert.Equal(since, inactive.OwnerInactiveSince);
        Assert.Equal(["Fotos"], (await _sut.ListAsync(Principal(root), null, false, null, default)).Select(v => v.Name));
    }

    // Finding 7
    [Fact]
    public async Task The_denial_to_create_is_audited_against_the_future_owner_not_the_caller()
    {
        var admin = _identity.Add("ana", GlobalRole.Admin);
        var other = _identity.Add("otto", GlobalRole.Admin);
        Scope.Restrict();

        await Fails(() => Familia(admin, other));

        Assert.Equal(other.Id, Assert.Single(_audit.Records).TargetId);
    }

    // Finding 8
    [Fact]
    public async Task A_non_interactive_session_is_denied_and_audited()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");

        await Fails(() => _sut.CreateAsync(TokenOf(root), new CreateSpaceCommand("Familia", lucia.Id), null, default));

        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal("interactive_session_required", record.Details!["error"]);
    }

    // Finding 10
    [Fact]
    public async Task An_update_that_changes_nothing_neither_writes_nor_audits()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();
        var before = _spaces.Updates;

        var view = await _sut.UpdateAsync(Principal(lucia), created.Id, new UpdateSpaceCommand("Familia", created.TrashDays), null, default);
        await _sut.UpdateAsync(Principal(lucia), created.Id, new UpdateSpaceCommand(null, null), null, default);

        Assert.Equal("Familia", view.Name);
        Assert.Equal(before, _spaces.Updates);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_missing_owner_is_a_validation_error_not_a_404()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);

        Assert.Equal("invalid_owner", (await Fails(() => _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Otro", Guid.Empty), null, default))).Code);
        Assert.Equal("invalid_owner", (await Fails(() => _sut.ChangeOwnerAsync(Principal(root), created.Id, Guid.Empty, null, default))).Code);
    }

    [Fact]
    public async Task The_used_percent_is_capped_at_100_when_usage_exceeds_the_quota()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        await _sut.SetQuotaAsync(Principal(root), created.Id, 100, null, default);
        _usage.Used[UsageScope.ForSpace(new SpaceId(created.Id))] = 250;

        Assert.Equal(100.0, (await _sut.GetAsync(Principal(lucia), created.Id, null, default)).UsedPercent);
    }

    [Fact]
    public async Task The_owner_renames_the_Space_and_changes_trash_days_with_audit()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();

        var view = await _sut.UpdateAsync(Principal(lucia), created.Id, new UpdateSpaceCommand("Casa", 60), null, default);

        Assert.Equal("Casa", view.Name);
        Assert.Equal(60, view.TrashDays);
        Assert.Equal(StorageAuditActions.SpaceUpdated, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Renaming_to_a_taken_name_or_with_invalid_trash_days_fails()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Fotos", lucia.Id), null, default);

        Assert.Equal("space_name_taken", (await Fails(() => _sut.UpdateAsync(Principal(lucia), created.Id, new UpdateSpaceCommand("fotos", null), null, default))).Code);
        Assert.Equal("invalid_trash_days", (await Fails(() => _sut.UpdateAsync(Principal(lucia), created.Id, new UpdateSpaceCommand(null, 99999), null, default))).Code);
    }

    [Fact]
    public async Task The_superadmin_sets_and_clears_the_quota_and_a_negative_quota_is_invalid()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();

        Assert.Equal(5000, (await _sut.SetQuotaAsync(Principal(root), created.Id, 5000, null, default)).QuotaBytes);
        Assert.Null((await _sut.SetQuotaAsync(Principal(root), created.Id, null, null, default)).QuotaBytes);
        Assert.Equal([StorageAuditActions.QuotaChanged, StorageAuditActions.QuotaChanged], _audit.Records.Select(r => r.Action));
        Assert.All(_audit.Records, r => Assert.Equal("space", r.Details["scope"]));
        Assert.Equal(("none", "5000"), (_audit.Records[0].Details["previousQuotaBytes"], _audit.Records[0].Details["quotaBytes"]));
        Assert.Equal("invalid_quota", (await Fails(() => _sut.SetQuotaAsync(Principal(root), created.Id, -1, null, default))).Code);
    }

    [Fact]
    public async Task The_owner_cannot_set_the_quota_and_the_denial_is_audited_against_the_Space()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        _audit.Records.Clear();

        var error = await Fails(() => _sut.SetQuotaAsync(Principal(lucia), created.Id, 10, null, default));

        Assert.Equal("space_not_manageable", error.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(created.Id, record.TargetId);
    }

    [Fact]
    public async Task The_owner_changes_with_events_audit_and_owner_checks()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        var gone = _identity.Add("gone", status: IdentityUserStatus.Deactivated);
        var created = await Familia(root, lucia);
        _audit.Records.Clear();
        _events.Published.Clear();

        var view = await _sut.ChangeOwnerAsync(Principal(root), created.Id, pablo.Id, null, default);

        Assert.Equal(pablo.Id, view.OwnerUserId);
        Assert.Equal(StorageAuditActions.SpaceOwnerChanged, Assert.Single(_audit.Records).Action);
        var changed = Assert.IsType<SpaceOwnerChanged>(Assert.Single(_events.Published));
        Assert.Equal(lucia.Id, changed.OldOwnerUserId);
        Assert.Equal(pablo.Id, changed.NewOwnerUserId);
        Assert.Equal("owner_not_active", (await Fails(() => _sut.ChangeOwnerAsync(Principal(root), created.Id, gone.Id, null, default))).Code);
        Assert.Equal("owner_not_found", (await Fails(() => _sut.ChangeOwnerAsync(Principal(root), created.Id, Guid.NewGuid(), null, default))).Code);
    }

    [Fact]
    public async Task An_admin_cannot_hand_a_Space_to_another_admin()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var admin = _identity.Add("ana", GlobalRole.Admin);
        var other = _identity.Add("otto", GlobalRole.Admin);
        var created = await _sut.CreateAsync(Principal(root), new CreateSpaceCommand("Mia", admin.Id), null, default);

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(admin), created.Id, other.Id, null, default));

        // 0082: the Space is in scope; the destination is a manageable user, and only the superadmin hands a Space to an assigned one.
        Assert.Equal("owner_change_requires_superadmin", error.Code);
    }

    [Fact]
    public async Task A_Space_that_is_being_deleted_cannot_be_administered()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var created = await Familia(root, lucia);
        var id = new SpaceId(created.Id);
        var s = _spaces.Spaces[id];
        _spaces.Spaces[id] = Space.Rehydrate(s.Id, s.Name, s.Kind, s.OwnerUserId, s.CreatedByUserId, s.RootNodeId, s.QuotaBytes, s.TrashDays,
            s.Versioning, SpaceState.Deleting, null, s.CreatedAt, s.UpdatedAt);

        Assert.Equal("space_deleting", (await Fails(() => _sut.SetQuotaAsync(Principal(root), created.Id, 1, null, default))).Code);
    }
}
