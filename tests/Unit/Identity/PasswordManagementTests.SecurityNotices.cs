using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.SecurityNotices;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using DeviceCloud.Audit.Contracts;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0151: the notice of a password reset done by somebody else.</summary>
public partial class PasswordManagementTests
{
    private sealed class FakeNotices(List<PasswordResetNotice> stored) : IPasswordResetNoticeRepository
    {
        private readonly HashSet<PasswordResetNoticeId> _acknowledged = [];

        public Dictionary<PasswordResetNoticeId, (DateTimeOffset At, SessionId? Session)> Acknowledgements { get; } = [];

        public Task<PasswordResetNotice?> FindAsync(PasswordResetNoticeId id, CancellationToken ct) => Task.FromResult(stored.SingleOrDefault(n => n.Id == id));

        public Task<IReadOnlyList<PasswordResetNotice>> ListUnacknowledgedAsync(UserId userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PasswordResetNotice>>([.. stored.Where(n => n.UserId == userId && !Acknowledgements.ContainsKey(n.Id))]);

        public Task<IReadOnlyList<PasswordResetNotice>> ListRecentAsync(UserId userId, DateTimeOffset since, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PasswordResetNotice>>(
                [.. stored.Where(n => n.UserId == userId && n.AcceptedAt >= since).OrderByDescending(n => n.AcceptedAt).Take(limit)]);

        public Task<bool> TryAcknowledgeAsync(PasswordResetNoticeId id, DateTimeOffset at, SessionId? session, CancellationToken ct) =>
            Task.FromResult(Acknowledgements.TryAdd(id, (at, session)));
    }

    private FakeNotices? _noticeStore;
    private FakeNotices NoticeStore => _noticeStore ??= new FakeNotices(_invitations.Notices);

    private ListSecurityNotices ListNotices() => new(NoticeStore, _users);
    private AcknowledgeSecurityNotice Acknowledge() => new(NoticeStore, _audit, _clock);
    private GetSecurityActivity Activity() => new(NoticeStore, _users, _clock);

    private async Task ResetAndAcceptAsync(User actor, User target)
    {
        var link = (await Reset().ExecuteAsync(actor.Id.Value, target.Id.Value, null, CancellationToken.None)).Invitation!;
        Assert.True((await Accept().ExecuteAsync(TokenOf(link), "una contraseña nueva larga", null, CancellationToken.None)).Succeeded);
    }

    // Escenario: restablecimiento por un admin
    [Fact]
    public async Task A_reset_issued_by_another_user_leaves_a_notice_with_its_issuer_and_dates()
    {
        var issuedAt = _clock.GetUtcNow();
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        _clock.Advance(TimeSpan.FromHours(2));
        await Accept().ExecuteAsync(TokenOf(link), "una contraseña nueva larga", null, CancellationToken.None);

        var notice = Assert.Single(await ListNotices().ExecuteAsync(_lucia.Id.Value, CancellationToken.None));

        Assert.Equal("password_reset_by_admin", notice.Kind);
        Assert.Equal(new NoticeIssuer(_admin.Id.Value, "ana", "Persona ana"), notice.IssuedBy);
        Assert.Equal(issuedAt, notice.IssuedAt);
        Assert.Equal(issuedAt + TimeSpan.FromHours(2), notice.AcceptedAt);
    }

    [Fact]
    public async Task A_user_resetting_their_own_password_leaves_no_notice()
    {
        await ResetAndAcceptAsync(_root, _root);

        Assert.Empty(_invitations.Notices);
    }

    // Escenario: restablecimiento por el comando de recuperación
    [Fact]
    public async Task A_recovery_link_leaves_a_notice_without_issuer()
    {
        var link = await Issuer().IssueAsync(_root, InvitationPurpose.PasswordReset, createdBy: null, "https://nube.example", CancellationToken.None);
        await Accept().ExecuteAsync(TokenOf(link), "una contraseña nueva larga", null, CancellationToken.None);

        Assert.Null(Assert.Single(await ListNotices().ExecuteAsync(_root.Id.Value, CancellationToken.None)).IssuedBy);
    }

    [Fact]
    public async Task An_activation_leaves_no_notice()
    {
        var pending = Add("nuria", GlobalRole.User, active: false);
        var link = await Issuer().IssueAsync(pending, InvitationPurpose.Activation, _admin.Id, CancellationToken.None);
        Assert.True((await Accept().ExecuteAsync(TokenOf(link), "una contraseña nueva larga", null, CancellationToken.None)).Succeeded);

        Assert.Empty(_invitations.Notices);
    }

    // Escenario: el admin se desactiva
    [Fact]
    public async Task The_issuer_is_still_shown_after_being_deactivated()
    {
        await ResetAndAcceptAsync(_admin, _lucia);
        _admin.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.Equal("ana", Assert.Single(await ListNotices().ExecuteAsync(_lucia.Id.Value, CancellationToken.None)).IssuedBy?.UserName);
    }

    // Escenario: leído
    [Fact]
    public async Task Acknowledging_twice_succeeds_audits_once_and_keeps_the_activity()
    {
        await ResetAndAcceptAsync(_admin, _lucia);
        var id = Assert.Single(_invitations.Notices).Id;
        var session = Guid.CreateVersion7();

        var first = await Acknowledge().ExecuteAsync(_lucia.Id.Value, session, id.Value, "192.0.2.1", CancellationToken.None);
        var acknowledgedAt = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(1));
        var second = await Acknowledge().ExecuteAsync(_lucia.Id.Value, session, id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Null(first);
        Assert.Null(second);
        var audit = Audited(IdentityAuditActions.SecurityNoticeAcknowledged);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal(new SessionId(session), NoticeStore.Acknowledgements[id].Session);
        Assert.Equal(acknowledgedAt, NoticeStore.Acknowledgements[id].At);
        Assert.Empty(await ListNotices().ExecuteAsync(_lucia.Id.Value, CancellationToken.None));
        Assert.Single((await Activity().ExecuteAsync(_lucia.Id.Value, CancellationToken.None)).Resets);
    }

    // Escenario: aviso de otro usuario
    [Fact]
    public async Task Acknowledging_the_notice_of_another_user_is_notice_not_found()
    {
        await ResetAndAcceptAsync(_admin, _lucia);
        var id = Assert.Single(_invitations.Notices).Id;

        var error = await Acknowledge().ExecuteAsync(_otherAdmin.Id.Value, null, id.Value, null, CancellationToken.None);
        var unknown = await Acknowledge().ExecuteAsync(_lucia.Id.Value, null, Guid.CreateVersion7(), null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.NoticeNotFound, error);
        Assert.Equal(IdentityErrorCodes.NoticeNotFound, unknown);
        Assert.Empty(NoticeStore.Acknowledgements);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.SecurityNoticeAcknowledged);
    }

    [Fact]
    public async Task The_activity_has_the_password_change_and_the_resets_of_the_last_year_at_most_twenty()
    {
        await ResetAndAcceptAsync(_admin, _lucia);
        _clock.Advance(TimeSpan.FromDays(366));
        for (var i = 0; i < 21; i++)
        {
            await ResetAndAcceptAsync(_admin, _lucia);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        var changedAt = _clock.GetUtcNow() - TimeSpan.FromMinutes(1);

        var activity = await Activity().ExecuteAsync(_lucia.Id.Value, CancellationToken.None);

        Assert.Equal(20, activity.Resets.Count);
        Assert.Equal(changedAt, activity.PasswordChangedAt);
    }
}
