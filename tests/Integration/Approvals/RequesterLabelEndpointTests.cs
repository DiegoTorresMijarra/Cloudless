using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Contracts.GlobalRole;
using TokenScope = DeviceCloud.Identity.Contracts.TokenScope;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0271: whoever approves reads which Token asked, with the name it had when it asked.</summary>
public sealed class RequesterLabelEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_list_and_the_detail_name_the_Token_that_asked_also_after_it_changes_or_disappears()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var token = TokenId.New();
        Guid approval;
        await using (var scope = api.Host.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(Token.Issue(token, new UserId(users.Ana), TokenKind.Ai,
                "Asistente de casa", TokenPrefix.Create("abcd12345678"), SecretHash.FromBytes(new byte[SecretHash.ByteLength]),
                DeviceCloud.Identity.Domain.TokenScope.Create([FolderOperation.Node], ["read"]), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30),
                TimeSpan.FromDays(365)), CancellationToken.None);
            var requester = new CurrentPrincipal(PrincipalType.Token, token.Value, users.Ana, GlobalRole.User,
                new TokenScope([FolderOperation.Node], []), null, null) { TokenKind = TokenCredentialKind.Ai };
            var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(requester, "test.noop",
                FolderOperation.Json("""{"number":1}"""), null, CancellationToken.None);
            approval = Assert.IsType<RequestApprovalResult.Created>(result).Approval.Id;
        }

        await AssertNamedAsync(api, users.AnaBearer, approval);

        foreach (var change in new[]
                 {
                     "UPDATE identity.tokens SET \"Name\" = 'Otro nombre', \"RevokedAt\" = now() WHERE \"Id\" = @id",
                     "DELETE FROM identity.tokens WHERE \"Id\" = @id",
                 })
        {
            await using var connection = new NpgsqlConnection(api.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(change, connection);
            command.Parameters.AddWithValue("id", token.Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());

            await AssertNamedAsync(api, users.AnaBearer, approval);
        }
    }

    private static async Task AssertNamedAsync(ApprovalApiHost api, string bearer, Guid approval)
    {
        var list = await (await api.SendAsync(HttpMethod.Get, "/api/approvals", bearer)).Content.ReadFromJsonAsync<JsonElement>();
        var detail = await (await api.SendAsync(HttpMethod.Get, $"/api/approvals/{approval}", bearer)).Content.ReadFromJsonAsync<JsonElement>();

        foreach (var requester in new[] { list.GetProperty("items")[0].GetProperty("requester"), detail.GetProperty("requester") })
            Assert.Equal(("token", "Asistente de casa"), (requester.GetProperty("kind").GetString(), requester.GetProperty("label").GetString()));
    }
}
