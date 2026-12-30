using System.Text.Json;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Client grants against PostgreSQL and the real OpenIddict: their revocation, the deactivation of their user and the startup order.</summary>
public sealed class ClientGrantRevocationFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"client_grants_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static async Task<ClientGrant> GrantAsync(OidcTestHost host, UserId user, string clientId)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var grant = ClientGrant.Create(ClientGrantId.New(), user, clientId, [Guid.NewGuid()], ["read"], ["dc.mcp"], true, 50, DateTimeOffset.UtcNow);
        Assert.True(await scope.ServiceProvider.GetRequiredService<IClientGrantRepository>().AddAsync(grant, Ct));
        return grant;
    }

    private static async Task<ClientGrant> ReadAsync(OidcTestHost host, ClientGrantId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IClientGrantRepository>().GetAsync(id, Ct))!;
    }

    /// <summary>A permanent authorization of the client as the consent leaves it: with the grant it was opened under.</summary>
    private static async Task<SessionId> SessionAsync(OidcTestHost host, UserId user, string clientId, ClientGrantId grant)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var application = (await applications.FindByClientIdAsync(clientId, Ct))!;
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application, Ct),
            Subject = user.Value.ToString(),
            Type = OpenIddictConstants.AuthorizationTypes.Permanent,
            Status = OpenIddictConstants.Statuses.Valid,
            CreationDate = DateTimeOffset.UtcNow,
        };
        descriptor.Properties["dc_grant"] = JsonSerializer.SerializeToElement(grant.Value.ToString());
        var authorization = await authorizations.CreateAsync(descriptor, Ct);
        return new SessionId(Guid.Parse((await authorizations.GetIdAsync(authorization, Ct))!));
    }

    [Fact]
    public async Task Revoking_a_grant_closes_only_its_sessions_and_remembers_that_it_was_audited()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        ClientId client;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            client = (await scope.ServiceProvider.GetRequiredService<IIdentityProvider>().RegisterClientAsync(
                new OAuthClientRegistration("Asistente", ["http://127.0.0.1/callback"], ["dc.mcp"], true), Ct)).ClientId;
        var first = await GrantAsync(host, lucia, client.Value);
        var old = await SessionAsync(host, lucia, client.Value, first.Id);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IClientGrantRepository>().RevokeAsync(first.Id, lucia, DateTimeOffset.UtcNow, Ct));
        var second = await GrantAsync(host, lucia, client.Value);
        var fresh = await SessionAsync(host, lucia, client.Value, second.Id);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<RevokeClientGrant>().ExecuteAsync(first.Id.Value, lucia, "user_revoked", null, Ct));

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var sessions = await scope.ServiceProvider.GetRequiredService<IIdentityProvider>().ListSessionsAsync(new SessionQuery { UserId = lucia }, Ct);
            var closed = Assert.Single(sessions, s => s.Id == old);
            Assert.Equal((SessionStatus.Revoked, (Guid?)first.Id.Value), (closed.Status, closed.GrantId));
            Assert.Equal(SessionStatus.Active, Assert.Single(sessions, s => s.Id == fresh).Status);
        }
        Assert.NotNull((await ReadAsync(host, first.Id)).RevocationAuditedAt);
    }

    [Fact]
    public async Task Deactivating_a_user_revokes_her_client_grants_and_reactivating_does_not_bring_them_back()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var grant = await GrantAsync(host, lucia, "cli-ia");
        var bearer = await LoginAsync(host, "root");

        var deactivated = await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia.Value}/deactivate", null, bearer);
        var revoked = await ReadAsync(host, grant.Id);
        var reactivated = await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia.Value}/reactivate", null, bearer);

        Assert.True(deactivated.IsSuccessStatusCode && reactivated.IsSuccessStatusCode);
        Assert.Equal(root, revoked.RevokedByUserId);
        Assert.Equal(revoked.RevokedAt, (await ReadAsync(host, grant.Id)).RevokedAt);
        Assert.NotNull(revoked.RevokedAt);
        Assert.NotNull(revoked.RevocationAuditedAt);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IClientGrantRepository>().GetActiveAsync(lucia, "cli-ia", Ct));
    }

    [Fact]
    public async Task The_grant_migration_starts_after_the_audit_migrations_it_writes_to()
    {
        await using var host = await StartAsync();

        var services = host.Factory.Services.GetServices<IHostedService>().Select(s => s.GetType().Name).ToList();

        Assert.Contains("ClientGrantMigrationHostedService", services);
        Assert.True(services.IndexOf("ClientGrantMigrationHostedService") > services.IndexOf("AuditMigrationHostedService"),
            string.Join(", ", services));
    }
}
