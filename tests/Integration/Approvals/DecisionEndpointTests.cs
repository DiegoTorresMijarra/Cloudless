using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0272: POST approve and reject over HTTP with PostgreSQL.</summary>
public sealed class DecisionEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    internal sealed record Users(Guid Ana, string AnaBearer, string LuisBearer, string RootBearer);

    // "luis" is the admin who manages "ana".
    internal static async Task<Users> SeedAsync(ApprovalApiHost api)
    {
        await SeedUserAsync(api.Host, "root", GlobalRole.Superadmin);
        var luis = await SeedUserAsync(api.Host, "luis", GlobalRole.Admin);
        var ana = await SeedUserAsync(api.Host, "ana", GlobalRole.User);
        var rootBearer = (await LoginAsync(api.Host, "root"));
        await AssignAsync(api.Host, luis, ana);
        return new Users(ana.Value, (await LoginAsync(api.Host, "ana")), (await LoginAsync(api.Host, "luis")), rootBearer);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((status, code), (response.StatusCode, body.GetProperty("code").GetString()));
        return body;
    }

    private static async Task AssertPendingAsync(ApprovalApiHost api, Guid id)
    {
        var stored = await api.GetAsync(id);
        Assert.Equal((ApprovalStatus.Pending, 1), (stored.Status, stored.Version));
        Assert.Empty(api.Probe.Executions);
    }

    [Fact]
    public async Task The_owner_approves_and_it_stays_executing_with_the_executor_called_once()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var request = await api.RequestAsync(users.Ana);

        var response = await api.ApproveAsync(request.Id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("succeeded", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Equal((request.Id, ApprovalStatus.Executing, users.Ana), Assert.Single(api.Probe.Executions));
        var stored = await api.GetAsync(request.Id);
        Assert.Equal((ApprovalStatus.Executing, 2), (stored.Status, stored.Version));
        Assert.NotNull(stored.ExecutingInstanceId);
        Assert.Contains(("approvals.request.approved", "Succeeded"), await api.AuditAsync(request.Id));
    }

    [Fact]
    public async Task A_stale_view_answers_409_with_the_new_one()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var request = await api.RequestAsync(users.Ana);
        api.Probe.Files = 12;

        var body = await ProblemAsync(await api.ApproveAsync(request.Id, users.AnaBearer), HttpStatusCode.Conflict, "approval_stale");

        Assert.Equal("files-12", body.GetProperty("viewHash").GetString());
        Assert.Equal(12, body.GetProperty("view").GetProperty("files").GetInt32());
        await AssertPendingAsync(api, request.Id);
    }

    [Fact]
    public async Task The_checks_answer_with_their_codes()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        await ProblemAsync(await api.ApproveAsync(id, users.AnaBearer, ifMatch: null), (HttpStatusCode)428, "approval_version_required");
        await ProblemAsync(await api.ApproveAsync(id, users.AnaBearer, "\"0\""), HttpStatusCode.PreconditionFailed, "approval_version_mismatch");
        await ProblemAsync(await api.ApproveAsync(id, users.AnaBearer, paramsHash: new string('0', 64)), HttpStatusCode.Conflict,
            "approval_params_mismatch");
        await ProblemAsync(await api.RejectAsync(id, users.AnaBearer, null), (HttpStatusCode)428, "approval_version_required");
        await ProblemAsync(await api.ApproveAsync(Guid.NewGuid(), users.AnaBearer, paramsHash: "x"), HttpStatusCode.NotFound,
            "approval_not_found");
        await AssertPendingAsync(api, id);
    }

    [Fact]
    public async Task An_admin_and_the_superadmin_cannot_approve_or_reject_a_foreign_request()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        await ProblemAsync(await api.ApproveAsync(id, users.LuisBearer), HttpStatusCode.NotFound, "approval_not_found");
        await ProblemAsync(await api.RejectAsync(id, users.LuisBearer), HttpStatusCode.NotFound, "approval_not_found");
        await ProblemAsync(await api.ApproveAsync(id, users.RootBearer), HttpStatusCode.Forbidden, "approval_owner_only");
        await ProblemAsync(await api.RejectAsync(id, users.RootBearer), HttpStatusCode.Forbidden, "approval_owner_only");

        await AssertPendingAsync(api, id);
        var denied = (await api.AuditAsync(id)).Where(x => x.Action == "approvals.access.denied").ToList();
        Assert.Equal(4, denied.Count);
        Assert.All(denied, x => Assert.Equal("Denied", x.Outcome));
    }

    [Fact]
    public async Task An_AI_never_decides_with_its_token_or_its_OAuth_session()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var node = Guid.NewGuid();
        var bea = await SeedUserAsync(api.Host, "bea", GlobalRole.User, node);
        var beaBearer = (await LoginAsync(api.Host, "bea"));
        var created = await SendAsync(api.Host, HttpMethod.Post, "/api/tokens",
            new { name = "asistente", kind = "ai", scopeNodeIds = new[] { node }, scopeActions = new[] { "read" },
                expiresAt = DateTimeOffset.UtcNow.AddDays(30) }, beaBearer);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var oauth = await api.Host.MintAsync("oauth_client", bea.Value);
        var id = (await api.RequestAsync(bea.Value)).Id;

        foreach (var bearer in new[] { token, oauth })
        {
            await ProblemAsync(await api.ApproveAsync(id, bearer), HttpStatusCode.Forbidden, "interactive_session_required");
            await ProblemAsync(await api.RejectAsync(id, bearer), HttpStatusCode.Forbidden, "interactive_session_required");
        }

        await AssertPendingAsync(api, id);
        Assert.NotEqual(Guid.Empty, users.Ana);
    }

    [Fact]
    public async Task Rejecting_answers_204_and_nothing_runs()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        var response = await api.RejectAsync(id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(ApprovalStatus.Rejected, (await api.GetAsync(id)).Status);
        Assert.Empty(api.Probe.Executions);
        Assert.Contains(("approvals.request.rejected", "Succeeded"), await api.AuditAsync(id));
        await ProblemAsync(await api.ApproveAsync(id, users.AnaBearer, "\"2\""), HttpStatusCode.Conflict, "approval_not_pending");
    }

    [Fact]
    public async Task A_request_created_61_minutes_ago_has_expired()
    {
        var time = new AdjustableTime();
        await using var api = await ApprovalApiHost.StartAsync(fixture, time: time);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        time.Offset = TimeSpan.FromMinutes(61);
        var bearer = (await LoginAsync(api.Host, "ana"));

        await ProblemAsync(await api.ApproveAsync(id, bearer), HttpStatusCode.Conflict, "approval_expired");

        Assert.Equal(ApprovalStatus.Expired, (await api.GetAsync(id)).Status);
        Assert.Empty(api.Probe.Executions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_decisions_at_once_leave_one_winner(bool withReject)
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        var paramsHash = (await api.GetAsync(id)).ParamsHash;
        // Both approvals are past every check when the first conditional update runs. A rejection does not describe,
        // so with it the barrier has one party and the other is released by the database.
        api.Probe.Describing = new Barrier(withReject ? 1 : 2);

        var approve = () => api.ApproveAsync(id, users.AnaBearer, paramsHash: paramsHash);
        var responses = await Task.WhenAll(approve(), withReject ? api.RejectAsync(id, users.AnaBearer) : approve());

        var loser = Assert.Single(responses, x => !x.IsSuccessStatusCode);
        var code = (await loser.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
        Assert.Contains(code, new[] { "approval_not_pending" });
        var stored = await api.GetAsync(id);
        Assert.Equal(2, stored.Version);
        Assert.Equal(stored.Status == ApprovalStatus.Executing ? 1 : 0, api.Probe.Executions.Count);
    }

    [Fact]
    public async Task Without_an_executor_the_approval_answers_503_and_stays_pending()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture, executor: false);
        var users = await SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        var response = await api.ApproveAsync(id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await AssertPendingAsync(api, id);
    }
}
