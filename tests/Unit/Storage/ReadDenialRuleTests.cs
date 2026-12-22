using DeviceCloud.Api.Storage;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0139, the <c>404</c> rule (Q90): a denial on a Node the caller cannot read looks like a Node that does not exist.</summary>
public sealed class ReadDenialRuleTests
{
    private sealed class Authorization(AuthorizationDecision decision) : IAuthorizationService
    {
        public List<(string Action, Guid Node)> Calls { get; } = [];

        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
        {
            Calls.Add((action, nodeId));
            return Task.FromResult(decision);
        }
    }

    private static readonly CurrentPrincipal Principal = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, null, SessionKind.Pwa);

    [Theory]
    [InlineData("node_not_found")]
    [InlineData("space_not_found")]
    public async Task A_denial_without_read_becomes_the_not_found_code_of_the_route(string notFound)
    {
        var node = Guid.NewGuid();
        var authorization = new Authorization(new AuthorizationDecision.Denied(DenialReason.NoAce));

        var code = await ReadDenialRule.TranslateAsync("node_action_denied", Principal, node, notFound, authorization, CancellationToken.None);

        Assert.Equal(notFound, code);
        Assert.Equal((NodeActions.Read, node), Assert.Single(authorization.Calls));
    }

    [Fact]
    public async Task A_denial_with_read_stays_a_denial()
    {
        var authorization = new Authorization(new AuthorizationDecision.Allowed(false));

        var code = await ReadDenialRule.TranslateAsync("node_action_denied", Principal, Guid.NewGuid(), "node_not_found", authorization, CancellationToken.None);

        Assert.Equal("node_action_denied", code);
    }

    [Theory]
    [InlineData("share_exceeds_own_permissions")]
    [InlineData("space_not_manageable")]
    [InlineData("name_conflict")]
    public async Task Any_other_code_is_left_alone_and_read_is_not_evaluated(string other)
    {
        var authorization = new Authorization(new AuthorizationDecision.Denied(DenialReason.NoAce));

        var code = await ReadDenialRule.TranslateAsync(other, Principal, Guid.NewGuid(), "node_not_found", authorization, CancellationToken.None);

        Assert.Equal(other, code);
        Assert.Empty(authorization.Calls);
    }
}
