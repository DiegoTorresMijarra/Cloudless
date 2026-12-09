using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Defence in depth of the assignment use cases (authorization.md 6): only a user in a Pwa Session gets in, whatever the role. Application layer, with fakes.</summary>
public class AdminAssignmentServiceTests
{
    private readonly IdentityUserSummary _root = new(Guid.NewGuid(), "root", "root", GlobalRole.Superadmin, IdentityUserStatus.Active, null);
    private readonly IdentityUserSummary _marta = new(Guid.NewGuid(), "marta", "marta", GlobalRole.Admin, IdentityUserStatus.Active, null);
    private readonly CleanupAssignments _assignments = new();
    private readonly CleanupAudit _audit = new();
    private readonly CleanupEvents _events = new();
    private readonly AdminAssignmentService _service;

    public AdminAssignmentServiceTests()
    {
        _assignments.Add(_marta.Id, AdminTargetType.Space, Guid.NewGuid());
        _service = new AdminAssignmentService(new CleanupIdentity(_root, _marta), new CleanupStorage(), _assignments, new CleanupUnitOfWork(), new CleanupCache(), _audit, _events,
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero)));
    }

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
        var actor = new CurrentPrincipal(type, _root.Id, _root.Id, GlobalRole.Superadmin, null, null, kind);
        var target = new AssignmentTarget(AdminTargetType.Space, Guid.NewGuid());
        var ct = CancellationToken.None;

        var results = new[]
        {
            (await _service.AssignToAdminAsync(actor, _marta.Id, target, ct)).Error,
            (await _service.UnassignFromAdminAsync(actor, _marta.Id, target, ct)).Error,
            (await _service.ListAdminAssignmentsAsync(actor, _marta.Id, ct)).Error,
            (await _service.ListAdminsOfAsync(actor, target, ct)).Error,
        };
        var mine = await _service.ListMyAssignmentsAsync(actor with { Role = GlobalRole.Admin, UserId = _marta.Id }, ct);

        Assert.All(results.Append(mine.Error), e => Assert.Equal("interactive_session_required", e));
        Assert.Equal(5, _audit.Records.Count(r => r is { Action: AuthorizationAuditActions.AccessDenied, Outcome: AuditOutcome.Denied }));
        Assert.All(_audit.Records, r => Assert.Equal("interactive_session_required", r.Details!["reason"]));
        Assert.Single(_assignments.Rows);
        Assert.Empty(_events.Published);
    }
}
