using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Contracts;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0023: the <c>InteractiveSession</c> rule (D2, authorization.md 15.1) and its audit.</summary>
public sealed class CheckInteractiveSessionTests
{
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));

    private static readonly Guid Owner = Guid.NewGuid();

    private static CurrentPrincipal User(SessionKind kind) =>
        new(PrincipalType.User, Owner, Owner, ContractsRole.User, null, Guid.NewGuid(), kind);

    private static CurrentPrincipal Device() =>
        new(PrincipalType.Device, Guid.NewGuid(), Owner, ContractsRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static CurrentPrincipal Token() =>
        new(PrincipalType.Token, Guid.NewGuid(), Owner, ContractsRole.User, null, null, null);

    private Task<string?> Check(CurrentPrincipal principal) =>
        new CheckInteractiveSession(_audit, _clock).ExecuteAsync(principal, "test.operation", "192.0.2.10", CancellationToken.None);

    [Fact]
    public async Task A_Pwa_session_passes_and_nothing_is_audited()
    {
        Assert.Null(await Check(User(SessionKind.Pwa)));
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_Device_session_is_refused_with_session_kind_not_allowed_and_audited_as_the_device()
    {
        var device = Device();

        Assert.Equal("session_kind_not_allowed", await Check(device));

        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(AuditPrincipal.Device(device.PrincipalId, Owner), record.Principal);
        Assert.Equal("session_kind_not_allowed", record.Details["reason"]);
        Assert.Equal("test.operation", record.Details["operation"]);
        Assert.Equal("192.0.2.10", record.SourceAddress);
    }

    [Fact]
    public async Task An_OAuthClient_session_is_refused_with_interactive_session_required_and_audited_as_the_user()
    {
        Assert.Equal("interactive_session_required", await Check(User(SessionKind.OAuthClient)));

        var record = Assert.Single(_audit.Records);
        Assert.Equal(AuditPrincipal.User(Owner), record.Principal);
        Assert.Equal("interactive_session_required", record.Details["reason"]);
    }

    [Fact]
    public async Task A_Token_is_refused_with_interactive_session_required_and_audited_as_the_token()
    {
        var token = Token();

        Assert.Equal("interactive_session_required", await Check(token));

        Assert.Equal(AuditPrincipal.Token(token.PrincipalId, Owner), Assert.Single(_audit.Records).Principal);
    }
}
