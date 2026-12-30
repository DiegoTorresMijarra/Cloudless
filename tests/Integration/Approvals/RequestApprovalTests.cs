using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

public class RequestApprovalTests(ApprovalsDatabaseFixture fixture) : IClassFixture<ApprovalsDatabaseFixture>
{
    [Fact]
    public async Task Two_equal_requests_at_once_leave_one()
    {
        await using var database = await fixture.CreateAsync();
        var (first, second) = await RaceAsync(database, """{"x":1}""", """{"x":1.0}""", new ApprovalsSettingsSnapshot());

        var created = Assert.Single(new[] { first, second }.OfType<RequestApprovalResult.Created>());
        var existing = Assert.Single(new[] { first, second }.OfType<RequestApprovalResult.Existing>());
        Assert.Equal(created.Approval.Id, existing.Approval.Id);
        Assert.Equal(1L, await database.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task Two_different_requests_at_once_do_not_exceed_the_limit()
    {
        await using var database = await fixture.CreateAsync();
        var (first, second) = await RaceAsync(database, """{"x":1}""", """{"x":2}""",
            new ApprovalsSettingsSnapshot { MaxPendingPerUser = 1 });

        Assert.Single(new[] { first, second }.OfType<RequestApprovalResult.Created>());
        Assert.Single(new[] { first, second }.OfType<RequestApprovalResult.TooMany>());
        Assert.Equal(1L, await database.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task Three_at_once_over_an_operation_limit_of_two_leave_two()
    {
        await using var database = await fixture.CreateAsync();
        var results = await RaceAsync(database, new ApprovalsSettingsSnapshot(), new GateOperation(3, 2),
            """{"x":1}""", """{"x":2}""", """{"x":3}""");

        Assert.Equal(2, results.OfType<RequestApprovalResult.Created>().Count());
        Assert.Equal("test_too_many_pending", Assert.Single(results.OfType<RequestApprovalResult.Rejected>()).Code);
        Assert.Equal(2L, await database.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    // Both pass the checks before PrepareAsync and are released together; the first to lock then waits inside its
    // transaction until the second is blocked on the owner's lock.
    private static async Task<(RequestApprovalResult, RequestApprovalResult)> RaceAsync(ApprovalsTestDatabase database,
        string first, string second, ApprovalsSettingsSnapshot settings)
    {
        var results = await RaceAsync(database, settings, new GateOperation(2), first, second);
        return (results[0], results[1]);
    }

    private static async Task<RequestApprovalResult[]> RaceAsync(ApprovalsTestDatabase database, ApprovalsSettingsSnapshot settings,
        GateOperation operation, params string[] parameterSets)
    {
        var events = new Silent();

        async Task<RequestApprovalResult> Ask(string parameters)
        {
            await using var scope = database.Scope();
            var services = scope.ServiceProvider;
            var unitOfWork = new HoldingUnitOfWork(services.GetRequiredService<IApprovalsUnitOfWork>(), operation,
                database.WaitForBlockedBackendAsync);
            var useCase = new RequestApproval(new ApprovalOperations([operation]), services.GetRequiredService<IApprovalRepository>(),
                unitOfWork, events, events, events, new Settings(settings), services.GetRequiredService<TimeProvider>());
            var principal = new CurrentPrincipal(PrincipalType.Token, ApprovalData.Credential, ApprovalData.Owner, GlobalRole.User,
                new TokenScope([], []), null, null) { TokenKind = TokenCredentialKind.Ai };
            return await useCase.RequestAsync(principal, "test.noop", ApprovalData.Json(parameters), null, CancellationToken.None);
        }

        return await Task.WhenAll(parameterSets.Select(p => Task.Run(() => Ask(p)))).WaitAsync(TimeSpan.FromSeconds(60));
    }

    private sealed class HoldingUnitOfWork(IApprovalsUnitOfWork inner, GateOperation gate, Func<Task> blocked) : IApprovalsUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
            inner.ExecuteAsync(async token =>
            {
                var result = await work(token);
                if (gate.Prepared && Interlocked.Increment(ref gate.Inserting) == 1)
                    await blocked();
                return result;
            }, ct);
    }

    private sealed class GateOperation(int parties, int? limit = null) : IApprovalOperation
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;
        public int Inserting;

        public bool Prepared => _all.Task.IsCompleted;
        public string Operation => "test.noop";
        public int? MaxPendingPerCredential => limit;
        public string? TooManyPendingCode => "test_too_many_pending";
        public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

        public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _arrived) == parties)
                _all.SetResult();
            await _all.Task;
            return new ApprovalPreparation.Ok([Guid.NewGuid()], ApprovalData.Json("""[{"id":"n1","version":1}]"""), "Prueba");
        }

        public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => throw new NotSupportedException();

        public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class Silent : IApprovalsEventPublisher, IRequesterLabelSource, IAuditLog
    {
        public Task PublishAsync(IApprovalsEvent @event, CancellationToken ct) => Task.CompletedTask;
        public Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct) => Task.FromResult<string?>("Asistente");
        public Task RecordAsync(AuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Settings(ApprovalsSettingsSnapshot current) : IApprovalsSettings
    {
        public ApprovalsSettingsSnapshot Current => current;
    }
}
