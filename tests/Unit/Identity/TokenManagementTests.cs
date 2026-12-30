using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0031: <c>ListTokens</c> and <c>RevokeToken</c> with fakes (ADR-0017, application layer): permissions per role, event and audit.</summary>
public sealed class TokenManagementTests
{
    private sealed class FakeUsers : IUserRepository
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

    private sealed class FakeTokens : ITokenStore
    {
        public List<Token> Stored { get; } = [];
        public bool FailUpdate { get; set; }
        public Task AddAsync(Token token, CancellationToken ct) { Stored.Add(token); return Task.CompletedTask; }
        public Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(t => t.Id == id));
        public Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct) => Task.FromResult(Stored.FirstOrDefault(t => t.Prefix == prefix));

        public Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<Token>>(
            [.. Stored.Where(t => (query.Owner is null || t.OwnerUserId == query.Owner) && (query.IncludeRevoked || !t.IsRevoked)).OrderByDescending(t => t.CreatedAt)]);

        public Action? AfterUpdate { get; set; }

        public Task UpdateAsync(Token token, CancellationToken ct)
        {
            if (FailUpdate) throw new IdentityConcurrencyException("conflict");
            AfterUpdate?.Invoke();
            return Task.CompletedTask;
        }

        public Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeEvents : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Published.Add(@event); return Task.CompletedTask; }
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeTokens _tokens = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAuditLog _audit = new();
    private int _sequence;

    private User Add(string name, GlobalRole role, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private Token AddToken(User owner, bool revoked = false)
    {
        _sequence++;
        var prefix = TokenPrefix.Create($"pre{_sequence:D9}");
        var token = Token.Issue(TokenId.New(), owner.Id, TokenKind.ApiKey, "clave " + _sequence, prefix, SecretHash.FromBytes(new byte[32]),
            DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]), _clock.GetUtcNow().AddMinutes(_sequence), _clock.GetUtcNow().AddDays(30).AddMinutes(_sequence), TimeSpan.FromDays(90));
        if (revoked) token.Revoke(owner.Id, _clock.GetUtcNow());
        _tokens.Stored.Add(token);
        return token;
    }

    private ListTokens Lister() => new(_users, _tokens, _audit, _clock, _scope);
    private RevokeToken Revoker() => new(_users, _tokens, _events, _audit, _clock, _scope);

    private Task<ListTokensResult> List(User actor, Guid? owner = null, bool includeRevoked = false) =>
        Lister().ExecuteAsync(actor.Id.Value, owner, includeRevoked, "192.0.2.7", CancellationToken.None);

    private Task<RevokeTokenResult> Revoke(User actor, Token token) =>
        Revoker().ExecuteAsync(actor.Id.Value, token.Id.Value, "192.0.2.7", CancellationToken.None);

    [Fact]
    public async Task A_caller_cancelling_once_the_revocation_is_saved_does_not_lose_its_audit_or_event()
    {
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);
        using var gone = new CancellationTokenSource();
        _tokens.AfterUpdate = gone.Cancel;

        RevokeTokenResult? result = null;

        Assert.Null(await Record.ExceptionAsync(async () => result = await Revoker().ExecuteAsync(diego.Id.Value, token.Id.Value, null, gone.Token)));


        Assert.Null(result!.ErrorCode);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.TokenRevoked);
        Assert.Single(_events.Published);
    }

    // Issue 0080: Tokens de un usuario no asignado
    [Fact]
    public async Task An_admin_listing_or_revoking_the_Tokens_of_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);
        _scope.Restrict();

        var list = await List(admin, diego.Id.Value);
        var revoke = await Revoke(admin, token);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, list.ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, revoke.ErrorCode);
        Assert.False(token.IsRevoked);
        Assert.Empty(_events.Published);
        Assert.Equal(2, _audit.Records.Count(r => r.Action == IdentityAuditActions.AccessDenied));
    }

    // Escenario: listar los propios Tokens
    [Fact]
    public async Task Diego_lists_his_usable_token_and_with_includeRevoked_both_and_never_the_secret_or_the_hash()
    {
        var diego = Add("diego", GlobalRole.User);
        var lucia = Add("lucia", GlobalRole.User);
        var dead = AddToken(diego, revoked: true);
        var live = AddToken(diego);
        AddToken(lucia);

        var own = await List(diego);
        var summary = Assert.Single(own.Tokens!);
        Assert.Equal(live.Id.Value, summary.Id);
        Assert.Equal(live.Prefix.Value, summary.Prefix);
        Assert.Equal(live.Name, summary.Name);
        Assert.Equal("api_key", summary.Kind);
        Assert.Equal(["read"], summary.ScopeActions);
        Assert.Null(summary.RevokedAt);

        var both = await List(diego, diego.Id.Value, includeRevoked: true);
        Assert.Equal([live.Id.Value, dead.Id.Value], both.Tokens!.Select(t => t.Id));
        Assert.NotNull(both.Tokens![1].RevokedAt);
        Assert.DoesNotContain(typeof(TokenSummary).GetProperties(), p => p.Name.Contains("Secret") || p.Name.Contains("Hash"));
    }

    // Escenario: un admin consulta los Tokens de un user
    [Fact]
    public async Task An_admin_lists_the_tokens_of_a_user_and_a_superadmin_those_of_anyone()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var root = Add("root", GlobalRole.Superadmin);
        var lucia = Add("lucia", GlobalRole.User);
        var otherAdmin = Add("beto", GlobalRole.Admin);
        var luciaToken = AddToken(lucia);
        AddToken(otherAdmin);

        Assert.Equal(luciaToken.Id.Value, Assert.Single((await List(admin, lucia.Id.Value)).Tokens!).Id);
        Assert.Single((await List(root, otherAdmin.Id.Value)).Tokens!);
        Assert.Empty(_audit.Records);
    }

    // Escenario: un user consulta Tokens ajenos
    [Fact]
    public async Task A_user_listing_the_tokens_of_someone_else_is_user_not_manageable_and_audited()
    {
        var lucia = Add("lucia", GlobalRole.User);
        var diego = Add("diego", GlobalRole.User);
        AddToken(diego);

        var result = await List(lucia, diego.Id.Value);

        Assert.Equal("user_not_manageable", result.ErrorCode);
        Assert.Null(result.Tokens);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(AuditPrincipal.User(lucia.Id.Value), record.Principal);
    }

    [Fact]
    public async Task A_user_asking_for_an_unknown_owner_gets_the_same_answer_as_for_someone_else_while_an_admin_gets_user_not_found()
    {
        var lucia = Add("lucia", GlobalRole.User);
        var admin = Add("ana", GlobalRole.Admin);

        Assert.Equal("user_not_manageable", (await List(lucia, Guid.NewGuid())).ErrorCode);
        Assert.Equal("user_not_found", (await List(admin, Guid.NewGuid())).ErrorCode);
    }

    [Fact]
    public async Task An_admin_cannot_list_the_tokens_of_another_admin_or_a_superadmin()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var other = Add("beto", GlobalRole.Admin);
        var root = Add("root", GlobalRole.Superadmin);

        Assert.Equal("user_not_manageable", (await List(admin, other.Id.Value)).ErrorCode);
        Assert.Equal("user_not_manageable", (await List(admin, root.Id.Value)).ErrorCode);
        Assert.Equal(2, _audit.Records.Count);
    }

    [Fact]
    public async Task An_admin_lists_their_own_tokens_and_an_inactive_actor_is_denied()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var gone = Add("gone", GlobalRole.User, active: false);
        AddToken(admin);

        Assert.Single((await List(admin, admin.Id.Value)).Tokens!);
        Assert.Equal("insufficient_role", (await List(gone)).ErrorCode);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    // Escenario: revocar un Token propio
    [Fact]
    public async Task Diego_revokes_his_token_and_it_is_audited_and_published_without_any_secret()
    {
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);

        var result = await Revoke(diego, token);

        Assert.True(result.Succeeded);
        Assert.True(token.IsRevoked);
        Assert.Equal(_clock.GetUtcNow(), token.RevokedAt);
        Assert.Equal(diego.Id, token.RevokedByUserId);
        Assert.Equal(new TokenRevoked(token.Id.Value, diego.Id.Value), Assert.Single(_events.Published));
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.TokenRevoked, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(diego.Id.Value), record.Principal);
        Assert.Equal(token.Id.Value, record.TargetId);
        Assert.Equal("192.0.2.7", record.SourceAddress);
        Assert.Equal(token.Prefix.Value, record.Details["prefix"]);
    }

    [Fact]
    public async Task An_admin_revokes_the_token_of_a_user_and_a_superadmin_that_of_anyone_with_the_actor_as_principal()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var root = Add("root", GlobalRole.Superadmin);
        var lucia = Add("lucia", GlobalRole.User);
        var other = Add("beto", GlobalRole.Admin);
        var luciaToken = AddToken(lucia);
        var otherToken = AddToken(other);

        Assert.True((await Revoke(admin, luciaToken)).Succeeded);
        Assert.True((await Revoke(root, otherToken)).Succeeded);

        Assert.Equal(admin.Id, luciaToken.RevokedByUserId);
        Assert.Equal(root.Id, otherToken.RevokedByUserId);
        Assert.Equal(lucia.Id.Value, ((TokenRevoked)_events.Published[0]).OwnerUserId);
        Assert.Equal(AuditPrincipal.User(admin.Id.Value), _audit.Records[0].Principal);
    }

    // Escenario: revocar un Token ajeno sin permiso
    [Fact]
    public async Task A_user_revoking_a_token_of_someone_else_gets_token_not_found_and_the_token_stays_usable()
    {
        var lucia = Add("lucia", GlobalRole.User);
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);

        var result = await Revoke(lucia, token);

        Assert.Equal("token_not_found", result.ErrorCode);
        Assert.False(token.IsRevoked);
        Assert.Empty(_events.Published);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.TokenRevoked);
    }

    [Fact]
    public async Task An_unknown_token_is_token_not_found_for_everybody()
    {
        var lucia = Add("lucia", GlobalRole.User);
        var admin = Add("ana", GlobalRole.Admin);
        var revoker = Revoker();

        Assert.Equal("token_not_found", (await revoker.ExecuteAsync(lucia.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
        Assert.Equal("token_not_found", (await revoker.ExecuteAsync(admin.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task An_admin_revoking_the_token_of_another_admin_is_user_not_manageable_and_audited_while_the_token_stays()
    {
        var admin = Add("ana", GlobalRole.Admin);
        var other = Add("beto", GlobalRole.Admin);
        var token = AddToken(other);

        var result = await Revoke(admin, token);

        Assert.Equal("user_not_manageable", result.ErrorCode);
        Assert.False(token.IsRevoked);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Empty(_events.Published);
    }

    // Escenario: revocar dos veces
    [Fact]
    public async Task Revoking_twice_is_token_already_revoked_and_publishes_nothing_more()
    {
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);
        await Revoke(diego, token);

        var second = await Revoke(diego, token);

        Assert.Equal("token_already_revoked", second.ErrorCode);
        Assert.Single(_events.Published);
        Assert.Single(_audit.Records);
    }

    [Fact]
    public async Task A_concurrent_update_is_reported_and_nothing_is_published()
    {
        var diego = Add("diego", GlobalRole.User);
        var token = AddToken(diego);
        _tokens.FailUpdate = true;

        var result = await Revoke(diego, token);

        Assert.Equal("concurrent_update", result.ErrorCode);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task An_inactive_actor_cannot_revoke_even_their_own_token()
    {
        var gone = Add("gone", GlobalRole.User, active: false);
        var token = AddToken(gone);

        var result = await Revoke(gone, token);

        Assert.Equal("insufficient_role", result.ErrorCode);
        Assert.False(token.IsRevoked);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }
}
