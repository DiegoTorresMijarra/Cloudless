using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0304: approving a sensitive operation with the real proofs of Identity.</summary>
public sealed class ReauthenticationEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static async Task<string> ProofAsync(ApprovalApiHost api, string bearer, Guid target)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/auth/reauthenticate", bearer,
            body: new { password = Password, purpose = "approval", targetId = target.ToString() });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reauthProof").GetString()!;
    }

    private static async Task<(HttpStatusCode, string?, string?)> ProblemAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (response.StatusCode, body.GetProperty("code").GetString(),
            body.TryGetProperty("reason", out var reason) ? reason.GetString() : null);
    }

    private static async Task<bool> ReauthenticatedColumnAsync(ApprovalApiHost api, Guid id) => (await api.GetAsync(id)).Reauthenticated;

    private static async Task<string?> AuditedReauthenticationAsync(ApprovalApiHost api, Guid id)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"Details\"::jsonb -> 'data' ->> 'reauthenticated' FROM audit.audit_entries " +
            "WHERE \"TargetId\" = @id AND \"Action\" = 'approvals.request.approved'", connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync() as string;
    }

    [Fact]
    public async Task A_valid_proof_approves_once_and_a_wrong_one_leaves_it_pending()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        api.Probe.Sensitive = true;
        var users = await DecisionEndpointTests.SeedAsync(api);
        var first = (await api.RequestAsync(users.Ana)).Id;
        var second = (await api.RequestAsync(users.Ana, 2)).Id;
        var otherSession = await LoginAsync(api.Host, "ana");

        var detail = await (await api.SendAsync(HttpMethod.Get, $"/api/approvals/{first}", users.AnaBearer)).Content
            .ReadFromJsonAsync<JsonElement>();
        Assert.True(detail.GetProperty("requiresReauthentication").GetBoolean());
        Assert.Equal((HttpStatusCode.Forbidden, "reauthentication_required", null),
            await ProblemAsync(await api.ApproveAsync(first, users.AnaBearer)));
        Assert.Equal((HttpStatusCode.Forbidden, "reauthentication_invalid", "other_target"),
            await ProblemAsync(await api.ApproveAsync(first, users.AnaBearer, reauthProof: await ProofAsync(api, users.AnaBearer, second))));
        Assert.Equal((HttpStatusCode.Forbidden, "reauthentication_invalid", "other_session"),
            await ProblemAsync(await api.ApproveAsync(first, users.AnaBearer, reauthProof: await ProofAsync(api, otherSession, first))));
        Assert.Equal((HttpStatusCode.Forbidden, "reauthentication_invalid", "other_session"),
            await ProblemAsync(await api.ApproveAsync(first, users.AnaBearer, reauthProof: await ProofAsync(api, users.LuisBearer, first))));
        Assert.Equal(ApprovalStatus.Pending, (await api.GetAsync(first)).Status);
        Assert.Empty(api.Probe.Executions);

        var proof = await ProofAsync(api, users.AnaBearer, first);
        Assert.Equal(HttpStatusCode.OK, (await api.ApproveAsync(first, users.AnaBearer, reauthProof: proof)).StatusCode);
        Assert.True(await ReauthenticatedColumnAsync(api, first));
        Assert.Equal("true", await AuditedReauthenticationAsync(api, first));
        // The same proof never serves twice.
        Assert.Equal((HttpStatusCode.Forbidden, "reauthentication_invalid", "consumed"),
            await ProblemAsync(await api.ApproveAsync(second, users.AnaBearer, reauthProof: proof)));
        Assert.Equal(ApprovalStatus.Pending, (await api.GetAsync(second)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_deactivated_user_or_a_revoked_Session_cannot_use_the_proof(bool deactivate)
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        api.Probe.Sensitive = true;
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        var proof = await ProofAsync(api, users.AnaBearer, id);
        var hash = (await api.GetAsync(id)).ParamsHash;

        var cut = deactivate
            ? await api.SendAsync(HttpMethod.Post, $"/api/admin/users/{users.Ana}/deactivate", users.RootBearer)
            : await api.SendAsync(HttpMethod.Post, "/api/auth/logout", users.AnaBearer);
        Assert.True(cut.IsSuccessStatusCode, await cut.Content.ReadAsStringAsync());

        var response = await api.ApproveAsync(id, users.AnaBearer, paramsHash: hash, reauthProof: proof);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var stored = await api.GetAsync(id);
        // Deactivating the owner also cancels the request (approvals.md 6.5); closing the Session leaves it pending.
        var expected = deactivate ? (ApprovalStatus.Cancelled, 2, false) : (ApprovalStatus.Pending, 1, false);
        Assert.Equal(expected, (stored.Status, stored.Version, stored.Reauthenticated));
        Assert.Empty(api.Probe.Executions);
    }
}
