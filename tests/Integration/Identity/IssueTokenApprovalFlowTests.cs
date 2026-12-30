using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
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

/// <summary>Issue 0288: a Token asked for by an AI, approved over the API and issued by the real use case.</summary>
public sealed class IssueTokenApprovalFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_approver_gets_the_secret_once_and_it_is_kept_nowhere()
    {
        var database = $"token_approvals_{Guid.NewGuid():N}";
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
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        Guid root;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            root = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value;
        var bearer = await LoginAsync(host, "lucia");
        ai.Principal = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), lucia, GlobalRole.User, new TokenScope([root], [NodeActions.Read]), null, null)
        { TokenKind = TokenCredentialKind.Ai };

        Guid id;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var requested = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai.Principal, "identity.issue_token",
                JsonSerializer.SerializeToElement(new
                {
                    name = "galeria", scopeNodeIds = new[] { root }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(30),
                }), null, CancellationToken.None);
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

        var secret = JsonDocument.Parse(body).RootElement.GetProperty("shownOnce").GetProperty("secret").GetString()!;
        var after = (await ReadAsync(host, bearer, $"/api/approvals/{id}")).GetRawText();
        Assert.Contains("succeeded", after);
        Assert.DoesNotContain(secret, after);
        Assert.DoesNotContain(logs.Messages, m => m.Contains(secret));

        await using var connection = new NpgsqlConnection(fixture.ConnectionStringFor(database));
        await connection.OpenAsync();
        async Task<object?> ScalarAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        Assert.Equal($"User|{lucia}|{id}", (string?)await ScalarAsync($"""
            SELECT "PrincipalType" || '|' || "PrincipalId" || '|' || ("Details"::jsonb -> 'data' ->> 'approvalId')
            FROM audit.audit_entries WHERE "Action" = '{IdentityAuditActions.TokenIssued}'
            """), ignoreCase: true);

        var tables = new List<string>();
        await using (var list = new NpgsqlCommand("""
            SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables
            WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        Assert.NotEmpty(tables);
        var hex = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(secret));
        foreach (var table in tables)
            Assert.Equal((table, 0L), (table, (long)(await ScalarAsync(
                $"SELECT count(*) FROM {table} r WHERE r::text LIKE '%{secret.Replace("_", "\\_")}%' OR r::text LIKE '%{hex}%'"))!));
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
