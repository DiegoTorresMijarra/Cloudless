using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0081: the <c>SpaceCreated</c> handler assigns the creating admin to the new Space (authorization.md 7.5). Application layer, with fakes.</summary>
public class SpaceCreatedHandlerTests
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

    private sealed class FakeAssignments : IAdminAssignmentRepository
    {
        public List<AdminAssignment> Stored { get; } = [];

        public Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct)
        {
            if (Stored.Any(a => a.AdminUserId == assignment.AdminUserId && a.TargetType == assignment.TargetType && a.TargetId == assignment.TargetId))
                return Task.FromResult(false);
            Stored.Add(assignment);
            return Task.FromResult(true);
        }

        public Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredAssignment>> ListAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AssignmentRow>> ListPageAsync(AssignmentRow? after, int take, CancellationToken ct) => throw new NotSupportedException();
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
    private static readonly IdentityUserSummary Diego = Summary("diego", GlobalRole.User);
    private static readonly IdentityUserSummary Nuria = Summary("nuria", GlobalRole.User);

    private readonly FakeAssignments _assignments = new();
    private readonly CountingCache _cache = new();
    private readonly RecordingAudit _audit = new();
    private readonly RecordingEvents _events = new();
    private readonly SpaceCreatedHandler _handler;

    public SpaceCreatedHandlerTests()
    {
        _handler = new SpaceCreatedHandler(new FakeIdentity(Root, Ana, Diego, Nuria), _assignments, new PassThroughUnitOfWork(), _cache, _audit, _events,
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero)));
    }

    private static IdentityUserSummary Summary(string name, GlobalRole role) =>
        new(Guid.NewGuid(), name, "Persona " + name, role, IdentityUserStatus.Active, null);

    private static SpaceCreated Event(Guid? creator, Guid? space = null) => new(space ?? Guid.NewGuid(), Guid.NewGuid(), Diego.Id, "shared", creator);

    // Escenario: el admin crea un Espacio y queda asignado con origen created_by_admin
    [Fact]
    public async Task An_admin_creating_a_Space_is_assigned_to_it_with_origin_created_by_admin_audited_and_published()
    {
        var @event = Event(Ana.Id);

        await _handler.HandleAsync(@event, CancellationToken.None);

        var stored = Assert.Single(_assignments.Stored);
        Assert.Equal((Ana.Id, AdminTargetType.Space, @event.SpaceId, AdminAssignmentOrigin.CreatedByAdmin), (stored.AdminUserId, stored.TargetType, stored.TargetId, stored.Origin));
        var record = Assert.Single(_audit.Records);
        Assert.Equal(AuthorizationAuditActions.AdminAssignmentCreated, record.Action);
        Assert.Equal(AssignmentOrigins.CreatedByAdmin, record.Details!["origin"]);
        Assert.Equal("space", record.Details["targetType"]);
        Assert.Equal(@event.SpaceId.ToString(), record.Details["targetId"]);
        var published = Assert.IsType<AdminAssignmentChanged>(Assert.Single(_events.Published));
        Assert.Equal((Ana.Id, "space", @event.SpaceId, true), (published.AdminUserId, published.TargetType, published.TargetId, published.Assigned));
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task A_repeated_event_creates_no_second_assignment_audit_or_event()
    {
        var @event = Event(Ana.Id);

        await _handler.HandleAsync(@event, CancellationToken.None);
        await _handler.HandleAsync(@event, CancellationToken.None);

        Assert.Single(_assignments.Stored);
        Assert.Single(_audit.Records);
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task A_Space_created_by_the_superadmin_a_user_an_unknown_creator_or_nobody_is_not_assigned()
    {
        await _handler.HandleAsync(Event(Root.Id), CancellationToken.None);
        await _handler.HandleAsync(Event(Nuria.Id), CancellationToken.None);
        await _handler.HandleAsync(Event(Guid.NewGuid()), CancellationToken.None);
        await _handler.HandleAsync(Event(null), CancellationToken.None);

        Assert.Empty(_assignments.Stored);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }
}
