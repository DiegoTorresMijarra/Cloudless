using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Backup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0289: user management asked for by an AI, approved over the API and run by the real use cases.</summary>
public sealed class ManageUserApprovalFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_use_cases_run_as_the_approver_and_the_link_is_kept_nowhere()
    {
        var database = $"user_approvals_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var logs = new Logs();
        var ai = new BackupApprovalFlowTests.AiCredential();
        await using var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: services =>
            {
                services.AddSingleton<ILoggerProvider>(logs);
                var inner = services.Last(d => d.ServiceType == typeof(IIdentityQueries));
                services.Add(new ServiceDescriptor(typeof(IIdentityQueries), sp => ai.Over((IIdentityQueries)(
                    inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!))), inner.Lifetime));
            });
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.Admin);
        var pepe = await SeedUserAsync(host, "pepe", IdentityRole.User);
        await SeedUserAsync(host, "luis", IdentityRole.User);
        await AssignAsync(host, lucia, pepe);
        var bearer = await LoginAsync(host, "lucia");
        ai.Principal = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), lucia.Value, GlobalRole.Admin,
            new TokenScope([Guid.NewGuid()], [NodeActions.Read]), null, null) { TokenKind = TokenCredentialKind.Ai };

        await using var connection = new NpgsqlConnection(fixture.ConnectionStringFor(database));
        await connection.OpenAsync();
        async Task<object?> ScalarAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        Task<object?> AuditOfAsync(string action, Guid approvalId) => ScalarAsync($"""
            SELECT "PrincipalType" || '|' || "PrincipalId" FROM audit.audit_entries
            WHERE "Action" = '{action}' AND "Details"::jsonb -> 'data' ->> 'approvalId' = '{approvalId}'
            """);

        async Task<(Guid Id, JsonElement Approved)> ApproveAsync(object parameters)
        {
            Guid id;
            await using (var scope = host.Factory.Services.CreateAsyncScope())
            {
                var requested = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai.Principal, "identity.manage_user",
                    JsonSerializer.SerializeToElement(parameters), null, CancellationToken.None);
                id = Assert.IsType<RequestApprovalResult.Created>(requested).Approval.Id;
            }
            var detail = await ReadAsync(host, bearer, $"/api/approvals/{id}");
            var reauth = await SendAsync(host, HttpMethod.Post, "/api/auth/reauthenticate",
                new { password = IdentityHttp.Password, purpose = "approval", targetId = id.ToString() }, bearer);
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/approve")
            {
                Content = JsonContent.Create(new
                {
                    paramsHash = detail.GetProperty("paramsHash").GetString(),
                    viewHash = detail.GetProperty("viewHash").GetString(),
                    reauthProof = (await reauth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reauthProof").GetString(),
                }),
            };
            request.Headers.Authorization = new("Bearer", bearer);
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
            var response = await host.SecureClient().SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            return (id, JsonDocument.Parse(body).RootElement);
        }

        var by = $"User|{lucia.Value}";

        var created = await ApproveAsync(new { operation = "create", userName = "nuevo", displayName = "Usuario Nuevo" });
        var url = created.Approved.GetProperty("shownOnce").GetProperty("url").GetString()!;
        var secret = url[(url.IndexOf('#') + 1)..];
        Assert.True(secret.Length > 20, url);
        Assert.Equal(by, (string?)await AuditOfAsync(IdentityAuditActions.UserCreated, created.Id), ignoreCase: true);
        Assert.Equal(by, (string?)await AuditOfAsync(IdentityAuditActions.InvitationIssued, created.Id), ignoreCase: true);

        var deactivated = await ApproveAsync(new { operation = "deactivate", userName = "pepe" });
        Assert.Equal(by, (string?)await AuditOfAsync(IdentityAuditActions.UserDeactivated, deactivated.Id), ignoreCase: true);

        foreach (var (operation, userName, code) in new[]
        {
            ("deactivate", "luis", "user_not_manageable"), ("unlock", "noexiste", "user_not_found"), ("deactivate", "lucia", "cannot_deactivate_self"),
        })
        {
            var failed = await ApproveAsync(new { operation, userName });
            var seen = (await ReadAsync(host, bearer, $"/api/approvals/{failed.Id}")).GetRawText();
            Assert.Contains(code, seen);
            var stored = (string)(await ScalarAsync($"SELECT r::text FROM approvals.approval_requests r WHERE \"Id\" = '{failed.Id}'"))!;
            Assert.Contains("execution_failed", stored);
        }

        Assert.DoesNotContain(secret, (await ReadAsync(host, bearer, $"/api/approvals/{created.Id}")).GetRawText());
        Assert.DoesNotContain(logs.Messages, m => m.Contains(secret));
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand("""
            SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables
            WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        Assert.NotEmpty(tables);
        foreach (var table in tables)
            Assert.Equal((table, 0L), (table, (long)(await ScalarAsync(
                $"SELECT count(*) FROM {table} r WHERE strpos(r::text, '{secret}') > 0"))!));
    }

    private static async Task<JsonElement> ReadAsync(OidcTestHost host, string bearer, string path)
    {
        var response = await SendAsync(host, HttpMethod.Get, path, null, bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
