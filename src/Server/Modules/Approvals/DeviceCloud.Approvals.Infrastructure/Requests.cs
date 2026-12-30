using DeviceCloud.Approvals.Infrastructure.Settings;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Approvals.Infrastructure;

internal sealed class IdentityRequesterLabels(IIdentityQueries identity) : IRequesterLabelSource
{
    public Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct) => identity.GetAiCredentialLabelAsync(credential, ct);
}

/// <summary>Stops the start when two operations share a name.</summary>
internal sealed class ApprovalOperationsStartupCheck(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ApprovalOperations>();
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class ApprovalExecutionScopes(IServiceScopeFactory scopes) : IApprovalExecutionScopes
{
    public IApprovalExecutionScope Create() => new Scope(scopes.CreateAsyncScope());

    private sealed class Scope(AsyncServiceScope scope) : IApprovalExecutionScope
    {
        public ApprovalExecutor Executor => scope.ServiceProvider.GetRequiredService<ApprovalExecutor>();

        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}

/// <summary>
/// A shutdown waits for the running executions within the time the Host gives it. What does not end stays <c>Executing</c>
/// and the next start marks it <c>Interrupted</c>.
/// </summary>
internal sealed class RunningExecutionsDrain(RunningExecutions running) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => running.DrainAsync(cancellationToken);
}

public static class ApprovalsUseCases
{
    /// <summary>The use cases; they need the persistence of the module and the audit log.</summary>
    public static IServiceCollection AddApprovalsUseCases(this IServiceCollection services)
    {
        services.TryAddScoped<IRequesterLabelSource, IdentityRequesterLabels>();
        services.AddScoped<RequestApproval>();
        services.AddScoped<IApprovalsFacade, ApprovalsFacade>();
        services.AddScoped<Confirmations>();
        services.TryAddSingleton<IConfirmationProtector, DataProtectionConfirmations>();
        services.AddSingleton<IConfirmationSettings, ConfirmationSettings>();
        services.TryAddSingleton<IExecutionLog, LoggerExecutionLog>();
        services.AddScoped<ApprovalExecutor>();
        services.AddSingleton<IApprovalExecutionScopes, ApprovalExecutionScopes>();
        services.AddSingleton<RunningExecutions>();
        services.AddHostedService<RunningExecutionsDrain>();
        services.AddScoped<IApprovalExecutor, DetachedApprovalExecutor>();
        services.AddScoped<ApproveRequest>();
        services.AddScoped<RejectRequest>();
        services.AddScoped<GetApprovalForRequester>();
        services.AddScoped<CancelApproval>();
        services.AddScoped<AcknowledgeApprovalNotice>();
        services.AddScoped<ListApprovals>();
        services.AddScoped<GetApprovalSummaryCount>();
        services.AddScoped<GetApproval>();
        services.TryAddSingleton<IApprovalCursorProtector, DataProtectionApprovalCursors>();
        services.AddSingleton(new ApprovalsInstance(Guid.CreateVersion7()));
        services.AddScoped<ExpireApprovals>();
        services.AddScoped<MarkInterruptedApprovals>();
        services.AddScoped<CancelPendingRequests>();
        services.AddScoped<CancelApprovalsOfInactiveCredentials>();
        services.AddScoped<PurgeApprovals>();
        services.AddScoped<PurgeConfirmationNonces>();
        services.AddScoped<IIdentityEventHandler<TokenRevoked>, RevokedRequesterHandlers>();
        services.AddScoped<IIdentityEventHandler<ClientGrantRevoked>, RevokedRequesterHandlers>();
        services.AddScoped<IIdentityEventHandler<OAuthClientDisabled>, RevokedRequesterHandlers>();
        services.AddScoped<IIdentityEventHandler<UserDeactivated>, RevokedRequesterHandlers>();
        return services;
    }
}

internal sealed class LoggerExecutionLog(ILogger<LoggerExecutionLog> logger) : IExecutionLog
{
    public void Warn(Guid approvalId, string operation, string problem, string? errorType = null) =>
        logger.LogWarning("Approval {ApprovalId} ({Operation}): {Problem} {ErrorType}", approvalId, operation, problem, errorType);
}
