using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0032: registration rules, permissions and audit of third-party OAuth clients.</summary>
public sealed partial class OAuthClientManagementTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string NewClient = FakeIdentityProvider.NewClientId;

    private readonly FakeIdentityProvider _provider = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeClientGrants _grants = new();
    private readonly FakeGrantEvents _events = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UnixEpoch);

    private RegisterOAuthClient Register() => new(_provider, new CheckGlobalRole(_audit, _clock), _audit, _clock, new SecretGenerator());
    private UpdateOAuthClient Update() => new(_provider, new CheckGlobalRole(_audit, _clock), _audit, _clock);
    private DisableOAuthClient Disable() => new(_provider, new CheckGlobalRole(_audit, _clock), _audit, _clock, _grants, _events);
    private ListOAuthClients List() => new(_provider, new CheckGlobalRole(_audit, _clock));

    [Fact]
    public async Task A_caller_cancelling_once_the_client_is_registered_does_not_lose_its_audit()
    {
        using var gone = new CancellationTokenSource();
        _provider.AfterRegister = gone.Cancel;

        RegisterOAuthClientResult? result = null;

        Assert.Null(await Record.ExceptionAsync(async () => result = await Register().ExecuteAsync(Superadmin, "Claude Desktop", ["https://cliente.example.org/cb"], ["openid"], null, gone.Token)));


        Assert.Null(result!.ErrorCode);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.OAuthClientRegistered);
    }

    private static CurrentPrincipal Principal(ContractsRole role) =>
        new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), role, null, Guid.NewGuid(), SessionKind.Pwa);

    private static CurrentPrincipal Superadmin => Principal(ContractsRole.Superadmin);

    [Theory]
    [InlineData("https://cliente.example.org/cb")]
    [InlineData("http://127.0.0.1/callback")]
    [InlineData("http://127.0.0.1:8976/callback")]
    [InlineData("http://localhost/callback")]
    [InlineData("http://localhost:3000/callback")]
    public async Task Accepts_https_and_loopback_redirect_uris(string uri)
    {
        var result = await Register().ExecuteAsync(Superadmin, "Claude Desktop", [uri], ["openid", "dc.api"], null, Ct);

        Assert.Null(result.ErrorCode);
        Assert.Equal(NewClient, result.ClientId);
        var client = Assert.Single(_provider.Clients, c => c.Kind == OAuthClientKind.ThirdParty);
        Assert.Equal([uri], client.RedirectUris);
        Assert.True(client.RequireConsent);
    }

    [Theory]
    [InlineData("http://ejemplo.com/cb")]
    [InlineData("https://*.ejemplo.com/cb")]
    [InlineData("https://ejemplo.com/*")]
    [InlineData("https://ejemplo.com/cb#frag")]
    [InlineData("https://user@ejemplo.com/cb")]
    [InlineData("http://127.0.0.2/cb")]
    [InlineData("com.example.app:/cb")]
    [InlineData("/cb")]
    [InlineData("")]
    public async Task Rejects_any_other_redirect_uri(string uri)
    {
        var result = await Register().ExecuteAsync(Superadmin, "Claude Desktop", ["https://ok.example.org/cb", uri], ["openid"], null, Ct);

        Assert.Equal("invalid_redirect_uri", result.ErrorCode);
        Assert.Empty(_provider.Writes);
    }

    [Theory]
    [InlineData("openid profile offline_access dc.api", null)]
    [InlineData("dc.api", null)]
    [InlineData("dc.api dc.admin", "invalid_scope")]
    [InlineData("dc.mcp offline_access", null)]
    [InlineData("dc.api dc.mcp", "invalid_scope")]
    [InlineData("", "invalid_scope")]
    public async Task Allowed_scopes_are_a_subset_of_the_known_ones(string scopes, string? expected)
    {
        var result = await Register().ExecuteAsync(Superadmin, "Cliente", ["https://ok.example.org/cb"],
            scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries), null, Ct);

        Assert.Equal(expected, result.ErrorCode);
        Assert.Equal(expected is null ? 1 : 0, _provider.Writes.Count);
    }

    [Fact]
    public async Task Missing_lists_and_a_blank_name_are_rejected()
    {
        Assert.Equal("invalid_redirect_uri", (await Register().ExecuteAsync(Superadmin, "Cliente", null, ["openid"], null, Ct)).ErrorCode);
        Assert.Equal("invalid_scope", (await Register().ExecuteAsync(Superadmin, "Cliente", ["https://ok.example.org/cb"], null, null, Ct)).ErrorCode);
        Assert.Equal("invalid_display_name", (await Register().ExecuteAsync(Superadmin, "  ", ["https://ok.example.org/cb"], ["openid"], null, Ct)).ErrorCode);
        Assert.Empty(_provider.Writes);
    }

    [Theory]
    [InlineData(ContractsRole.Admin)]
    [InlineData(ContractsRole.User)]
    public async Task Only_the_superadmin_manages_clients_and_the_refusal_is_audited(ContractsRole role)
    {
        var actor = Principal(role);
        _provider.AddThirdParty();

        Assert.Equal("insufficient_role", (await Register().ExecuteAsync(actor, "Cliente", ["https://ok.example.org/cb"], ["openid"], null, Ct)).ErrorCode);
        Assert.Equal("insufficient_role", await Update().ExecuteAsync(actor, "third", "Otro", null, null, null, Ct));
        Assert.Equal("insufficient_role", await Disable().ExecuteAsync(actor, "third", null, Ct));
        Assert.Equal("insufficient_role", (await List().ExecuteAsync(actor, null, Ct)).ErrorCode);

        Assert.Empty(_provider.Writes);
        Assert.Equal(4, _audit.Records.Count);
        Assert.All(_audit.Records, r => Assert.Equal(("identity.access.denied", AuditOutcome.Denied), (r.Action, r.Outcome)));
    }

    [Fact]
    public async Task Registering_updating_and_disabling_are_audited()
    {
        await Register().ExecuteAsync(Superadmin, " Claude Desktop ", ["http://127.0.0.1/callback"], ["openid"], "10.0.0.1", Ct);
        Assert.Null(await Update().ExecuteAsync(Superadmin, NewClient, "Otro", null, ["openid", "dc.api"], null, Ct));
        Assert.Null(await Disable().ExecuteAsync(Superadmin, NewClient, null, Ct));

        Assert.Equal(["identity.oauth_client.registered", "identity.oauth_client.updated", "identity.oauth_client.disabled"],
            _audit.Records.Select(r => r.Action));
        Assert.All(_audit.Records, r => Assert.Equal((AuditOutcome.Succeeded, (Guid?)Guid.Parse(NewClient)), (r.Outcome, r.TargetId)));
        var client = Assert.Single(_provider.Clients, c => c.ClientId.Value == NewClient);
        Assert.Equal(("Otro", "http://127.0.0.1/callback"), (client.DisplayName, Assert.Single(client.RedirectUris)));
    }

    [Fact]
    public async Task An_update_is_validated_like_a_registration()
    {
        _provider.AddThirdParty();

        Assert.Equal("invalid_redirect_uri", await Update().ExecuteAsync(Superadmin, "third", null, ["http://ejemplo.com/cb"], null, null, Ct));
        Assert.Equal("invalid_redirect_uri", await Update().ExecuteAsync(Superadmin, "third", null, [], null, null, Ct));
        Assert.Equal("invalid_scope", await Update().ExecuteAsync(Superadmin, "third", null, null, ["dc.api", "dc.mcp"], null, Ct));
        Assert.Equal("invalid_display_name", await Update().ExecuteAsync(Superadmin, "third", " ", null, null, null, Ct));
        Assert.Empty(_provider.Writes);
    }

    [Theory]
    [InlineData("devicecloud-pwa")]
    [InlineData("devicecloud-agent")]
    public async Task First_party_clients_cannot_be_changed(string clientId)
    {
        Assert.Equal("client_is_first_party", await Update().ExecuteAsync(Superadmin, clientId, "Otro", null, null, null, Ct));
        Assert.Equal("client_is_first_party", await Disable().ExecuteAsync(Superadmin, clientId, null, Ct));
        Assert.Empty(_provider.Writes);
    }

    [Fact]
    public async Task An_unknown_client_is_client_not_found()
    {
        Assert.Equal("client_not_found", await Update().ExecuteAsync(Superadmin, "nope", "Otro", null, null, null, Ct));
        Assert.Equal("client_not_found", await Disable().ExecuteAsync(Superadmin, "nope", null, Ct));
    }

    private SessionId AddSession(ClientId client, params string[] scopes)
    {
        var id = new SessionId(Guid.NewGuid());
        _provider.Sessions.Add(new SessionInfo(id, SessionKind.OAuthClient, new UserId(Guid.NewGuid()), null, client,
            DateTimeOffset.UnixEpoch, null, SessionStatus.Active, null) { Scopes = scopes });
        return id;
    }

    private IEnumerable<string> AuditedActions => _audit.Records.Select(r => r.Action).Order();

    [Fact]
    public async Task Disabling_audits_each_revoked_Session_and_is_idempotent()
    {
        var client = _provider.AddThirdParty();
        var session = AddSession(client.ClientId);

        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, Ct));
        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, Ct));

        Assert.Equal(["identity.oauth_client.disabled", "identity.session.revoked"], AuditedActions);
        var revoked = Assert.Single(_audit.Records, r => r.Action == "identity.session.revoked");
        Assert.Equal(session.Value, revoked.TargetId);
    }

    [Fact]
    public async Task Disabling_revokes_every_grant_of_the_client_and_publishes_it()
    {
        var client = _provider.AddThirdParty();
        var ana = _grants.Seed(DeviceCloud.Identity.Domain.UserId.New(), client.ClientId, _clock.GetUtcNow());
        var luis = _grants.Seed(DeviceCloud.Identity.Domain.UserId.New(), client.ClientId, _clock.GetUtcNow());

        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, Ct));

        Assert.True(ana.IsRevoked && luis.IsRevoked);
        var revoked = _audit.Records.Where(r => r.Action == "identity.client_grant.revoked").ToArray();
        Assert.Equal(["client_disabled", "client_disabled"], revoked.Select(r => r.Details["reason"]));
        Assert.Equal(2, _events.Published.OfType<ClientGrantRevoked>().Count());
        Assert.Single(_events.Published.OfType<OAuthClientDisabled>());
    }

    [Fact]
    public async Task A_retry_completes_an_interrupted_disabling_and_audits_it()
    {
        var client = _provider.AddThirdParty();
        _provider.Clients[^1] = client with { DisabledAt = DateTimeOffset.UnixEpoch };
        var session = AddSession(client.ClientId);

        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, Ct));

        Assert.Equal(SessionStatus.Revoked, _provider.Sessions.Single().Status);
        Assert.Equal(["identity.oauth_client.disabled", "identity.session.revoked"], AuditedActions);
        Assert.Equal(session.Value, _audit.Records.Single(r => r.Action == "identity.session.revoked").TargetId);
    }

    [Fact]
    public async Task A_retry_after_the_disabling_was_audited_only_records_the_Sessions_left()
    {
        var client = _provider.AddThirdParty();
        _provider.Clients[^1] = client with { DisabledAt = DateTimeOffset.UnixEpoch, DisableAudited = true };
        AddSession(client.ClientId);

        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, Ct));

        Assert.Equal(["identity.session.revoked"], AuditedActions);
    }

    [Fact]
    public async Task Cancelling_once_the_client_is_marked_does_not_stop_the_revocation_nor_the_audit()
    {
        var client = _provider.AddThirdParty();
        AddSession(client.ClientId);
        using var caller = new CancellationTokenSource();
        _provider.WhileDisabling = caller.Cancel;

        Assert.Null(await Disable().ExecuteAsync(Superadmin, "third", null, caller.Token));

        Assert.Equal(["identity.oauth_client.disabled", "identity.session.revoked"], AuditedActions);
        Assert.True(_provider.Clients[^1].DisableAudited);
    }

    [Fact]
    public async Task Removing_a_scope_revokes_the_Sessions_that_hold_it()
    {
        var client = _provider.AddThirdParty();
        var holding = AddSession(client.ClientId, "openid", "dc.api");
        AddSession(client.ClientId, "openid");

        Assert.Null(await Update().ExecuteAsync(Superadmin, "third", null, null, ["openid"], null, Ct));
        Assert.Null(await Update().ExecuteAsync(Superadmin, "third", null, null, ["openid"], null, Ct));

        Assert.Equal([SessionStatus.Revoked, SessionStatus.Active], _provider.Sessions.Select(s => s.Status));
        var revoked = Assert.Single(_audit.Records, r => r.Action == "identity.session.revoked");
        Assert.Equal(holding.Value, revoked.TargetId);
    }

    [Fact]
    public async Task Changing_the_redirect_uris_revokes_nothing()
    {
        var client = _provider.AddThirdParty();
        AddSession(client.ClientId, "openid", "dc.api");

        Assert.Null(await Update().ExecuteAsync(Superadmin, "third", null, ["https://otro.example.org/cb"], null, null, Ct));

        Assert.Equal(SessionStatus.Active, _provider.Sessions.Single().Status);
    }

    [Fact]
    public async Task An_update_that_loses_a_race_is_a_concurrency_conflict()
    {
        _provider.AddThirdParty();
        _provider.ConcurrentWrite = true;

        var error = await Update().ExecuteAsync(Superadmin, "third", "Otro", null, null, null, Ct);

        Assert.Equal("concurrent_update", error);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Lists_every_client_with_its_kind_and_no_creation_date_for_the_first_party_ones()
    {
        _provider.AddThirdParty();

        var result = await List().ExecuteAsync(Superadmin, null, Ct);

        Assert.Equal(["first_party_pwa", "first_party_agent", "third_party"], result.Clients.Select(c => c.Kind));
        Assert.Equal([false, false, true], result.Clients.Select(c => c.CreatedAt is not null));
    }

    [Fact]
    public async Task Retrying_to_disable_a_client_completes_a_revocation_that_was_not_audited()
    {
        var client = _provider.AddThirdParty();
        var grant = _grants.Seed(new UserId(Guid.NewGuid()), client.ClientId, DateTimeOffset.UtcNow);
        await _grants.RevokeAsync(grant.Id, grant.UserId, DateTimeOffset.UtcNow, CancellationToken.None);

        for (var i = 0; i < 2; i++)
            await Disable().ExecuteAsync(Principal(ContractsRole.Superadmin), client.ClientId.Value, null, CancellationToken.None);

        Assert.Single(_audit.Records, r => r.Action == "identity.client_grant.revoked");
        Assert.NotNull(grant.RevocationAuditedAt);
        Assert.Single(_events.Published.OfType<DeviceCloud.Identity.Contracts.ClientGrantRevoked>());
    }
}
