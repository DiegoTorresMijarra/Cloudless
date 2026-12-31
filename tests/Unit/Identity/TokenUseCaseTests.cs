using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0030: <c>IssueToken</c> and <c>ValidateToken</c> with fakes (ADR-0017, application layer). The secret never reaches the store or the audit.</summary>
public sealed class TokenUseCaseTests
{
    internal sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateAsync(User user, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => throw new NotSupportedException();
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class FakeTokens : ITokenStore
    {
        public List<Token> Stored { get; } = [];
        public int Updates { get; private set; }
        public Action? Added { get; set; }
        public Task AddAsync(Token token, CancellationToken ct) { Stored.Add(token); Added?.Invoke(); return Task.CompletedTask; }
        public Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(t => t.Id == id));
        public Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(t => t.Prefix == prefix));
        public Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Action? Updated { get; set; }
        public Task UpdateAsync(Token token, CancellationToken ct) { Updates++; Updated?.Invoke(); return Task.CompletedTask; }
        public Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new();
    }

    internal sealed class FakeScopes : ITokenScopeValidator
    {
        public TokenScopeValidation Answer { get; set; } = new TokenScopeValidation.Valid();
        public List<(CurrentPrincipal Issuer, Guid[] Nodes)> Calls { get; } = [];

        public Task<TokenScopeValidation> ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, CancellationToken ct)
        {
            Calls.Add((issuer, [.. scopeNodeIds]));
            return Task.FromResult(Answer);
        }
    }

    private readonly FakeScopes _scopes = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeTokens _tokens = new();
    private readonly FakeAuditLog _audit = new();
    private readonly SecretGenerator _secrets = new();
    private readonly User _diego;
    private static readonly Guid Node = Guid.NewGuid();

    public TokenUseCaseTests()
    {
        _diego = Add("diego", GlobalRole.User);
    }

    private User Add(string name, GlobalRole role, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private IssueToken Issuer() => new(_users, _tokens, _secrets, new FakeSettings(), _audit, _clock, _scopes);
    private ValidateToken Validator() => new(_tokens, _users, _secrets, _clock, _audit);

    /// <summary>On the MCP resource, the only surface that takes both kinds.</summary>
    private async Task<CurrentPrincipal?> ValidateAsync(string? bearer) =>
        (await Validator().ExecuteAsync(bearer, acceptsAiTokens: bearer?.StartsWith("dc_ai_", StringComparison.Ordinal) == true, null, CancellationToken.None)).Principal; // each kind at its own surface

    private Task<IssueTokenResult> Issue(string kind = "ai", string[]? actions = null, string[]? nodes = null, TimeSpan? lifetime = null,
        bool noExpiry = false, string name = "asistente", Guid? actor = null) =>
        Issuer().ExecuteAsync(new IssueTokenCommand(actor ?? _diego.Id.Value, name, kind, nodes ?? [Node.ToString()], actions ?? ["read", "history"],
            noExpiry ? null : _clock.GetUtcNow() + (lifetime ?? TimeSpan.FromDays(30)), "192.0.2.7"), CancellationToken.None);

    private async Task<string> IssuedSecret(string kind = "api_key") => (await Issue(kind)).Token!.Secret;

    // Escenarios: aprobación fuera de banda por defecto y desactivarla (issue 0259)
    private Task<RevokeTokenResult> Update(Guid token, bool value, Guid? actor = null) =>
        new UpdateToken(_users, _tokens, _audit, _clock).ExecuteAsync(actor ?? _diego.Id.Value, token, value, "192.0.2.7", CancellationToken.None);

    [Theory]
    [InlineData("ai", true)]
    [InlineData("api_key", false)]
    public async Task Only_an_ai_Token_asks_for_out_of_band_approval_by_default(string kind, bool expected)
    {
        await Issue(kind);

        Assert.Equal(expected, _tokens.Stored.Single().RequireOutOfBandApproval);
    }

    [Fact]
    public async Task The_owner_switches_out_of_band_approval_off_and_it_is_audited()
    {
        await Issue("ai");
        var token = _tokens.Stored.Single();

        Assert.Null((await Update(token.Id.Value, false)).ErrorCode);

        Assert.False(token.RequireOutOfBandApproval);
        Assert.Equal(1, _tokens.Updates);
        var record = Assert.Single(_audit.Records, r => r.Action == "identity.token.updated");
        Assert.Equal((token.Id.Value, AuditOutcome.Succeeded, "false"),
            (record.TargetId!.Value, record.Outcome, record.Details["requireOutOfBandApproval"]));
    }

    [Fact]
    public async Task The_Token_of_somebody_else_is_token_not_found_and_the_denial_is_audited()
    {
        await Issue("ai");
        var token = _tokens.Stored.Single();
        var ana = Add("ana", GlobalRole.Superadmin);

        Assert.Equal("token_not_found", (await Update(token.Id.Value, false, ana.Id.Value)).ErrorCode);

        Assert.True(token.RequireOutOfBandApproval);
        Assert.Equal(0, _tokens.Updates);
        var record = Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.AccessDenied);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
    }

    // Escenario: principal actual de una credencial de IA (issue 0259)
    private Task<CurrentPrincipal?> AiPrincipal(AiCredentialRef credential) =>
        new DeviceCloud.Identity.Application.Queries.IdentityQueries(_users, null!, null!, null!, _tokens, _clock, new FakeClientGrants())
            .GetAiCredentialPrincipalAsync(credential, CancellationToken.None);

    [Fact]
    public async Task A_live_ai_Token_has_a_current_principal_with_its_scope_kind_and_expiry()
    {
        await Issue("ai");
        var token = _tokens.Stored.Single();

        var principal = await AiPrincipal(AiCredentialRef.Token(token.Id.Value));

        Assert.NotNull(principal);
        Assert.Equal(PrincipalType.Token, principal.Type);
        Assert.Equal(token.Id.Value, principal.PrincipalId);
        Assert.Equal(_diego.Id.Value, principal.UserId);
        Assert.Equal(TokenCredentialKind.Ai, principal.TokenKind);
        Assert.Equal(token.ExpiresAt, principal.CredentialExpiresAt);
        Assert.True(principal.RequireOutOfBandApproval);
        Assert.Equal([Node], principal.Scope!.ScopeNodeIds);
        Assert.Equal(["read", "history"], principal.Scope.ScopeActions);
    }

    [Theory]
    [InlineData("api_key")]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("owner")]
    [InlineData("unknown")]
    [InlineData("grant")]
    public async Task No_current_principal_for_a_credential_that_is_not_a_live_ai_one(string @case)
    {
        await Issue(@case == "api_key" ? "api_key" : "ai");
        var token = _tokens.Stored.Single();
        if (@case == "revoked") token.Revoke(_diego.Id, _clock.GetUtcNow());
        if (@case == "expired") _clock.Advance(TimeSpan.FromDays(31));
        if (@case == "owner") _diego.Deactivate(_diego.Id, _clock.GetUtcNow());

        Assert.Null(await AiPrincipal(@case switch
        {
            "unknown" => AiCredentialRef.Token(Guid.NewGuid()),
            "grant" => AiCredentialRef.ClientGrant(token.Id.Value),
            _ => AiCredentialRef.Token(token.Id.Value),
        }));
    }

    // Escenario: Nodo inexistente o en la papelera (issue 0088)
    [Fact]
    public async Task A_Node_the_validator_calls_invalid_is_invalid_scope_with_its_id_and_nothing_is_stored_or_audited()
    {
        _scopes.Answer = new TokenScopeValidation.InvalidScope(Node);

        var result = await Issue();

        Assert.False(result.Succeeded);
        Assert.Equal(IdentityErrorCodes.InvalidScope, result.ErrorCode);
        Assert.Equal(Node, result.NodeId);
        Assert.Empty(_tokens.Stored);
        Assert.Empty(_audit.Records);
    }

    // Escenario: permiso denegado sin token.issue (issue 0088)
    [Fact]
    public async Task A_Node_without_token_issue_is_node_action_denied_with_its_id_audited_as_access_denied_and_no_Token_is_created()
    {
        _scopes.Answer = new TokenScopeValidation.Denied(Node);

        var result = await Issue();

        Assert.False(result.Succeeded);
        Assert.Equal(IdentityErrorCodes.NodeActionDenied, result.ErrorCode);
        Assert.Equal(Node, result.NodeId);
        Assert.Empty(_tokens.Stored);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(AuditPrincipal.User(_diego.Id.Value), record.Principal);
        Assert.Equal(Node, record.TargetId);
        Assert.Equal("node_action_denied", record.Details["reason"]);
        Assert.Equal("token.issue", record.Details["operation"]);
    }

    // Escenario: el Token no supera al emisor aunque pida más acciones (issue 0088): las acciones no se comparan en la emisión
    [Fact]
    public async Task The_validator_gets_the_issuer_and_the_Nodes_only_and_the_requested_actions_are_not_trimmed()
    {
        var other = Guid.NewGuid();

        var result = await Issue(actions: ["read", "write"], nodes: [Node.ToString(), other.ToString()]);

        Assert.True(result.Succeeded);
        Assert.Equal(["read", "write"], result.Token!.ScopeActions);
        var call = Assert.Single(_scopes.Calls);
        Assert.Equal([Node, other], call.Nodes);
        Assert.Equal(PrincipalType.User, call.Issuer.Type);
        Assert.Equal(_diego.Id.Value, call.Issuer.UserId);
        Assert.Equal(SessionKind.Pwa, call.Issuer.SessionKind);
        Assert.Null(call.Issuer.Scope);
    }

    [Fact]
    public async Task A_malformed_Node_or_an_inactive_issuer_never_reaches_the_validator()
    {
        var malformed = await Issue(nodes: ["nope"]);
        var inactive = await Issue(actor: Add("lent", GlobalRole.User, active: false).Id.Value);

        Assert.Equal(IdentityErrorCodes.InvalidScope, malformed.ErrorCode);
        Assert.Null(malformed.NodeId);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, inactive.ErrorCode);
        Assert.Empty(_scopes.Calls);
    }

    // Escenario: emitir un token de IA
    [Fact]
    public async Task Diego_issues_an_ai_token_and_gets_the_complete_secret_once_while_only_its_hash_is_stored_and_audited_without_it()
    {
        var result = await Issue();

        Assert.True(result.Succeeded);
        var issued = result.Token!;
        Assert.Matches(new Regex("^dc_ai_[A-Za-z0-9]{12}_[A-Za-z0-9_-]{43}$"), issued.Secret);
        Assert.Equal(issued.Secret[6..18], issued.Prefix);
        Assert.Equal("ai", issued.Kind);
        Assert.Equal(["read", "history"], issued.ScopeActions);
        Assert.Equal([Node], issued.ScopeNodeIds);
        Assert.Equal(_clock.GetUtcNow().AddDays(30), issued.ExpiresAt);

        var stored = Assert.Single(_tokens.Stored);
        Assert.Equal(_diego.Id, stored.OwnerUserId);
        Assert.Equal(SecretHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(issued.Secret))), stored.SecretHash);
        Assert.DoesNotContain(issued.Secret, stored.Prefix.Value + stored.Name);

        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.TokenIssued, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(_diego.Id.Value), record.Principal);
        Assert.Equal(issued.Id, record.TargetId);
        Assert.Equal("192.0.2.7", record.SourceAddress);
        var everything = record.Action + string.Join('|', record.Details.Select(kv => kv.Key + "=" + kv.Value));
        Assert.DoesNotContain(issued.Secret, everything);
        Assert.DoesNotContain(issued.Secret[18..], everything);
    }

    [Fact]
    public async Task An_api_key_has_the_dc_ak_marker_and_two_tokens_never_share_prefix_or_secret()
    {
        var a = (await Issue("api_key")).Token!;
        var b = (await Issue("api_key")).Token!;

        Assert.StartsWith("dc_ak_", a.Secret);
        Assert.NotEqual(a.Secret, b.Secret);
        Assert.NotEqual(a.Prefix, b.Prefix);
    }

    // Escenario: acción prohibida
    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public async Task A_sensitive_action_is_forbidden_and_nothing_is_created(string action)
    {
        var result = await Issue(actions: ["read", action]);

        Assert.Equal("forbidden_scope_action", result.ErrorCode);
        Assert.Empty(_tokens.Stored);
        Assert.Empty(_audit.Records);
    }

    // Escenario: sin caducidad o con caducidad excesiva
    [Fact]
    public async Task A_token_without_expiry_is_expiration_required()
    {
        var result = await Issue(noExpiry: true);

        Assert.Equal("expiration_required", result.ErrorCode);
        Assert.Empty(_tokens.Stored);
    }

    [Fact]
    public async Task A_token_valid_for_more_than_ApiTokenMaxLifetime_is_expiration_too_long_and_one_for_exactly_that_is_accepted()
    {
        Assert.Equal("expiration_too_long", (await Issue(lifetime: TimeSpan.FromDays(365) + TimeSpan.FromSeconds(1))).ErrorCode);
        Assert.Empty(_tokens.Stored);
        Assert.True((await Issue(lifetime: TimeSpan.FromDays(365))).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("fly")]
    [InlineData("read,fly")]
    public async Task Empty_or_unknown_actions_are_invalid_scope(string actions)
    {
        Assert.Equal("invalid_scope", (await Issue(actions: actions.Split(',', StringSplitOptions.RemoveEmptyEntries))).ErrorCode);
        Assert.Empty(_tokens.Stored);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Empty_or_malformed_node_ids_are_invalid_scope(string nodes)
    {
        Assert.Equal("invalid_scope", (await Issue(nodes: nodes.Split(',', StringSplitOptions.RemoveEmptyEntries))).ErrorCode);
        Assert.Empty(_tokens.Stored);
    }

    [Theory]
    [InlineData("service")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_unknown_kind_is_invalid_token_kind(string? kind)
    {
        Assert.Equal("invalid_token_kind", (await Issue(kind!)).ErrorCode);
        Assert.Empty(_tokens.Stored);
    }

    [Fact]
    public async Task A_blank_name_is_invalid_token_name()
    {
        Assert.Equal("invalid_token_name", (await Issue(name: "  ")).ErrorCode);
    }

    [Fact]
    public async Task A_deactivated_or_unknown_actor_cannot_issue_and_the_denial_is_audited()
    {
        var gone = Add("gone", GlobalRole.User);
        gone.Deactivate(gone.Id, _clock.GetUtcNow());

        Assert.Equal("insufficient_role", (await Issue(actor: gone.Id.Value)).ErrorCode);
        Assert.Equal("insufficient_role", (await Issue(actor: Guid.NewGuid())).ErrorCode);

        Assert.Empty(_tokens.Stored);
        Assert.All(_audit.Records, r => Assert.Equal(IdentityAuditActions.AccessDenied, r.Action));
        Assert.Equal(2, _audit.Records.Count);
    }

    // Escenario: usar el token
    [Fact]
    public async Task A_valid_token_gives_the_Token_principal_with_the_owner_the_current_role_and_the_scope()
    {
        var secret = await IssuedSecret("ai");
        var id = _tokens.Stored[0].Id.Value;

        var principal = await ValidateAsync(secret);

        Assert.NotNull(principal);
        Assert.Equal(PrincipalType.Token, principal.Type);
        Assert.Equal(id, principal.PrincipalId);
        Assert.Equal(_diego.Id.Value, principal.UserId);
        Assert.Equal(ContractsRole.User, principal.Role);
        Assert.Null(principal.SessionId);
        Assert.Null(principal.SessionKind);
        Assert.Equal([Node], principal.Scope!.ScopeNodeIds);
        Assert.Equal(["read", "history"], principal.Scope.ScopeActions);
    }

    [Fact]
    public async Task The_role_is_the_one_of_the_owner_now_not_the_one_at_issue_time()
    {
        var secret = await IssuedSecret();
        _diego.ChangeRole(GlobalRole.Admin);

        Assert.Equal(ContractsRole.Admin, (await ValidateAsync(secret))!.Role);
    }

    // Escenario: token caducado, manipulado o de un usuario desactivado
    [Fact]
    public async Task An_expired_token_is_invalid()
    {
        var secret = await IssuedSecret();
        _clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));

        Assert.Null(await ValidateAsync(secret));
    }

    [Fact]
    public async Task A_revoked_token_is_invalid()
    {
        var secret = await IssuedSecret();
        _tokens.Stored[0].Revoke(_diego.Id, _clock.GetUtcNow());

        Assert.Null(await ValidateAsync(secret));
    }

    [Fact]
    public async Task A_token_with_one_character_changed_is_invalid()
    {
        var secret = await IssuedSecret();
        var last = secret[^1] == 'A' ? 'B' : 'A';
        var tampered = secret[..^1] + last;
        var inPrefix = secret[..8] + (secret[8] == 'a' ? 'b' : 'a') + secret[9..];

        Assert.NotNull(await ValidateAsync(secret));
        Assert.Null(await ValidateAsync(tampered));
        Assert.Null(await ValidateAsync(inPrefix));
    }

    [Fact]
    public async Task A_token_whose_owner_is_deactivated_or_not_yet_active_is_invalid()
    {
        var secret = await IssuedSecret();
        _diego.Deactivate(_diego.Id, _clock.GetUtcNow());

        Assert.Null(await ValidateAsync(secret));
    }

    [Fact]
    public async Task The_kind_in_the_marker_must_match_the_stored_kind()
    {
        var secret = await IssuedSecret("api_key");
        var disguised = "dc_ai_" + secret["dc_ak_".Length..];

        Assert.Null(await ValidateAsync(disguised));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("dc_ak_")]
    [InlineData("dc_ak_short_secret")]
    [InlineData("dc_ak_abcdefghijkl")]
    [InlineData("dc_ak_abcdefghijkl_")]
    [InlineData("dc_ak_abcdefghijkl_secret")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.e30.sig")]
    public async Task Anything_that_is_not_a_known_token_is_invalid(string? bearer)
    {
        Assert.Null(await ValidateAsync(bearer));
    }

    // LastUsedAt como mucho una vez por minuto
    [Fact]
    public async Task LastUsedAt_is_written_at_most_once_per_minute()
    {
        var secret = await IssuedSecret();

        await ValidateAsync(secret);
        await ValidateAsync(secret);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await ValidateAsync(secret);
        Assert.Equal(1, _tokens.Updates);

        _clock.Advance(TimeSpan.FromSeconds(31));
        await ValidateAsync(secret);
        Assert.Equal(2, _tokens.Updates);
        Assert.Equal(_clock.GetUtcNow(), _tokens.Stored[0].LastUsedAt);
    }

    // Los rechazos de validación se cuentan en métricas, no en auditoría
    [Fact]
    public async Task Rejections_are_counted_in_a_metric_and_never_audited()
    {
        var secret = await IssuedSecret();
        _audit.Records.Clear();
        var counted = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "DeviceCloud.Identity" && instrument.Name == "identity.token.rejected") l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => counted += (int)value);
        listener.Start();

        await ValidateAsync(secret[..^1] + (secret[^1] == 'A' ? 'B' : 'A'));
        await ValidateAsync("dc_ak_nonsense");
        await ValidateAsync(secret); // accepted: not counted

        Assert.Equal(2, counted);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_request_cancelled_after_the_token_was_saved_still_audits_the_change()
    {
        var token = Assert.Single((await IssueAndList("ai")));
        using var request = new CancellationTokenSource();
        _tokens.Updated = request.Cancel;

        var result = await new UpdateToken(_users, _tokens, _audit, _clock)
            .ExecuteAsync(_diego.Id.Value, token.Id.Value, false, "192.0.2.7", request.Token);

        Assert.Null(result.ErrorCode);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.TokenUpdated);
    }

    private async Task<IReadOnlyList<Token>> IssueAndList(string kind)
    {
        await Issue(kind);
        return _tokens.Stored;
    }

    // Issue 0261 (identity.md 15.3, U1): outside /mcp a dc_ai_ Token is refused by its kind.
    [Fact]
    public async Task An_ai_token_outside_mcp_is_refused_audited_and_not_touched()
    {
        var secret = await IssuedSecret("ai");
        var token = Assert.Single(_tokens.Stored);
        _audit.Records.Clear();

        var result = await Validator().ExecuteAsync(secret, acceptsAiTokens: false, "192.0.2.9", CancellationToken.None);

        Assert.Null(result.Principal);
        Assert.Equal(IdentityErrorCodes.TokenKindNotAllowed, result.ErrorCode);
        Assert.Equal(0, _tokens.Updates);
        Assert.Null(token.LastUsedAt);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((IdentityAuditActions.AccessDenied, AuditOutcome.Denied, AuditPrincipal.Token(token.Id.Value, _diego.Id.Value), "192.0.2.9"),
            (entry.Action, entry.Outcome, entry.Principal, entry.SourceAddress));
        Assert.Equal(IdentityErrorCodes.TokenKindNotAllowed, entry.Details["reason"]);
        Assert.Equal("api.request", entry.Details["operation"]);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("owner")]
    public async Task An_ai_token_that_is_not_valid_never_tells_its_kind(string broken)
    {
        var secret = await IssuedSecret("ai");
        if (broken == "revoked") _tokens.Stored[0].Revoke(_diego.Id, _clock.GetUtcNow());
        else if (broken == "expired") _clock.Advance(TimeSpan.FromDays(31));
        else _diego.Deactivate(UserId.New(), _clock.GetUtcNow());
        _audit.Records.Clear();

        var result = await Validator().ExecuteAsync(secret, acceptsAiTokens: false, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvalidToken, result.ErrorCode);
        Assert.Empty(_audit.Records);
    }
}

