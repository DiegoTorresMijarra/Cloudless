using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Infrastructure;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0283: the confirmation token with Data Protection and the nonces in PostgreSQL.</summary>
public sealed class ConfirmationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly string Hash = new('a', 64);

    private static readonly CurrentPrincipal Ai = new(PrincipalType.Token, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User,
        new TokenScope([], []), null, null) { TokenKind = TokenCredentialKind.Ai };

    [Fact]
    public async Task A_confirmation_survives_a_restart_and_is_redeemed_once_also_after_another()
    {
        var first = await ApprovalApiHost.StartAsync(fixture);
        var database = first.Database;
        string token;
        await using (first)
        {
            token = await IssueAsync(first);
            Assert.DoesNotContain(Hash, token);
            Assert.DoesNotContain("delete_nodes", token);
            Assert.Equal("bad_signature", await RedeemAsync(first, token[..^4] + (token.EndsWith("AAAA") ? "BBBB" : "AAAA")));
            Assert.Equal("bad_signature", await RedeemAsync(first, "not a token"));
        }

        await using (var second = await ApprovalApiHost.StartAsync(fixture, restartOver: database))
            Assert.Null(await RedeemAsync(second, token));

        await using var third = await ApprovalApiHost.StartAsync(fixture, restartOver: database);
        Assert.Equal("replayed", await RedeemAsync(third, token));
    }

    [Fact]
    public async Task Two_redemptions_at_once_have_one_winner()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var token = await IssueAsync(api);

        // The table lock holds both inserts until both are waiting.
        await using var holder = api.Host.Factory.Services.CreateAsyncScope();
        await using var observer = api.Host.Factory.Services.CreateAsyncScope();
        var db = holder.ServiceProvider.GetRequiredService<ApprovalsDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"LOCK TABLE approvals.confirmation_nonces IN EXCLUSIVE MODE");
        var one = RedeemAsync(api, token);
        var two = RedeemAsync(api, token);
        var observed = observer.ServiceProvider.GetRequiredService<ApprovalsDbContext>().Database;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!one.IsCompleted && !two.IsCompleted && await observed.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
            """).SingleAsync(limit.Token) < 2)
            await Task.Delay(20, limit.Token);
        await transaction.CommitAsync();

        Assert.Equal(new[] { "replayed", "valid" }, new[] { await one ?? "valid", await two ?? "valid" }.Order());
    }

    [Fact]
    public async Task The_lifetime_is_the_setting_of_the_MCP_adapter()
    {
        await using (var plain = await ApprovalApiHost.StartAsync(fixture))
            Assert.Equal(TimeSpan.FromMinutes(5), Lifetime(plain));

        await using var set = await ApprovalApiHost.StartAsync(fixture,
            settings: new Dictionary<string, string> { ["Mcp:Confirmation:Lifetime"] = "00:12:00" });
        Assert.Equal(TimeSpan.FromMinutes(12), Lifetime(set));

        foreach (var outside in new[] { "00:00:59", "00:30:01" })
        {
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => ApprovalApiHost.StartAsync(fixture,
                settings: new Dictionary<string, string> { ["Mcp:Confirmation:Lifetime"] = outside }));
            Assert.Contains("Mcp:Confirmation:Lifetime", failure.ToString());
        }
    }

    private static TimeSpan Lifetime(ApprovalApiHost api) =>
        api.Host.Factory.Services.GetRequiredService<IConfirmationSettings>().Lifetime;

    private static async Task<string> IssueAsync(ApprovalApiHost api)
    {
        await using var scope = api.Host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>()
            .IssueConfirmationAsync(Ai, "delete_nodes", Hash, CancellationToken.None);
    }

    private static async Task<string?> RedeemAsync(ApprovalApiHost api, string token)
    {
        await using var scope = api.Host.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>()
            .RedeemConfirmationAsync(Ai, "delete_nodes", Hash, token, CancellationToken.None);
        return result is ConfirmationRedemption.Invalid invalid ? invalid.Reason : null;
    }
}
