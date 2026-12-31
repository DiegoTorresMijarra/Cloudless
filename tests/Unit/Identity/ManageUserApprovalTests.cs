using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Approvals;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Unit.Tests.Storage;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0289, application layer: the approvable operation <c>identity.manage_user</c> with fakes.</summary>
public sealed class ManageUserApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly Users _users = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeGrantEvents _events = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly User _admin;
    private readonly User _pepe;
    private readonly ManageUserApproval _operation;

    public ManageUserApprovalTests()
    {
        _admin = Add("admin1", GlobalRole.Admin);
        _pepe = Add("pepe", GlobalRole.User);
        var issuer = new InvitationIssuer(new Invitations(), new Settings(), _clock);
        _operation = new ManageUserApproval(_users,
            new CreateUser(_users, issuer, _audit, _clock, _events),
            new DeactivateUser(_users, _users, new FakeIdentityProvider(), _events, _audit, _clock, _scope, new FakeClientGrants()),
            new ReactivateUser(_users, _events, _audit, _clock, _scope),
            new UnlockUser(_users, new AccountUnlock(new Lockout(_users)), _audit, _clock, _scope),
            new UpdateUserProfile(_users, _audit, _clock, _scope),
            _scope);
    }

    private User Add(string name, GlobalRole role)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), name, role, null, Now);
        user.Activate(Now);
        _users.All[user.Id.Value] = user;
        return user;
    }

    private static CurrentPrincipal Principal(User user, ContractsRole role) =>
        new(PrincipalType.User, user.Id.Value, user.Id.Value, role, null, Guid.NewGuid(), SessionKind.Pwa);

    private CurrentPrincipal Admin => Principal(_admin, ContractsRole.Admin);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Parameters(string operation, string userName, string? displayName = null) =>
        JsonSerializer.SerializeToElement(displayName is null
            ? (object)new { operation, userName }
            : new { operation, userName, displayName });

    private async Task<string> CodeOfAsync(JsonElement parameters, CurrentPrincipal? requester = null) =>
        await _operation.PrepareAsync(requester ?? Admin, parameters, default) is ApprovalPreparation.Rejected r ? r.Code : "ok";

    [Fact]
    public void It_only_runs_after_approval_with_the_password_and_hides_target_changes()
    {
        IApprovalOperation operation = _operation;

        Assert.Equal(ApprovalOperationKind.ApprovalOnly, operation.Kind);
        Assert.True(operation.RequiresReauthentication);
        Assert.True(operation.HidesTargetChange);
    }

    [Theory]
    [InlineData(ContractsRole.User, "user_management_not_allowed")]
    [InlineData(ContractsRole.Admin, "ok")]
    [InlineData(ContractsRole.Superadmin, "ok")]
    public async Task The_owner_of_the_credential_must_manage_users(ContractsRole role, string code) =>
        Assert.Equal(code, await CodeOfAsync(Parameters("unlock", "noexiste"), Principal(_admin, role)));

    [Theory]
    [InlineData("""{"operation":"change_role","userName":"pepe"}""", "invalid_request")]
    [InlineData("""{"operation":"create","userName":"nuevo","displayName":"Nuevo","role":"admin"}""", "invalid_request")]
    [InlineData("""{"operation":"deactivate","userName":"pepe","displayName":"Otro"}""", "invalid_request")]
    [InlineData("""{"userName":"pepe"}""", "invalid_request")]
    [InlineData("""{"operation":"deactivate","userName":"a b"}""", "invalid_username")]
    [InlineData("""{"operation":"create","userName":"nuevo"}""", "invalid_display_name")]
    [InlineData("""{"operation":"update_profile","userName":"pepe","displayName":"  "}""", "invalid_display_name")]
    public async Task The_parameters_are_strict(string parameters, string code) => Assert.Equal(code, await CodeOfAsync(Json(parameters)));

    [Theory]
    [InlineData("create")]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    [InlineData("unlock")]
    [InlineData("update_profile")]
    public async Task A_request_looks_the_same_whether_the_user_exists_or_not(string operation)
    {
        var displayName = operation is "create" or "update_profile" ? "Un nombre" : null;

        var existing = Assert.IsType<ApprovalPreparation.Ok>(await _operation.PrepareAsync(Admin, Parameters(operation, "pepe", displayName), default));
        var missing = Assert.IsType<ApprovalPreparation.Ok>(await _operation.PrepareAsync(Admin, Parameters(operation, "nadi", displayName), default));

        Assert.Empty(existing.TargetNodeIds);
        Assert.Equal(existing.Summary, missing.Summary);
        Assert.DoesNotContain("pepe", existing.Summary);
        Assert.Equal(Shape(existing.Targets), Shape(missing.Targets));
        Assert.Equal(existing.Targets.GetRawText(), (await _operation.FingerprintAsync(Parameters(operation, "pepe", displayName), default)).GetRawText());
        Assert.DoesNotContain(_pepe.Id.Value.ToString(), existing.Targets.GetRawText());
        Assert.Equal(
            """[{"label":"Nombre de usuario","value":"pepe"}""" + (displayName is null ? "]" : """,{"label":"Nombre visible","value":"Un nombre"}]"""),
            existing.AiText?.ToJson().GetRawText());

        static string Shape(JsonElement targets) => string.Join(',', targets.EnumerateArray()
            .SelectMany(t => t.EnumerateObject()).Select(p => $"{p.Name}:{p.Value.GetString()!.Length}"));
    }

    [Fact]
    public async Task The_view_shows_the_user_what_changes_and_warns_about_the_Sessions()
    {
        var view = (await _operation.DescribeAsync(Admin, Parameters("deactivate", "pepe"), default)).Content;

        Assert.Equal("""{"type":"user","name":"pepe","displayName":"pepe","exists":true}""", view.GetProperty("principal").GetRawText());
        Assert.Empty(view.GetProperty("targets").EnumerateArray());
        Assert.NotEmpty(view.GetProperty("details").EnumerateArray());
        Assert.Contains("Sesiones", view.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task The_view_of_an_unassigned_or_missing_user_has_no_display_name()
    {
        _scope.Restrict();

        var unassigned = (await _operation.DescribeAsync(Admin, Parameters("unlock", "pepe"), default)).Content;
        var missing = (await _operation.DescribeAsync(Admin, Parameters("unlock", "noexiste"), default)).Content;

        Assert.Equal("""{"type":"user","name":"pepe","displayName":null,"exists":true}""", unassigned.GetProperty("principal").GetRawText());
        Assert.Equal("""{"type":"user","name":"noexiste","displayName":null,"exists":false}""", missing.GetProperty("principal").GetRawText());
    }

    [Fact]
    public async Task Create_gives_the_role_user_and_the_link_only_to_the_approver()
    {
        var done = Assert.IsType<ApprovalExecution.Succeeded>(
            await _operation.ExecuteAsync(Admin, Parameters("create", "nuevo", "Nuevo"), default));

        var created = Assert.Single(_users.All.Values, u => u.UserName.Value == "nuevo");
        Assert.Equal(GlobalRole.User, created.Role);
        var url = done.ShownOnce!.Value.GetProperty("url").GetString()!;
        Assert.Contains("/invitation#", url);
        Assert.Equal(Now.AddHours(72), done.ShownOnce.Value.GetProperty("expiresAt").GetDateTimeOffset());
        var secret = url[(url.IndexOf('#') + 1)..];
        Assert.DoesNotContain(secret, done.Public.GetRawText());
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(_audit.Records));
    }

    [Theory]
    [InlineData("unlock", "noexiste", null, "user_not_found")]
    [InlineData("create", "pepe", "Pepe", "username_taken")]
    [InlineData("deactivate", "luis", null, "user_not_manageable")]
    [InlineData("deactivate", "admin1", null, "cannot_deactivate_self")]
    [InlineData("reactivate", "pepe", null, "user_not_deactivated")]
    public async Task Every_failure_of_the_execution_is_hidden_from_the_requester(string operation, string userName, string? displayName, string code)
    {
        Add("luis", GlobalRole.User);
        _scope.Restrict(_pepe.Id.Value);

        var failed = Assert.IsType<ApprovalExecution.Failed>(
            await _operation.ExecuteAsync(Admin, Parameters(operation, userName, displayName), default));

        Assert.Equal(code, failed.Code);
        Assert.True(failed.HiddenFromRequester);
    }

    [Fact]
    public async Task The_approver_needs_the_permission_at_that_moment()
    {
        _admin.ChangeRole(GlobalRole.User);

        var failed = Assert.IsType<ApprovalExecution.Failed>(await _operation.ExecuteAsync(Admin, Parameters("unlock", "pepe"), default));

        Assert.Equal("insufficient_role", failed.Code);
        Assert.True(failed.HiddenFromRequester);
    }

    [Theory]
    [InlineData("create", "nuevo", "Nuevo")]
    [InlineData("deactivate", "pepe", null)]
    [InlineData("reactivate", "pepe", null)]
    [InlineData("unlock", "pepe", null)]
    [InlineData("update_profile", "pepe", "Pepe P.")]
    public async Task A_cancellation_right_after_the_commit_is_a_success(string operation, string userName, string? displayName)
    {
        if (operation == "reactivate") _pepe.Deactivate(_admin.Id, Now);
        using var cancel = new CancellationTokenSource();
        _users.Committed = cancel.Cancel;

        var result = await _operation.ExecuteAsync(Admin, Parameters(operation, userName, displayName), cancel.Token);

        var done = Assert.IsType<ApprovalExecution.Succeeded>(result);
        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal(operation, done.Public.GetProperty("operation").GetString());
        if (operation == "create") Assert.NotNull(done.ShownOnce);
        if (operation != "update_profile")
        {
            Assert.NotEmpty(_audit.Records);
        }
    }

    private sealed class Lockout(Users users) : IUserLockoutStore
    {
        public Task UnlockAsync(UserId id, CancellationToken ct)
        {
            users.Committed?.Invoke();
            return Task.CompletedTask;
        }

        public Task<FailedLoginOutcome> RegisterFailedLoginAsync(UserId id, DateTimeOffset now, TimeSpan lockoutDuration, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> TryRegisterSuccessfulLoginAsync(UserId id, string expectedSecret, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class Settings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new() { PublicUrls = ["https://nube.example.org/"], InvitationLifetime = TimeSpan.FromHours(72) };
    }

    private sealed class Invitations : IInvitationRepository
    {
        public Task<Invitation?> FindActiveByTokenHashAsync(SecretHash hash, CancellationToken ct) => throw new NotSupportedException();

        public Task AddAsync(Invitation invitation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Users : IUserRepository, IUserDeactivationStore
    {
        public Dictionary<Guid, User> All { get; } = [];
        public Action? Committed { get; set; }

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(All.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) =>
            Task.FromResult(All.Values.FirstOrDefault(u => u.NormalizedUserName == name));
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) =>
            Task.FromResult(All.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));
        public Task AddAsync(User user, CancellationToken ct)
        {
            if (All.Values.Any(u => u.NormalizedUserName == user.NormalizedUserName))
                throw new IdentityDomainException(IdentityErrorCodes.UsernameTaken);
            All[user.Id.Value] = user;
            Committed?.Invoke();
            return Task.CompletedTask;
        }
        public Task UpdateAsync(User user, CancellationToken ct)
        {
            Committed?.Invoke();
            return Task.CompletedTask;
        }
        public Task<UserDeactivationOutcome> SaveDeactivationAsync(User deactivated, CancellationToken ct)
        {
            Committed?.Invoke();
            return Task.FromResult(new UserDeactivationOutcome([], []));
        }
        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => Task.FromResult<UserCredential?>(null);

        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => throw new NotSupportedException();
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => throw new NotSupportedException();
    }
}
