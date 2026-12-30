using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Groups;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0083: use cases of the flat user groups (authorization.md 6, 10.2). Application layer, with fakes.</summary>
public class GroupServiceTests
{
    private sealed class FakeIdentity(params IdentityUserSummary[] users) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Task.FromResult(users.FirstOrDefault(u => u.Id == userId));
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeScope(HashSet<(Guid Admin, Guid User)> assigned) : IAdministrationScope
    {
        public Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct) =>
            Task.FromResult(principal.Role == GlobalRole.Superadmin || (principal.Role == GlobalRole.Admin && assigned.Contains((principal.UserId, userId))));

        public Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeGroups : IGroupRepository
    {
        public Dictionary<Guid, UserGroup> Groups { get; } = [];
        public HashSet<(Guid Group, Guid User)> Members { get; } = [];
        public Dictionary<Guid, int> Aces { get; } = [];
        public int Locks { get; private set; }
        public GroupQuery? LastQuery { get; private set; }

        public Task<UserGroup?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Groups.GetValueOrDefault(id));
        public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) => Task.FromResult(Groups.Values.Any(g => g.NormalizedName == normalizedName));
        public Task<IReadOnlyList<Guid>> ListGroupIdsOfUserAsync(Guid user, CancellationToken ct) => throw new NotSupportedException();

        public Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct)
        {
            LastQuery = query;
            var items = Groups.Values
                .Where(g => query.ManagedByAdminUserId is null || g.ManagedByAdminUserId == query.ManagedByAdminUserId)
                .Where(g => query.NameContains is null || g.NormalizedName.Contains(query.NameContains.ToUpperInvariant(), StringComparison.Ordinal))
                .OrderBy(g => g.Id)
                .Select(g => new GroupSummary(g.Id, g.Name, g.ManagedByAdminUserId, Members.Count(m => m.Group == g.Id), g.CreatedAt!.Value)).ToList();
            return Task.FromResult(new Page<GroupSummary>(items, null));
        }

        public Task<IReadOnlyList<Guid>> ListMembersAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(Members.Where(m => m.Group == id).Select(m => m.User).OrderBy(u => u).ToList());

        public async Task<bool> LockForKeyShareAsync(Guid id, CancellationToken ct) => await GetAsync(id, ct) is not null;

        public Task<UserGroup?> LockForUpdateAsync(Guid id, CancellationToken ct)
        {
            Locks++;
            return GetAsync(id, ct);
        }

        public Task AddAsync(UserGroup group, CancellationToken ct)
        {
            if (Groups.Values.Any(g => g.NormalizedName == group.NormalizedName))
                throw new AuthorizationDomainException(AuthorizationErrorCodes.GroupNameTaken, "taken");
            Groups[group.Id] = group;
            return Task.CompletedTask;
        }

        public Task UpdateAsync(UserGroup group, CancellationToken ct)
        {
            if (Groups.Values.Any(g => g.Id != group.Id && g.NormalizedName == group.NormalizedName))
                throw new AuthorizationDomainException(AuthorizationErrorCodes.GroupNameTaken, "taken");
            Groups[group.Id] = group;
            return Task.CompletedTask;
        }

        public Task<int> DeleteAsync(Guid id, CancellationToken ct)
        {
            Groups.Remove(id);
            Members.RemoveWhere(m => m.Group == id);
            var aces = Aces.GetValueOrDefault(id);
            Aces.Remove(id);
            return Task.FromResult(aces);
        }

        public Task<bool> AddMemberAsync(Guid id, Guid user, Guid by, DateTimeOffset at, CancellationToken ct) => Task.FromResult(Members.Add((id, user)));
        public Task<bool> RemoveMemberAsync(Guid id, Guid user, CancellationToken ct) => Task.FromResult(Members.Remove((id, user)));
        public Task<int> CountAcesAsync(Guid id, CancellationToken ct) => Task.FromResult(Aces.GetValueOrDefault(id));
        public Task<int> BumpAclVersionsAsync(Guid id, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class PassThroughUnitOfWork : IAuthorizationUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
        public Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct) => read(ct);
    }

    private sealed class CountingCache : IAuthorizationRequestCache
    {
        public int Clears { get; private set; }
        public Task<T> GetOrAddAsync<T>(string kind, object key, Func<Task<T>> factory) => factory();
        public void Clear() => Clears++;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];
        public Task RecordAsync(AuditRecord record, CancellationToken ct) { Records.Add(record); return Task.CompletedTask; }
    }

    private sealed class RecordingEvents : IAuthorizationEventPublisher
    {
        public List<IAuthorizationEvent> Published { get; } = [];
        public Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private static readonly IdentityUserSummary Root = Summary("root", GlobalRole.Superadmin);
    private static readonly IdentityUserSummary Ana = Summary("ana", GlobalRole.Admin);
    private static readonly IdentityUserSummary Bob = Summary("bob", GlobalRole.Admin);
    private static readonly IdentityUserSummary Marta = Summary("marta", GlobalRole.User);
    private static readonly IdentityUserSummary Luis = Summary("luis", GlobalRole.User);
    private static readonly IdentityUserSummary Gone = Summary("gone", GlobalRole.User, IdentityUserStatus.Deactivated);
    private static readonly IdentityUserSummary Plain = Summary("plain", GlobalRole.User);

    private readonly FakeGroups _groups = new();
    private readonly CountingCache _cache = new();
    private readonly RecordingAudit _audit = new();
    private readonly RecordingEvents _events = new();
    private readonly GroupService _service;

    public GroupServiceTests()
    {
        // Ana manages marta, luis and gone; Bob manages nobody.
        var assigned = new HashSet<(Guid, Guid)> { (Ana.Id, Marta.Id), (Ana.Id, Luis.Id), (Ana.Id, Gone.Id) };
        _service = new GroupService(_groups, new FakeIdentity(Root, Ana, Bob, Marta, Luis, Gone, Plain), new FakeScope(assigned), new PassThroughUnitOfWork(), _cache,
            _audit, _events, new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero)));
    }

    private static IdentityUserSummary Summary(string name, GlobalRole role, IdentityUserStatus status = IdentityUserStatus.Active) =>
        new(Guid.NewGuid(), name, "Persona " + name, role, status, null);

    private static CurrentPrincipal Actor(IdentityUserSummary user) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role,
            null, Guid.NewGuid(), SessionKind.Pwa);

    private Guid Seed(string name, IdentityUserSummary? manager, params IdentityUserSummary[] members)
    {
        var group = UserGroup.Create(Guid.NewGuid(), name, manager?.Id, Root.Id, DateTimeOffset.UnixEpoch);
        _groups.Groups[group.Id] = group;
        foreach (var member in members)
            _groups.Members.Add((group.Id, member.Id));
        return group.Id;
    }

    private AuditRecord Denial() => Assert.Single(_audit.Records, r => r.Action == AuthorizationAuditActions.AccessDenied);

    // ---- Create ----

    // Escenario: el superadmin crea el grupo "Familia"
    [Fact]
    public async Task The_superadmin_creates_a_group_without_manager_audited_with_the_cache_cleared()
    {
        var result = await _service.CreateGroupAsync(Actor(Root), "Familia", null, CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("Familia", result.Value!.Name);
        Assert.Null(result.Value.ManagedByAdminUserId);
        Assert.Contains(_groups.Groups.Values, g => g.Id == result.Value.Id && g.Name == "Familia");
        var record = Assert.Single(_audit.Records);
        Assert.Equal((AuthorizationAuditActions.GroupCreated, AuditOutcome.Succeeded, result.Value.Id), (record.Action, record.Outcome, record.TargetId));
        Assert.Equal(1, _cache.Clears);
    }

    // Escenario: nombre repetido en otra capitalización
    [Fact]
    public async Task A_name_that_differs_only_in_case_is_group_name_taken()
    {
        Seed("Familia", null);

        var result = await _service.CreateGroupAsync(Actor(Root), "familia", null, CancellationToken.None);

        Assert.Equal(("group_name_taken", false), (result.Error, result.Succeeded));
        Assert.Single(_groups.Groups);
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tab\there")]
    public async Task An_invalid_name_is_invalid_group_name(string? name)
    {
        var result = await _service.CreateGroupAsync(Actor(Root), name, null, CancellationToken.None);

        Assert.Equal("invalid_group_name", result.Error);
        Assert.Empty(_groups.Groups);
    }

    // Escenario: un admin crea "Primos"; lo gestiona él
    [Fact]
    public async Task An_admin_creates_a_group_managed_by_themselves()
    {
        var result = await _service.CreateGroupAsync(Actor(Ana), "Primos", null, CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Ana.Id, result.Value!.ManagedByAdminUserId);
        Assert.Equal(Ana.Id, _groups.Groups[result.Value.Id].ManagedByAdminUserId);
    }

    [Fact]
    public async Task An_admin_cannot_name_another_manager_and_it_is_audited_as_denied()
    {
        var result = await _service.CreateGroupAsync(Actor(Ana), "Primos", Bob.Id, CancellationToken.None);

        Assert.Equal("group_not_manageable", result.Error);
        Assert.Empty(_groups.Groups);
        Assert.Equal(AuditOutcome.Denied, Denial().Outcome);
    }

    [Fact]
    public async Task The_superadmin_names_an_admin_as_manager_but_not_a_user_nor_an_unknown_one()
    {
        var ok = await _service.CreateGroupAsync(Actor(Root), "De Ana", Ana.Id, CancellationToken.None);
        var notAdmin = await _service.CreateGroupAsync(Actor(Root), "De Marta", Marta.Id, CancellationToken.None);
        var unknown = await _service.CreateGroupAsync(Actor(Root), "De nadie", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(Ana.Id, ok.Value!.ManagedByAdminUserId);
        Assert.Equal("not_an_admin", notAdmin.Error);
        Assert.Equal("user_not_found", unknown.Error);
        Assert.Single(_groups.Groups);
    }

    // Escenario: un usuario con rol user no puede crear grupos
    [Fact]
    public async Task A_user_role_caller_is_insufficient_role_and_audited_as_denied_on_every_operation()
    {
        var group = Seed("Familia", null, Marta);
        var actor = Actor(Plain);
        var ct = CancellationToken.None;

        var results = new[]
        {
            (await _service.CreateGroupAsync(actor, "X", null, ct)).Error,
            (await _service.RenameGroupAsync(actor, group, "Y", ct)).Error,
            (await _service.DeleteGroupAsync(actor, group, true, ct)).Error,
            (await _service.ListGroupsAsync(actor, null, null, 10, ct)).Error,
            (await _service.GetGroupAsync(actor, group, ct)).Error,
            (await _service.AddGroupMemberAsync(actor, group, Luis.Id, ct)).Error,
            (await _service.RemoveGroupMemberAsync(actor, group, Marta.Id, ct)).Error,
        };

        Assert.All(results, e => Assert.Equal("insufficient_role", e));
        Assert.Equal(7, _audit.Records.Count(r => r is { Action: AuthorizationAuditActions.AccessDenied, Outcome: AuditOutcome.Denied }));
        Assert.Equal(("Familia", 1), (_groups.Groups[group].Name, _groups.Members.Count));
    }

    // Revision E3 (defensa en profundidad, authorization.md 6): un principal que no es un usuario en Sesion Pwa recibe interactive_session_required
    public static TheoryData<PrincipalType, SessionKind?> NonInteractivePrincipals => new()
    {
        { PrincipalType.Token, null },
        { PrincipalType.User, SessionKind.OAuthClient },
        { PrincipalType.Device, SessionKind.Device },
    };

    [Theory]
    [MemberData(nameof(NonInteractivePrincipals))]
    public async Task A_non_interactive_superadmin_is_interactive_session_required_and_audited_as_denied_on_every_operation(PrincipalType type, SessionKind? kind)
    {
        var group = Seed("Familia", null, Marta);
        var actor = new CurrentPrincipal(type, Root.Id, Root.Id, GlobalRole.Superadmin, null, null, kind);
        var ct = CancellationToken.None;

        var results = new[]
        {
            (await _service.CreateGroupAsync(actor, "X", null, ct)).Error,
            (await _service.RenameGroupAsync(actor, group, "Y", ct)).Error,
            (await _service.DeleteGroupAsync(actor, group, true, ct)).Error,
            (await _service.ListGroupsAsync(actor, null, null, 10, ct)).Error,
            (await _service.GetGroupAsync(actor, group, ct)).Error,
            (await _service.AddGroupMemberAsync(actor, group, Luis.Id, ct)).Error,
            (await _service.RemoveGroupMemberAsync(actor, group, Marta.Id, ct)).Error,
        };

        Assert.All(results, e => Assert.Equal("interactive_session_required", e));
        var denials = _audit.Records.Where(r => r is { Action: AuthorizationAuditActions.AccessDenied, Outcome: AuditOutcome.Denied }).ToList();
        Assert.Equal(7, denials.Count);
        Assert.All(denials, d => Assert.Equal("interactive_session_required", d.Details!["reason"]));
        Assert.Equal(("Familia", 1), (_groups.Groups[group].Name, _groups.Members.Count));
    }

    // ---- Rename ----

    [Fact]
    public async Task Renaming_audits_the_change_and_clears_the_cache()
    {
        var id = Seed("Familia", Ana);

        var result = await _service.RenameGroupAsync(Actor(Ana), id, "Parientes", CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("Parientes", _groups.Groups[id].Name);
        Assert.Equal(AuthorizationAuditActions.GroupRenamed, Assert.Single(_audit.Records).Action);
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task Renaming_to_a_taken_name_or_an_invalid_one_or_an_unknown_group_fails_with_its_code()
    {
        var id = Seed("Familia", null);
        Seed("Amigos", null);

        Assert.Equal("group_name_taken", (await _service.RenameGroupAsync(Actor(Root), id, "amigos", CancellationToken.None)).Error);
        Assert.Equal("invalid_group_name", (await _service.RenameGroupAsync(Actor(Root), id, "", CancellationToken.None)).Error);
        Assert.Equal("group_not_found", (await _service.RenameGroupAsync(Actor(Root), Guid.NewGuid(), "Z", CancellationToken.None)).Error);
        Assert.Equal("Familia", _groups.Groups[id].Name);
    }

    // Escenario: un admin intenta tocar un grupo del superadmin
    [Fact]
    public async Task An_admin_cannot_rename_a_group_of_the_superadmin_or_of_another_admin()
    {
        var root = Seed("Familia", null);
        var bobs = Seed("De Bob", Bob);

        Assert.Equal("group_not_manageable", (await _service.RenameGroupAsync(Actor(Ana), root, "Otro", CancellationToken.None)).Error);
        Assert.Equal("group_not_manageable", (await _service.RenameGroupAsync(Actor(Ana), bobs, "Otro", CancellationToken.None)).Error);
        Assert.Equal(2, _audit.Records.Count(r => r.Action == AuthorizationAuditActions.AccessDenied));
        Assert.Equal("Familia", _groups.Groups[root].Name);
    }

    // ---- Delete ----

    // Escenario: borrar un grupo con ACEs pide confirmación
    [Fact]
    public async Task Deleting_a_group_with_aces_needs_confirmation_and_then_cascades_audited_with_the_ace_count()
    {
        var id = Seed("Familia", null, Marta, Luis);
        _groups.Aces[id] = 2;

        var first = await _service.DeleteGroupAsync(Actor(Root), id, false, CancellationToken.None);

        Assert.Equal(("confirmation_required", 2), (first.Error, first.AceCount));
        Assert.True(_groups.Groups.ContainsKey(id));
        Assert.Empty(_events.Published);

        var second = await _service.DeleteGroupAsync(Actor(Root), id, true, CancellationToken.None);

        Assert.True(second.Succeeded, second.Error);
        Assert.Empty(_groups.Groups);
        Assert.Empty(_groups.Members);
        Assert.Equal(0, _groups.Aces.GetValueOrDefault(id));
        var record = Assert.Single(_audit.Records);
        Assert.Equal(AuthorizationAuditActions.GroupDeleted, record.Action);
        Assert.Equal("2", record.Details["aceCount"]);
        Assert.Equal(id, Assert.IsType<GroupDeleted>(Assert.Single(_events.Published)).GroupId);
        Assert.Equal(2, _groups.Locks); // both attempts run under the group lock
    }

    [Fact]
    public async Task Deleting_a_group_without_aces_needs_no_confirmation_and_an_unknown_group_is_not_found()
    {
        var id = Seed("Vacío", Ana);

        Assert.True((await _service.DeleteGroupAsync(Actor(Ana), id, false, CancellationToken.None)).Succeeded);
        Assert.Equal("group_not_found", (await _service.DeleteGroupAsync(Actor(Ana), id, false, CancellationToken.None)).Error);
        Assert.Equal("0", Assert.Single(_audit.Records).Details["aceCount"]);
    }

    [Fact]
    public async Task An_admin_cannot_delete_a_group_they_do_not_manage()
    {
        var id = Seed("Familia", null);

        var result = await _service.DeleteGroupAsync(Actor(Ana), id, true, CancellationToken.None);

        Assert.Equal("group_not_manageable", result.Error);
        Assert.True(_groups.Groups.ContainsKey(id));
        Assert.Empty(_events.Published);
    }

    // ---- List and get ----

    [Fact]
    public async Task The_superadmin_lists_every_group_and_an_admin_only_theirs_with_the_name_filter_passed_down()
    {
        Seed("Familia", null, Marta);
        Seed("Primos", Ana, Luis);
        Seed("De Bob", Bob);

        var all = await _service.ListGroupsAsync(Actor(Root), "fam", null, 10, CancellationToken.None);
        Assert.Equal("fam", _groups.LastQuery!.NameContains);
        Assert.Null(_groups.LastQuery.ManagedByAdminUserId);
        Assert.Equal(["Familia"], all.Value!.Items.Select(g => g.Name));

        Assert.Equal("invalid_cursor", (await _service.ListGroupsAsync(Actor(Root), null, "garbage", 10, CancellationToken.None)).Error);

        var mine = await _service.ListGroupsAsync(Actor(Ana), null, null, 10, CancellationToken.None);
        Assert.Equal(Ana.Id, _groups.LastQuery.ManagedByAdminUserId);
        var item = Assert.Single(mine.Value!.Items);
        Assert.Equal(("Primos", 1), (item.Name, item.MemberCount));
    }

    [Fact]
    public async Task Getting_a_group_returns_its_members_with_names_and_respects_manageability()
    {
        var mine = Seed("Primos", Ana, Marta, Luis);
        var root = Seed("Familia", null);

        var view = await _service.GetGroupAsync(Actor(Ana), mine, CancellationToken.None);

        Assert.Equal(["luis", "marta"], view.Value!.Members.Select(m => m.UserName).Order(StringComparer.Ordinal));
        Assert.Equal("Persona marta", view.Value.Members.Single(m => m.UserName == "marta").DisplayName);
        Assert.Equal("group_not_manageable", (await _service.GetGroupAsync(Actor(Ana), root, CancellationToken.None)).Error);
        Assert.Equal("group_not_found", (await _service.GetGroupAsync(Actor(Root), Guid.NewGuid(), CancellationToken.None)).Error);
    }

    // ---- Add member: actor x group manager x member x outcome ----

    public static TheoryData<string, string, string, string?> AddTable => new()
    {
        // actor, group manager, member, expected error (null = added)
        { "root", "none", "marta", null },        // the superadmin adds anyone, in a group without manager
        { "root", "ana", "plain", null },         // ... or in a group of an admin, assigned or not
        { "root", "none", "gone", "user_not_active" },
        { "root", "none", "root", "cannot_add_self" },
        { "ana", "ana", "marta", null },          // an admin adds an assigned user to their group
        { "ana", "ana", "plain", "user_not_manageable" },
        { "ana", "ana", "gone", "user_not_active" },
        { "ana", "ana", "bob", "user_not_manageable" }, // an admin is not manageable as a user
        { "ana", "ana", "ana", "cannot_add_self" },
        { "ana", "none", "marta", "group_not_manageable" },
        { "ana", "bob", "marta", "group_not_manageable" },
        { "bob", "ana", "marta", "group_not_manageable" },
        { "bob", "bob", "marta", "user_not_manageable" }, // bob manages nobody
    };

    [Theory]
    [MemberData(nameof(AddTable))]
    public async Task Adding_a_member_follows_the_truth_table(string actorName, string managerName, string memberName, string? expected)
    {
        var people = new Dictionary<string, IdentityUserSummary> { ["root"] = Root, ["ana"] = Ana, ["bob"] = Bob, ["marta"] = Marta, ["plain"] = Plain, ["gone"] = Gone };
        var group = Seed("G", managerName == "none" ? null : people[managerName]);

        var result = await _service.AddGroupMemberAsync(Actor(people[actorName]), group, people[memberName].Id, CancellationToken.None);

        Assert.Equal(expected, result.Error);
        Assert.Equal(expected is null, _groups.Members.Contains((group, people[memberName].Id)));
        var denied = _audit.Records.Count(r => r.Action == AuthorizationAuditActions.AccessDenied);
        Assert.Equal(expected is "user_not_manageable" or "group_not_manageable" or "cannot_add_self" ? 1 : 0, denied);
    }

    // Escenario: el admin añade a un usuario asignado a su grupo (auditado y publicado)
    [Fact]
    public async Task Adding_a_member_is_audited_published_locked_and_clears_the_cache_and_is_idempotent()
    {
        var group = Seed("Primos", Ana);

        var first = await _service.AddGroupMemberAsync(Actor(Ana), group, Marta.Id, CancellationToken.None);
        var again = await _service.AddGroupMemberAsync(Actor(Ana), group, Marta.Id, CancellationToken.None);

        Assert.True(first.Succeeded && again.Succeeded);
        Assert.Equal((true, false), (first.Value, again.Value));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((AuthorizationAuditActions.GroupMemberAdded, AuditOutcome.Succeeded, Marta.Id), (record.Action, record.Outcome, record.TargetId));
        var published = Assert.IsType<GroupMembershipChanged>(Assert.Single(_events.Published));
        Assert.Equal((group, Marta.Id, true), (published.GroupId, published.UserId, published.Added));
        Assert.Equal(2, _groups.Locks);
        Assert.True(_cache.Clears >= 1);
    }

    [Fact]
    public async Task Adding_to_an_unknown_group_or_an_unknown_user_is_not_found()
    {
        var group = Seed("Familia", null);

        Assert.Equal("group_not_found", (await _service.AddGroupMemberAsync(Actor(Root), Guid.NewGuid(), Marta.Id, CancellationToken.None)).Error);
        Assert.Equal("user_not_found", (await _service.AddGroupMemberAsync(Actor(Root), group, Guid.NewGuid(), CancellationToken.None)).Error);
    }

    // Escenario: nadie se añade a sí mismo, ni el superadmin; se comprueba antes que el resto de reglas
    [Fact]
    public async Task Self_add_is_checked_before_the_group_even_exists()
    {
        var result = await _service.AddGroupMemberAsync(Actor(Root), Guid.NewGuid(), Root.Id, CancellationToken.None);

        Assert.Equal("cannot_add_self", result.Error);
        Assert.Equal("cannot_add_self", Denial().Details["reason"]);
        Assert.Empty(_groups.Members);
    }

    // ---- Remove member ----

    // Escenario: nadie se quita a sí mismo (Q68); el superadmin sí puede quitar a marta
    [Theory]
    [InlineData("root")]
    [InlineData("ana")]
    public async Task Self_remove_is_cannot_remove_self_audited_and_leaves_the_membership(string who)
    {
        var self = who == "root" ? Root : Ana;
        var group = Seed("Familia", Ana, self, Marta);

        var result = await _service.RemoveGroupMemberAsync(Actor(self), group, self.Id, CancellationToken.None);

        Assert.Equal("cannot_remove_self", result.Error);
        Assert.Contains((group, self.Id), _groups.Members);
        Assert.Equal("cannot_remove_self", Denial().Details["reason"]);
    }

    [Fact]
    public async Task The_superadmin_removes_a_member_audited_published_and_idempotent()
    {
        var group = Seed("Familia", null, Marta);

        var first = await _service.RemoveGroupMemberAsync(Actor(Root), group, Marta.Id, CancellationToken.None);
        var again = await _service.RemoveGroupMemberAsync(Actor(Root), group, Marta.Id, CancellationToken.None);

        Assert.Equal((true, false), (first.Value, again.Value));
        Assert.Empty(_groups.Members);
        Assert.Equal(AuthorizationAuditActions.GroupMemberRemoved, Assert.Single(_audit.Records).Action);
        var published = Assert.IsType<GroupMembershipChanged>(Assert.Single(_events.Published));
        Assert.False(published.Added);
        Assert.True(_cache.Clears >= 1);
    }

    [Fact]
    public async Task An_admin_removes_any_other_member_of_their_group_even_an_unassigned_one_but_not_in_other_groups()
    {
        var mine = Seed("Primos", Ana, Plain);
        var root = Seed("Familia", null, Marta);

        Assert.True((await _service.RemoveGroupMemberAsync(Actor(Ana), mine, Plain.Id, CancellationToken.None)).Succeeded);
        Assert.Equal("group_not_manageable", (await _service.RemoveGroupMemberAsync(Actor(Ana), root, Marta.Id, CancellationToken.None)).Error);
        Assert.Contains((root, Marta.Id), _groups.Members);
        Assert.Equal("group_not_found", (await _service.RemoveGroupMemberAsync(Actor(Ana), Guid.NewGuid(), Marta.Id, CancellationToken.None)).Error);
    }

    // authorization.md 5.3: leaving a group is not monotonic. A group deny on a close Node decides; once the user is removed, a farther user ACE decides.
    [Fact]
    public async Task Removing_a_user_from_a_group_can_give_them_access_because_a_group_deny_stops_applying()
    {
        var group = Seed("Familia", null, Marta);
        EvaluationInput InputFor() => new()
        {
            Action = NodeActions.Read,
            UserId = Marta.Id,
            OwnerUserId = Guid.NewGuid(),
            GroupIds = _groups.Members.Where(m => m.User == Marta.Id).Select(m => m.Group).ToHashSet(),
            Path =
            [
                new PathNode(Guid.NewGuid(), false, [Ace.Create(AcePrincipal.Group(group), NodeActions.None, NodeActions.Read)]),
                new PathNode(Guid.NewGuid(), false, [Ace.Create(AcePrincipal.User(Marta.Id), NodeActions.Read, NodeActions.None)]),
            ],
        };

        Assert.IsNotType<EvaluationResult.Allowed>(AccessEvaluator.Evaluate(InputFor()));

        Assert.True((await _service.RemoveGroupMemberAsync(Actor(Root), group, Marta.Id, CancellationToken.None)).Succeeded);

        Assert.IsType<EvaluationResult.Allowed>(AccessEvaluator.Evaluate(InputFor()));
    }
}
