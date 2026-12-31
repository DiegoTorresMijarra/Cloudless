using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0290: a Job asked for by an AI, approved with the password over the API and run by the real Backup use cases.</summary>
public sealed class BackupApprovalFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task Creating_is_approved_with_the_password_and_a_changed_revision_fails_the_update()
    {
        var database = $"job_approvals_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var ai = new AiCredential();
        await using var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: services =>
            {
                var inner = services.Last(d => d.ServiceType == typeof(IIdentityQueries));
                services.Add(new ServiceDescriptor(typeof(IIdentityQueries), sp => ai.Over((IIdentityQueries)(
                    inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!))), inner.Lifetime));
            });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        Guid root;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            root = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value;
        var bearer = await LoginAsync(host, "lucia");
        var device = Guid.NewGuid();
        await host.MintAsync("device", userId: lucia, deviceId: device);
        ai.Principal = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), lucia, GlobalRole.User, new TokenScope([root], [NodeActions.Read]), null, null)
        { TokenKind = TokenCredentialKind.Ai };

        object definition = new
        {
            deviceId = device,
            name = "Fotos",
            targetFolderId = root,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid" },
        };
        var createId = await RequestAsync(host, ai.Principal, "backup.create_job", definition);
        var approved = await ApproveAsync(host, bearer, createId, password: true);
        Assert.True(approved.GetProperty("status").GetString() == "succeeded", approved.GetRawText());

        var jobs = await GetAsync(host, bearer, $"/api/backup/jobs?deviceId={device}");
        var job = Assert.Single(jobs.EnumerateArray());
        var jobId = job.GetProperty("id").GetGuid();
        Assert.Equal(createId.ToString(), await ScalarAsync(host,
            "SELECT \"Details\"::jsonb -> 'data' ->> 'approvalId' FROM audit.audit_entries WHERE \"Action\" = 'backup.job.created'"));

        var updateId = await RequestAsync(host, ai.Principal, "backup.update_job", new { jobId, revision = 1, enabled = false });
        var deleteProbe = await RequestAsync(host, ai.Principal, "backup.update_job", new { jobId, revision = 1, deleteMode = "propagate" });
        Assert.Equal("succeeded", (await ApproveAsync(host, bearer, updateId, password: true)).GetProperty("status").GetString());
        var stale = await ApproveAsync(host, bearer, deleteProbe, password: true);

        Assert.Equal("failed", stale.GetProperty("status").GetString());
        Assert.Contains("approval_target_changed", stale.GetRawText());
    }

    private static async Task<Guid> RequestAsync(OidcTestHost host, CurrentPrincipal requester, string operation, object parameters)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>()
            .RequestAsync(requester, operation, JsonSerializer.SerializeToElement(parameters), null, CancellationToken.None);
        return Assert.IsType<RequestApprovalResult.Created>(result).Approval.Id;
    }

    private static async Task<JsonElement> GetAsync(OidcTestHost host, string bearer, string path)
    {
        var response = await SendAsync(host, HttpMethod.Get, path, null, bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> ApproveAsync(OidcTestHost host, string bearer, Guid id, bool password)
    {
        var detail = await GetAsync(host, bearer, $"/api/approvals/{id}");
        string? proof = null;
        if (password)
        {
            var reauth = await SendAsync(host, HttpMethod.Post, "/api/auth/reauthenticate",
                new { password = IdentityHttp.Password, purpose = "approval", targetId = id.ToString() }, bearer);
            Assert.True(reauth.IsSuccessStatusCode, await reauth.Content.ReadAsStringAsync());
            proof = (await reauth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reauthProof").GetString();
        }
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/approve")
        {
            Content = JsonContent.Create(new
            {
                paramsHash = detail.GetProperty("paramsHash").GetString(),
                viewHash = detail.GetProperty("viewHash").GetString(),
                reauthProof = proof,
            }),
        };
        request.Headers.Authorization = new("Bearer", bearer);
        Assert.True(request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        var response = await host.SecureClient().SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await GetAsync(host, bearer, $"/api/approvals/{id}");
    }

    private static async Task<string?> ScalarAsync(OidcTestHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Factory.Services
            .GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>Identity does not resolve AI grants yet: the credential of the test request is taken as alive.</summary>
    internal sealed class AiCredential
    {
        public CurrentPrincipal? Principal { get; set; }

        public IIdentityQueries Over(IIdentityQueries inner)
        {
            var proxy = System.Reflection.DispatchProxy.Create<IIdentityQueries, Proxy>();
            ((Proxy)(object)proxy).Target = (this, inner);
            return proxy;
        }
    }

    public class Proxy : System.Reflection.DispatchProxy
    {
        internal (object Credential, IIdentityQueries Inner) Target;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IIdentityQueries.GetAiCredentialPrincipalAsync)
                ? Task.FromResult(((AiCredential)Target.Credential).Principal)
                : method.Invoke(Target.Inner, args);
    }
}
