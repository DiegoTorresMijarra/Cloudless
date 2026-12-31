using System.Reflection;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Approvals;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Storage;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0288, application layer: the approvable operation <c>identity.issue_token</c> with fakes.</summary>
public sealed class IssueTokenApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Photos = Guid.NewGuid();
    private static readonly Guid Outside = Guid.NewGuid();

    private readonly TokenUseCaseTests.FakeUsers _users = new();
    private readonly TokenUseCaseTests.FakeTokens _tokens = new();
    private readonly TokenUseCaseTests.FakeScopes _scopes = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly SecretGenerator _secrets = new();
    private readonly User _diego;

    public IssueTokenApprovalTests()
    {
        _diego = User.Create(UserId.New(), UserName.Create("diego"), "Diego", GlobalRole.User, null, Now);
        _diego.Activate(Now);
        _users.Users[_diego.Id.Value] = _diego;
    }

    private IApprovalOperation Operation()
    {
        var settings = new TokenUseCaseTests.FakeSettings();
        var storage = DispatchProxy.Create<IStorageQueries, NamedNodes>();
        return new IssueTokenApproval(new IssueToken(_users, _tokens, _secrets, settings, _audit, _clock, _scopes), _secrets, settings,
            new DecidingAuthorization((_, node) => node == Photos ? new AuthorizationDecision.Allowed(false) : new AuthorizationDecision.Denied(default)),
            storage, _clock);
    }

    public class NamedNodes : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IStorageQueries.GetAncestorIdsAsync) => Task.FromResult<IReadOnlyList<Guid>>([]),
            nameof(IStorageQueries.GetNodeNamesAsync) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                ((IReadOnlyCollection<Guid>)args![0]!).ToDictionary(id => id, _ => "Fotos")),
            _ => throw new NotSupportedException(method.Name),
        };
    }

    private CurrentPrincipal Ai(DateTimeOffset? expires = null, params string[] actions) =>
        new(PrincipalType.Token, Guid.NewGuid(), _diego.Id.Value, ContractsRole.User,
            new DeviceCloud.Identity.Contracts.TokenScope([Photos], actions is { Length: > 0 } ? actions : ["read"]), null, null)
        { TokenKind = TokenCredentialKind.Ai, CredentialExpiresAt = expires };

    private CurrentPrincipal Approver() =>
        new(PrincipalType.User, _diego.Id.Value, _diego.Id.Value, ContractsRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static JsonElement Parameters(string? kind = "ai", Guid? node = null, string[]? actions = null, int days = 30,
        string name = "galeria", bool? outOfBand = null)
    {
        var values = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["scopeNodeIds"] = new[] { node ?? Photos },
            ["scopeActions"] = actions ?? ["read"],
            ["expiresAt"] = Now.AddDays(days),
        };
        if (kind is not null) values["kind"] = kind;
        if (outOfBand is { } value) values["requireOutOfBandApproval"] = value;
        return JsonSerializer.SerializeToElement(values);
    }

    private async Task<string> CodeOfAsync(CurrentPrincipal requester, JsonElement parameters) =>
        await Operation().PrepareAsync(requester, parameters, default) switch
        {
            ApprovalPreparation.Rejected rejected => rejected.Code,
            _ => "ok",
        };

    [Fact]
    public void It_is_approval_only() =>
        Assert.Equal(("identity.issue_token", ApprovalOperationKind.ApprovalOnly), (Operation().Operation, Operation().Kind));

    [Fact]
    public void It_asks_for_the_password() => Assert.True(Operation().RequiresReauthentication);

    [Fact]
    public async Task A_request_targets_the_folders_and_keeps_the_name_of_the_AI_apart()
    {
        var result = await Operation().PrepareAsync(Ai(), Parameters(), default);

        var ok = Assert.IsType<ApprovalPreparation.Ok>(result);
        Assert.Equal([Photos], ok.TargetNodeIds);
        Assert.DoesNotContain("galeria", ok.Summary);
        Assert.Contains("galeria", ok.AiText!.ToJson().GetRawText());
        Assert.Equal(ok.Targets.GetRawText(), (await Operation().FingerprintAsync(Parameters(), default)).GetRawText());
        Assert.Empty(_tokens.Stored);
    }

    [Theory]
    [InlineData(31, "expiration_exceeds_requester")]
    [InlineData(20, "ok")]
    public async Task The_Token_cannot_outlive_the_credential_that_asks_for_it(int days, string expected) =>
        Assert.Equal(expected, await CodeOfAsync(Ai(Now.AddDays(30)), Parameters(days: days)));

    [Theory]
    [InlineData(366, "expiration_exceeds_requester")]
    [InlineData(365, "ok")]
    public async Task A_credential_without_expiry_is_capped_by_the_longest_Token(int days, string expected) =>
        Assert.Equal(expected, await CodeOfAsync(Ai(), Parameters(days: days)));

    [Theory]
    [InlineData("write", "scope_exceeds_requester")]
    [InlineData("token.issue", "forbidden_scope_action")]
    [InlineData("nope", "invalid_scope")]
    public async Task The_actions_are_a_subset_of_those_of_the_AI_without_sensitive_ones(string action, string expected) =>
        Assert.Equal(expected, await CodeOfAsync(Ai(), Parameters(actions: ["read", action])));

    [Fact]
    public async Task A_folder_the_AI_cannot_read_does_not_exist_for_it() =>
        Assert.Equal("node_not_found", await CodeOfAsync(Ai(), Parameters(node: Outside)));

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"name":"a","other":1}""")]
    public async Task Parameters_that_are_not_the_expected_ones_are_refused(string json) =>
        Assert.Contains(await CodeOfAsync(Ai(), JsonDocument.Parse(json).RootElement), new[] { "invalid_request", "invalid_scope" });

    [Fact]
    public async Task The_view_of_an_api_key_warns_and_shows_folders_actions_and_expiry()
    {
        var view = await Operation().DescribeAsync(Approver(), Parameters(kind: "api_key"), default);

        var warning = Assert.Single(view.Content.GetProperty("warnings").EnumerateArray()).GetString();
        Assert.Contains("API REST, donde nada pide confirmación", warning);
        var content = view.Content.GetRawText();
        Assert.Contains("Fotos", content);
        Assert.Contains("\"Leer\"", content);
        Assert.Contains(Now.AddDays(30).ToString("yyyy-MM-dd"), content);
        Assert.NotEmpty(view.ViewHash);
    }

    [Fact]
    public async Task The_view_of_an_ai_Token_does_not_warn()
    {
        var view = await Operation().DescribeAsync(Approver(), Parameters(), default);

        Assert.Empty(view.Content.GetProperty("warnings").EnumerateArray());
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData("api_key", true, false)]
    public async Task The_AI_may_say_whether_the_Token_asks_for_approval_out_of_band(string? kind, bool? asked, bool expected)
    {
        Assert.Equal("ok", await CodeOfAsync(Ai(), Parameters(kind, outOfBand: asked)));

        Assert.IsType<ApprovalExecution.Succeeded>(await Operation().ExecuteAsync(Approver(), Parameters(kind, outOfBand: asked), default));

        Assert.Equal(expected, Assert.Single(_tokens.Stored).RequireOutOfBandApproval);
    }

    [Fact]
    public async Task A_Token_without_approval_out_of_band_is_warned_about_to_the_approver()
    {
        const string warning = "Este Token podrá confirmar operaciones destructivas en la conversación, sin pasar por la PWA.";
        var parameters = Parameters(outOfBand: false);

        var view = await Operation().DescribeAsync(Approver(), parameters, default);
        var ok = Assert.IsType<ApprovalPreparation.Ok>(await Operation().PrepareAsync(Ai(), parameters, default));

        var detail = view.Content.GetProperty("details").EnumerateArray()
            .Single(d => d.GetProperty("label").GetString() == "Aprobación fuera de banda");
        Assert.Equal("desactivada", detail.GetProperty("value").GetString());
        Assert.Equal(warning, Assert.Single(view.Content.GetProperty("warnings").EnumerateArray()).GetString());
        Assert.EndsWith(warning, ok.Summary);
    }

    [Fact]
    public async Task The_view_names_each_folder_as_a_target_and_says_the_out_of_band_approval_is_on()
    {
        var view = await Operation().DescribeAsync(Approver(), Parameters(), default);

        Assert.Equal("target", view.Content.GetProperty("targets")[0].GetProperty("role").GetString());
        var detail = view.Content.GetProperty("details").EnumerateArray()
            .Single(d => d.GetProperty("label").GetString() == "Aprobación fuera de banda");
        Assert.Equal("activada", detail.GetProperty("value").GetString());
    }

    [Fact]
    public async Task The_text_of_the_AI_is_a_list_of_labelled_values()
    {
        var ok = Assert.IsType<ApprovalPreparation.Ok>(await Operation().PrepareAsync(Ai(), Parameters(), default));

        Assert.Equal("""[{"label":"Nombre","value":"galeria"}]""", ok.AiText!.ToJson().GetRawText());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("api_key", false)]
    public async Task The_approver_issues_it_and_the_secret_is_only_in_the_part_shown_once(string? kind, bool expected)
    {
        var result = await Operation().ExecuteAsync(Approver(), Parameters(kind), default);

        var succeeded = Assert.IsType<ApprovalExecution.Succeeded>(result);
        var token = Assert.Single(_tokens.Stored);
        Assert.Equal((_diego.Id, expected), (token.OwnerUserId, token.RequireOutOfBandApproval));
        Assert.Equal(["tokenId", "prefix", "kind", "expiresAt"], succeeded.Public.EnumerateObject().Select(p => p.Name));
        Assert.Equal(token.Id.Value, succeeded.Public.GetProperty("tokenId").GetGuid());
        var secret = Assert.Single(succeeded.ShownOnce!.Value.EnumerateObject());
        Assert.Equal("secret", secret.Name);
        Assert.Contains(token.Prefix.Value, secret.Value.GetString());
        Assert.DoesNotContain(secret.Value.GetString()!, succeeded.Public.GetRawText());
        Assert.DoesNotContain(_audit.Records.SelectMany(r => r.Details!.Values), v => v.Contains(secret.Value.GetString()!));
    }

    [Fact]
    public async Task An_approver_without_token_issue_issues_nothing()
    {
        _scopes.Answer = new TokenScopeValidation.Denied(Photos);

        var result = await Operation().ExecuteAsync(Approver(), Parameters(), default);

        Assert.Equal("node_action_denied", Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.Empty(_tokens.Stored);
    }

    [Fact]
    public async Task Cancelling_right_after_the_commit_still_succeeds_audits_and_shows_the_secret()
    {
        using var cancellation = new CancellationTokenSource();
        _tokens.Added = cancellation.Cancel;

        var result = await Operation().ExecuteAsync(Approver(), Parameters(), cancellation.Token);

        Assert.True(Assert.IsType<ApprovalExecution.Succeeded>(result).ShownOnce.HasValue);
        Assert.Equal(IdentityAuditActions.TokenIssued, Assert.Single(_audit.Records).Action);
    }
}
