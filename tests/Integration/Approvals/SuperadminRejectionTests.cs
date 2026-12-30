using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Approvals.Infrastructure;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>The superadmin rejects the requests of others and the owner is told (issue 0305, Q113).</summary>
public sealed class SuperadminRejectionTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_superadmin_rejects_and_the_owner_sees_and_acknowledges_the_notice()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await api.RejectAsync(id, users.RootBearer)).StatusCode);

        var stored = await api.GetAsync(id);
        Assert.Equal((ApprovalStatus.Rejected, true), (stored.Status, stored.DecidedBySuperadmin));
        Assert.Empty(api.Probe.Executions);
        Assert.Contains(("approvals.request.rejected_by_superadmin", "Succeeded"), await api.AuditAsync(id));
        Assert.Equal((0, 1), await SummaryAsync(api, users.AnaBearer));
        var detail = await JsonAsync(await api.SendAsync(HttpMethod.Get, $"/api/approvals/{id}", users.AnaBearer));
        Assert.True(detail.GetProperty("rejectedBySuperadmin").GetBoolean());
        Assert.True(detail.GetProperty("decidedBy").GetProperty("isSuperadmin").GetBoolean());
        Assert.False(detail.GetProperty("canReject").GetBoolean());

        await ProblemAsync(await AcknowledgeAsync(api, id, users.LuisBearer), HttpStatusCode.NotFound, "approval_not_found");
        await ProblemAsync(await AcknowledgeAsync(api, id, users.RootBearer), HttpStatusCode.NotFound, "approval_not_found");
        Assert.Null((await api.GetAsync(id)).OwnerAcknowledgedAt);
        Assert.Equal(2, (await api.AuditAsync(id)).Count(x => x == ("approvals.access.denied", "Denied")));

        Assert.Equal(HttpStatusCode.NoContent, (await AcknowledgeAsync(api, id, users.AnaBearer)).StatusCode);
        var seen = (await api.GetAsync(id)).OwnerAcknowledgedAt;
        Assert.NotNull(seen);
        Assert.Equal((0, 0), await SummaryAsync(api, users.AnaBearer));

        Assert.Equal(HttpStatusCode.NoContent, (await AcknowledgeAsync(api, id, users.AnaBearer)).StatusCode);
        var again = await api.GetAsync(id);
        Assert.Equal((seen, stored.Version), (again.OwnerAcknowledgedAt, again.Version));
    }

    [Fact]
    public async Task The_superadmin_rejects_only_from_the_web_session()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var node = Guid.NewGuid();
        var zoe = await SeedUserAsync(api.Host, "zoe", GlobalRole.Superadmin, node);
        var pwa = await LoginAsync(api.Host, "zoe");
        var id = (await api.RequestAsync(users.Ana)).Id;
        var key = await IssueAsync(api, pwa, "api_key", node);
        var ai = await IssueAsync(api, pwa, "ai", node);
        var oauth = await api.Host.MintAsync("oauth_client", zoe.Value, role: "superadmin");

        foreach (var bearer in new[] { key, oauth })
            await ProblemAsync(await api.RejectAsync(id, bearer), HttpStatusCode.Forbidden, "interactive_session_required");
        await ProblemAsync(await api.RejectAsync(id, ai), HttpStatusCode.Unauthorized, "token_kind_not_allowed");

        var stored = await api.GetAsync(id);
        Assert.Equal((ApprovalStatus.Pending, 1), (stored.Status, stored.Version));
    }

    [Fact]
    public async Task A_rejection_of_the_superadmin_and_an_approval_of_the_owner_at_once_have_one_winner()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        var paramsHash = (await api.GetAsync(id)).ParamsHash;

        // Both read the request as Pending; the row lock holds both conditional updates until both are waiting.
        await using var holder = api.Host.Factory.Services.CreateAsyncScope();
        await using var observer = api.Host.Factory.Services.CreateAsyncScope();
        var db = holder.ServiceProvider.GetRequiredService<ApprovalsDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM approvals.approval_requests WHERE \"Id\" = {id} FOR UPDATE");
        var approval = api.ApproveAsync(id, users.AnaBearer, paramsHash: paramsHash);
        var rejection = api.RejectAsync(id, users.RootBearer);
        var observed = observer.ServiceProvider.GetRequiredService<ApprovalsDbContext>().Database;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!rejection.IsCompleted && await observed.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
            """).SingleAsync(limit.Token) < 2)
            await Task.Delay(20, limit.Token);
        await transaction.CommitAsync();

        var (approved, rejected) = (await approval, await rejection);
        var stored = await api.GetAsync(id);
        Assert.Equal(2, stored.Version);
        if (rejected.StatusCode == HttpStatusCode.NoContent)
        {
            await ConflictAsync(approved);
            Assert.Equal(ApprovalStatus.Rejected, stored.Status);
            Assert.Empty(api.Probe.Executions);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            await ConflictAsync(rejected);
            Assert.Single(api.Probe.Executions);
        }
    }

    private static async Task ConflictAsync(HttpResponseMessage response)
    {
        var code = (await JsonAsync(response)).GetProperty("code").GetString();
        Assert.Contains((response.StatusCode, code), new[]
        {
            (HttpStatusCode.Conflict, (string?)"approval_not_pending"),
            (HttpStatusCode.PreconditionFailed, "approval_version_mismatch"),
        });
    }

    private static Task<HttpResponseMessage> AcknowledgeAsync(ApprovalApiHost api, Guid id, string bearer) =>
        api.SendAsync(HttpMethod.Post, $"/api/approvals/{id}/acknowledge", bearer);

    private static async Task<(int Pending, int Rejected)> SummaryAsync(ApprovalApiHost api, string bearer)
    {
        var body = await JsonAsync(await api.SendAsync(HttpMethod.Get, "/api/approvals/summary", bearer));
        return (body.GetProperty("pending").GetInt32(), body.GetProperty("rejectedBySuperadmin").GetInt32());
    }

    private static async Task<string> IssueAsync(ApprovalApiHost api, string bearer, string kind, Guid node)
    {
        var response = await SendAsync(api.Host, HttpMethod.Post, "/api/tokens", new
        {
            name = kind,
            kind,
            scopeNodeIds = new[] { node },
            scopeActions = new[] { "read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30),
        }, bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await JsonAsync(response)).GetProperty("token").GetString()!;
    }

    private static Task<JsonElement> JsonAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await JsonAsync(response);
        Assert.Equal((status, code), (response.StatusCode, body.GetProperty("code").GetString()));
    }
}
