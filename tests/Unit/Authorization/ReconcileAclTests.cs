using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0091: <c>ReconcileAcl</c> repairs lost cleanup events: orphan NodeAcl rows and inert assignments (authorization.md 7.9). Application layer, with fakes.</summary>
public class ReconcileAclTests
{
    private static IdentityUserSummary Summary(string name, GlobalRole role) => new(Guid.NewGuid(), name, name, role, IdentityUserStatus.Active, null);

    private readonly IdentityUserSummary _marta = Summary("marta", GlobalRole.Admin);
    private readonly IdentityUserSummary _lucia = Summary("lucia", GlobalRole.User);
    private readonly CleanupAcls _acls = new();
    private readonly CleanupAssignments _assignments = new();
    private readonly CleanupStorage _storage = new();
    private readonly CleanupCache _cache = new();
    private readonly CleanupAudit _audit = new();
    private readonly CleanupEvents _events = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
    private readonly Guid _space = Guid.NewGuid();

    private ReconcileAcl Job(int batchSize = 500, params IdentityUserSummary[] extraUsers) =>
        new(_acls, _assignments, new CleanupIdentity([_marta, _lucia, .. extraUsers]), _storage, new CleanupUnitOfWork(), _cache, _audit, _events, _time) { BatchSize = batchSize };

    // Escenario: una fila NodeAcl huérfana (evento perdido) se borra y se audita authorization.acl.reconciled
    [Fact]
    public async Task An_orphan_NodeAcl_is_deleted_and_audited_with_the_count()
    {
        var alive = Guid.NewGuid();
        var orphans = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        _acls.Rows[alive] = _space;
        _storage.ExistingNodes.Add(alive);
        foreach (var orphan in orphans) _acls.Rows[orphan] = _space;

        var result = await Job(batchSize: 2).RunAsync(CancellationToken.None);

        Assert.Equal([alive], _acls.Rows.Keys);
        Assert.Equal(new ReconcileAclResult(3, 0), result);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((AuthorizationAuditActions.AclReconciled, AuditPrincipalType.System, AuditOutcome.Succeeded), (record.Action, record.Principal.Type, record.Outcome));
        Assert.Equal("3", record.Details!["count"]);
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task Nothing_to_delete_means_no_audit_and_a_second_run_changes_nothing()
    {
        var alive = Guid.NewGuid();
        _acls.Rows[alive] = _space;
        _storage.ExistingNodes.Add(alive);
        _acls.Rows[Guid.NewGuid()] = _space;

        await Job().RunAsync(CancellationToken.None);
        _audit.Records.Clear();
        var second = await Job().RunAsync(CancellationToken.None);

        Assert.Equal(new ReconcileAclResult(0, 0), second);
        Assert.Empty(_audit.Records);
        Assert.Equal([alive], _acls.Rows.Keys);
    }

    // Escenario: reconciliar una asignación inerte (evento UserRoleChanged perdido)
    [Fact]
    public async Task Inert_assignments_are_removed_with_origin_reconciled_and_valid_ones_are_kept()
    {
        var active = Guid.NewGuid();
        var deleting = Guid.NewGuid();
        var missingSpace = Guid.NewGuid();
        var demoted = Summary("demoted", GlobalRole.User);
        var notUser = Summary("notuser", GlobalRole.Admin);
        var ghost = Guid.NewGuid();
        _storage.Spaces[active] = StorageSpaceState.Active;
        _storage.Spaces[deleting] = StorageSpaceState.Deleting;
        _assignments.Add(_marta.Id, AdminTargetType.Space, active);            // valid
        _assignments.Add(_marta.Id, AdminTargetType.User, _lucia.Id);          // valid
        _assignments.Add(_marta.Id, AdminTargetType.Space, deleting);          // Space in Deleting
        _assignments.Add(_marta.Id, AdminTargetType.Space, missingSpace);      // Space gone
        _assignments.Add(_marta.Id, AdminTargetType.User, ghost);              // target user gone
        _assignments.Add(_marta.Id, AdminTargetType.User, notUser.Id);         // target no longer has role user
        _assignments.Add(demoted.Id, AdminTargetType.Space, active);           // admin no longer has role admin
        _assignments.Add(Guid.NewGuid(), AdminTargetType.Space, active);       // admin unknown

        var result = await Job(batchSize: 3, demoted, notUser).RunAsync(CancellationToken.None);

        Assert.Equal(new ReconcileAclResult(0, 6), result);
        Assert.Equivalent(new[] { new AssignmentRow(_marta.Id, AdminTargetType.Space, active), new AssignmentRow(_marta.Id, AdminTargetType.User, _lucia.Id) }, _assignments.Rows);
        Assert.Equal(6, _audit.Records.Count);
        Assert.All(_audit.Records, r =>
        {
            Assert.Equal((AuthorizationAuditActions.AdminAssignmentRemoved, AuditPrincipalType.System), (r.Action, r.Principal.Type));
            Assert.Equal(AssignmentOrigins.Reconciled, r.Details!["origin"]);
        });
        Assert.Equal(6, _events.Published.Count);
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task A_second_pass_over_inert_assignments_audits_nothing_more()
    {
        _assignments.Add(_marta.Id, AdminTargetType.Space, Guid.NewGuid());

        await Job().RunAsync(CancellationToken.None);
        var second = await Job().RunAsync(CancellationToken.None);

        Assert.Equal(new ReconcileAclResult(0, 0), second);
        Assert.Single(_audit.Records);
    }
}
