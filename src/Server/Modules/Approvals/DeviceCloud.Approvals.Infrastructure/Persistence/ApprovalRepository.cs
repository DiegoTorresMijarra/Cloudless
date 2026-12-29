using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Approvals.Infrastructure;

internal sealed class ApprovalRepository : IApprovalRepository
{
    public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult<ApprovalRequest?>(null);

    public Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct) =>
        Task.FromResult<ApprovalRequest?>(null);

    public Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct) => Task.FromResult(0);

    public Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct) => Task.FromResult(false);

    public Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct) => Task.FromResult(new ApprovalPage([], null));

    public Task<int> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct) => Task.FromResult(0);

    public Task<int> MarkInterruptedAsync(DateTimeOffset executingBefore, int batch, CancellationToken ct) => Task.FromResult(0);

    public Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct) => Task.FromResult(0);
}

internal sealed class ConfirmationNonceStore : IConfirmationNonceStore
{
    public Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct) => Task.FromResult(false);

    public Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct) => Task.FromResult(0);
}

internal sealed class ApprovalsUnitOfWork : IApprovalsUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}
