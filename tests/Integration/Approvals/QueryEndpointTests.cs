using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0273: the list, the count and the detail over HTTP with PostgreSQL.</summary>
public sealed class QueryEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed record Users(Guid Ana, string AnaBearer, string LuisBearer, string RootBearer);

    private static async Task<Users> SeedAsync(ApprovalApiHost api)
    {
        await SeedUserAsync(api.Host, "root", GlobalRole.Superadmin);
        var luis = await SeedUserAsync(api.Host, "luis", GlobalRole.Admin);
        var ana = await SeedUserAsync(api.Host, "ana", GlobalRole.User);
        await AssignAsync(api.Host, luis, ana);
        return new Users(ana.Value, await LoginAsync(api.Host, "ana"), await LoginAsync(api.Host, "luis"), await LoginAsync(api.Host, "root"));
    }

    private static async Task<JsonElement> OkAsync(ApprovalApiHost api, string path, string bearer)
    {
        var response = await api.SendAsync(HttpMethod.Get, path, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task ProblemAsync(ApprovalApiHost api, string path, string bearer, HttpStatusCode status, string code)
    {
        var response = await api.SendAsync(HttpMethod.Get, path, bearer);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((status, code), (response.StatusCode, body.GetProperty("code").GetString()));
    }

    private static Guid[] Ids(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())];

    [Fact]
    public async Task The_owner_sees_their_pending_requests_the_count_and_the_detail()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var first = await api.RequestAsync(users.Ana, 1);
        var second = await api.RequestAsync(users.Ana, 2);

        var list = await OkAsync(api, "/api/approvals?status=pending", users.AnaBearer);
        var summary = await OkAsync(api, "/api/approvals/summary", users.AnaBearer);
        var response = await api.SendAsync(HttpMethod.Get, $"/api/approvals/{first.Id}", users.AnaBearer);

        Assert.Equal([second.Id, first.Id], Ids(list));
        var item = list.GetProperty("items")[0];
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.Equal("token", item.GetProperty("requester").GetProperty("kind").GetString());
        Assert.False(item.TryGetProperty("owner", out _));
        Assert.False(item.GetProperty("rejectedBySuperadmin").GetBoolean());
        Assert.Equal((2, 0), (summary.GetProperty("pending").GetInt32(), summary.GetProperty("rejectedBySuperadmin").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.ToString());
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(detail.GetProperty("canDecide").GetBoolean());
        Assert.Equal(10, detail.GetProperty("view").GetProperty("files").GetInt32());
        Assert.Equal("files-10", detail.GetProperty("viewHash").GetString());
        Assert.Equal((await api.GetAsync(first.Id)).ParamsHash, detail.GetProperty("paramsHash").GetString());
        Assert.DoesNotContain("porque sí", detail.GetProperty("summary").GetString());
        Assert.Contains("porque sí", detail.GetProperty("aiText").ToString().Replace("\\u00ED", "í"));
    }

    [Fact]
    public async Task A_foreign_request_is_hidden_from_the_admin_and_shown_to_the_superadmin_with_audit()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var request = await api.RequestAsync(users.Ana);

        Assert.Empty(Ids(await OkAsync(api, "/api/approvals", users.LuisBearer)));
        await ProblemAsync(api, $"/api/approvals/{request.Id}", users.LuisBearer, HttpStatusCode.NotFound, "approval_not_found");
        await ProblemAsync(api, "/api/approvals?scope=all", users.LuisBearer, HttpStatusCode.Forbidden, "superadmin_required");
        var all = await OkAsync(api, "/api/approvals?scope=all", users.RootBearer);
        var detail = await OkAsync(api, $"/api/approvals/{request.Id}", users.RootBearer);

        Assert.Equal("ana", all.GetProperty("items")[0].GetProperty("owner").GetProperty("userName").GetString());
        Assert.Equal((false, "ana"),
            (detail.GetProperty("canDecide").GetBoolean(), detail.GetProperty("owner").GetProperty("userName").GetString()));
        var audit = await api.AuditAsync(request.Id);
        Assert.Contains(("approvals.access.denied", "Denied"), audit);
        Assert.Contains(("approvals.superadmin.access", "Succeeded"), audit);
    }

    [Fact]
    public async Task A_manipulated_cursor_is_rejected()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);

        await ProblemAsync(api, "/api/approvals?cursor=AAAA", users.AnaBearer, HttpStatusCode.BadRequest, "invalid_cursor");
    }

    [Fact]
    public async Task An_ai_token_reads_nothing()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await SeedAsync(api);
        var session = await api.Host.MintAsync("oauth_client", users.Ana);

        await ProblemAsync(api, "/api/approvals", session, HttpStatusCode.Forbidden, "interactive_session_required");
    }

    [Fact]
    public async Task A_due_request_reads_as_expired_without_the_job()
    {
        var time = new AdjustableTime();
        await using var api = await ApprovalApiHost.StartAsync(fixture, time: time);
        var users = await SeedAsync(api);
        var request = await api.RequestAsync(users.Ana);
        time.Offset = TimeSpan.FromMinutes(61);
        var bearer = await LoginAsync(api.Host, "ana");

        var detail = await OkAsync(api, $"/api/approvals/{request.Id}", bearer);

        Assert.Equal(("expired", false), (detail.GetProperty("status").GetString(), detail.GetProperty("canDecide").GetBoolean()));
        Assert.Empty(Ids(await OkAsync(api, "/api/approvals?status=pending", bearer)));
        Assert.Equal([request.Id], Ids(await OkAsync(api, "/api/approvals?status=expired", bearer)));
    }
}
