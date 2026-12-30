using DeviceCloud.Authorization.Contracts;

namespace DeviceCloud.Authorization.Application;

public sealed partial class AuthorizationService
{
    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) =>
        Task.FromResult(new NewReadersResult([], false));
}
