using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Jobs.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0274: the jobs and event handlers in the real Host.</summary>
public sealed class MaintenanceTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static T Job<T>(ApprovalApiHost api) => Assert.Single(api.Host.Factory.Services.GetServices<IHostedService>().OfType<T>());

    private static async Task ExecutingAsync(ApprovalApiHost api, Guid id, Guid instance, TimeSpan age)
    {
        var request = await api.GetAsync(id);
        var transition = request.Approve(request.OwnerUserId, Guid.NewGuid(), instance, false, DateTimeOffset.UtcNow - age);
        await using var scope = api.Host.Factory.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IApprovalRepository>()
            .TryTransitionAsync(id, 1, transition, CancellationToken.None));
    }

    private static async Task<IReadOnlyList<string>> AuditCountsAsync(ApprovalApiHost api, string action)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Details\"->'data'->>'count' FROM audit.audit_entries WHERE \"Action\" = @action", connection);
        command.Parameters.AddWithValue("action", action);
        await using var reader = await command.ExecuteReaderAsync();
        var counts = new List<string>();
        while (await reader.ReadAsync())
            counts.Add(reader.GetString(0));
        return counts;
    }

    [Fact]
    public async Task A_restart_interrupts_what_the_previous_process_was_executing()
    {
        await using var before = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(before);
        var id = (await before.RequestAsync(users.Ana)).Id;
        await ExecutingAsync(before, id, Guid.NewGuid(), TimeSpan.FromMinutes(1));

        await using var after = await ApprovalApiHost.StartAsync(fixture, restartOver: before.Database);

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!limit.IsCancellationRequested && (await AuditCountsAsync(after, "approvals.request.interrupted")).Count == 0)
            await Task.Delay(50); // polls the database; the condition is what is stored, not a guess of time
        Assert.Equal(["1"], await AuditCountsAsync(after, "approvals.request.interrupted"));
        Assert.Equal(ApprovalStatus.Interrupted, (await after.GetAsync(id)).Status);
    }

    [Fact]
    public async Task A_pass_does_not_interrupt_an_execution_that_is_still_within_the_limit()
    {
        var executor = new BlockingExecutor();
        await using var api = await ApprovalApiHost.StartAsync(fixture, executor: false,
            configure: services => services.AddSingleton<IApprovalExecutor>(executor));
        var users = await DecisionEndpointTests.SeedAsync(api);
        var running = (await api.RequestAsync(users.Ana)).Id;
        var stale = (await api.RequestAsync(users.Ana, 2)).Id;
        await ExecutingAsync(api, stale, api.Host.Factory.Services.GetRequiredService<ApprovalsInstance>().Id, TimeSpan.FromMinutes(11));
        var approval = api.ApproveAsync(running, users.AnaBearer);
        await executor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await Job<MarkInterruptedApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);

        var statuses = ((await api.GetAsync(running)).Status, (await api.GetAsync(stale)).Status);
        executor.Release.SetResult();
        (await approval).EnsureSuccessStatusCode();
        Assert.Equal((ApprovalStatus.Executing, ApprovalStatus.Interrupted), statuses);
    }

    /// <summary>For instance an old process that was still approving when the new one had done its startup pass.</summary>
    [Fact]
    public async Task The_periodic_pass_interrupts_a_stale_execution_of_any_instance()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        await ExecutingAsync(api, id, Guid.CreateVersion7(), TimeSpan.FromMinutes(11));

        await Job<MarkInterruptedApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);

        Assert.Equal(ApprovalStatus.Interrupted, (await api.GetAsync(id)).Status);
    }

    [Fact]
    public async Task The_reconciliation_covers_a_revocation_whose_event_was_lost_and_due_requests_expire()
    {
        var time = new AdjustableTime();
        await using var api = await ApprovalApiHost.StartAsync(fixture, time: time);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var expiring = (await api.RequestAsync(users.Ana)).Id;
        time.Offset = TimeSpan.FromMinutes(61);
        await Job<ExpireApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);
        Assert.Equal(ApprovalStatus.Expired, (await api.GetAsync(expiring)).Status);
        // The requester of the tests is a Token that Identity does not know.
        var revoked = (await api.RequestAsync(users.Ana, 2)).Id;

        await Job<CancelInactiveCredentialsJobService>(api).RunOnceAsync(CancellationToken.None);
        await Job<CancelInactiveCredentialsJobService>(api).RunOnceAsync(CancellationToken.None);
        await Job<PurgeApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);

        var cancelled = await api.GetAsync(revoked);
        Assert.Equal((ApprovalStatus.Cancelled, "requester_revoked"), (cancelled.Status, cancelled.FailureCode));
        Assert.Equal(["1"], await AuditCountsAsync(api, "approvals.request.cancelled"));
        Assert.Equal(["1"], await AuditCountsAsync(api, "approvals.request.expired"));
    }

    [Fact]
    public async Task The_events_of_Identity_reach_the_module()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        var request = await api.GetAsync(id);
        await using var scope = api.Host.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        Assert.NotEmpty(services.GetServices<IIdentityEventHandler<ClientGrantRevoked>>());
        Assert.NotEmpty(services.GetServices<IIdentityEventHandler<OAuthClientDisabled>>());
        Assert.Contains(services.GetServices<IIdentityEventHandler<UserDeactivated>>(), x => x.GetType().Namespace!.StartsWith("DeviceCloud.Approvals"));
        var handlers = services.GetServices<IIdentityEventHandler<TokenRevoked>>().ToList();
        Assert.NotEmpty(handlers);
        foreach (var handler in handlers)
            await handler.HandleAsync(new TokenRevoked(request.RequesterCredentialId, users.Ana), CancellationToken.None);

        Assert.Equal(ApprovalStatus.Cancelled, (await api.GetAsync(id)).Status);
    }

    private sealed class BlockingExecutor : IApprovalExecutor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, System.Text.Json.JsonElement? shown, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            return new ApprovalOutcome(ApprovalStatus.Succeeded);
        }
    }
}
