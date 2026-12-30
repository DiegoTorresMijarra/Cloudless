using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0300 over HTTP and PostgreSQL, with the real executor and a test operation.</summary>
public sealed class ExecutionEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Secret = "zz-shown-once-7f3a";

    [Fact]
    public async Task The_secret_is_answered_once_and_the_operation_is_audited_with_the_approval()
    {
        var logs = new CapturedLogs();
        var operation = new ProbedOperation();
        await using var api = await StartAsync(operation, logs, TimeSpan.FromMinutes(2));
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        var response = await api.ApproveAsync(id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains(Secret, await response.Content.ReadAsStringAsync());
        Assert.Equal(ApprovalStatus.Succeeded, (await api.GetAsync(id)).Status);
        var detail = await api.SendAsync(HttpMethod.Get, $"/api/v1/approvals/{id}", users.AnaBearer);
        Assert.DoesNotContain(Secret, await detail.Content.ReadAsStringAsync());
        Assert.Equal(1, await CountAsync(api, $"""
            SELECT count(*) FROM audit.audit_entries WHERE "Action" = 'test.operation.ran' AND "Details"::text LIKE '%{id}%'
            """));
        Assert.Equal(1, await CountAsync(api, $"""
            SELECT count(*) FROM audit.audit_entries WHERE "Action" = 'approvals.request.executed'
            """));
        Assert.Equal(0, await CountAsync(api, $"""
            SELECT count(*) FROM audit.audit_entries WHERE "Details"::text LIKE '%{Secret}%'
            """));
        Assert.Equal(0, await CountAsync(api, $"""
            SELECT count(*) FROM approvals.approval_requests r WHERE r::text LIKE '%{Secret}%'
            """));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(Secret));
    }

    [Fact]
    public async Task The_execution_timeout_cancels_the_operation_and_its_transaction_is_rolled_back()
    {
        var operation = new ProbedOperation { Delay = TimeSpan.FromSeconds(3) };
        await using var api = await StartAsync(operation, new CapturedLogs(), TimeSpan.FromSeconds(1));
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        await CountAsync(api, "CREATE TABLE public.probe (id int); SELECT 0");
        operation.ConnectionString = api.ConnectionString;

        var response = await api.ApproveAsync(id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await api.GetAsync(id);
        Assert.Equal((ApprovalStatus.Failed, "timeout"), (stored.Status, stored.FailureCode));
        Assert.Equal(0, await CountAsync(api, """
            SELECT count(*) FROM public.probe
            """));
        Assert.Equal(1, await CountAsync(api, """
            SELECT count(*) FROM audit.audit_entries WHERE "Action" = 'approvals.request.failed'
            """));
    }

    [Fact]
    public async Task A_result_that_arrives_after_the_response_is_recorded_from_its_own_scope()
    {
        var operation = new ProbedOperation
        {
            Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        await using var api = await StartAsync(operation, new CapturedLogs(), TimeSpan.FromMilliseconds(500));
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;

        var response = await api.ApproveAsync(id, users.AnaBearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ApprovalStatus.Executing, (await api.GetAsync(id)).Status);
        operation.Release.SetResult();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (await CountAsync(api, """
            SELECT count(*) FROM audit.audit_entries WHERE "Action" = 'approvals.request.executed'
            """) == 0)
        {
            Assert.False(limit.IsCancellationRequested, "The late result was never recorded.");
            await Task.Delay(50); // polls the database; the condition is what is stored, not a guess of time
        }

        Assert.Equal(ApprovalStatus.Succeeded, (await api.GetAsync(id)).Status);
    }

    private Task<ApprovalApiHost> StartAsync(ProbedOperation operation, CapturedLogs logs, TimeSpan timeout) =>
        ApprovalApiHost.StartAsync(fixture, executor: false, configure: services =>
        {
            services.RemoveAll<IApprovalOperation>();
            services.AddScoped<IApprovalOperation>(sp => new ProbedOperationAdapter(
                operation, sp.GetRequiredService<IAuditLog>()));
            services.AddSingleton<IApprovalsSettings>(new FixedSettings(new() { ExecutionTimeout = timeout }));
            var inner = services.Last(d => d.ServiceType == typeof(IIdentityQueries));
            services.Add(new ServiceDescriptor(typeof(IIdentityQueries), sp => new AnyCredential((IIdentityQueries)(
                inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!))),
                inner.Lifetime));
            services.AddSingleton<ILoggerProvider>(logs);
        });

    private static async Task<long> CountAsync(ApprovalApiHost api, string sql)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private sealed class FixedSettings(ApprovalsSettingsSnapshot current) : IApprovalsSettings
    {
        public ApprovalsSettingsSnapshot Current => current;
    }

    private sealed class ProbedOperation
    {
        public TimeSpan Delay { get; set; }
        public string? ConnectionString { get; set; }
        /// <summary>Held until set, whatever the token says.</summary>
        public TaskCompletionSource? Release { get; set; }
    }

    private sealed class ProbedOperationAdapter(ProbedOperation probe, IAuditLog audit) : IApprovalOperation
    {
        private readonly FolderOperation _folder = new(new ApprovalProbe());

        public string Operation => "test.noop";
        public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

        public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
            _folder.PrepareAsync(requester, parameters, ct);

        public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            _folder.DescribeAsync(approver, parameters, ct);

        public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) =>
            Task.FromResult(FolderOperation.Json($$"""[{"id":"{{FolderOperation.Node}}","version":1}]"""));

        public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
        {
            await audit.RecordAsync(new AuditRecord(DateTimeOffset.UtcNow, AuditPrincipal.User(approver.UserId), "test.operation.ran",
                AuditOutcome.Succeeded, null, null, new Dictionary<string, string>(), null), ct);
            if (probe.ConnectionString is { } connectionString)
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(ct);
                await using var transaction = await connection.BeginTransactionAsync(ct);
                await using var insert = new NpgsqlCommand("INSERT INTO public.probe VALUES (1)", connection, transaction);
                await insert.ExecuteNonQueryAsync(ct);
                await Task.Delay(probe.Delay, ct);
                await transaction.CommitAsync(ct);
            }

            if (probe.Release is { } release) await release.Task;
            return new ApprovalExecution.Succeeded(FolderOperation.Json("""{"id":"x"}"""),
                FolderOperation.Json($$"""{"secret":"{{Secret}}"}"""));
        }
    }

    /// <summary>Identity does not resolve AI grants yet: the credential of the test request is taken as alive.</summary>
    private sealed class AnyCredential(IIdentityQueries inner) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            inner.GetAiCredentialLabelAsync(credential, ct);

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) =>
            Task.FromResult<CurrentPrincipal?>(new CurrentPrincipal(PrincipalType.Token, credential.Id, Guid.NewGuid(), GlobalRole.User,
                null, null, null));

        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => inner.GetUserSummaryAsync(userId, ct);
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => inner.IsUserActiveAsync(userId, ct);
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => inner.IsSessionActiveAsync(sessionId, ct);
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => inner.GetDeviceOwnerAsync(deviceId, ct);
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => inner.GetDeviceSummaryAsync(deviceId, ct);
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => inner.ListUsersAsync(filter, ct);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => inner.ListActiveDevicesAsync(skip, take, ct);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => inner.ListAllDevicesAsync(skip, take, ct);
    }

    private sealed class CapturedLogs : ILoggerProvider, ILogger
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
