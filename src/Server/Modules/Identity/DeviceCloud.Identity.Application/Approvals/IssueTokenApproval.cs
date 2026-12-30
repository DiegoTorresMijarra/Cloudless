using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Identity.Application.Approvals;

/// <summary>Issue 0288: <c>identity.issue_token</c>, the Token an AI asks for and only the approver gets the secret of.</summary>
public sealed class IssueTokenApproval(IssueToken issue, ISecretGenerator secrets, IIdentitySettings settings,
    IAuthorizationService authorization, IStorageQueries storage, TimeProvider clock) : IApprovalOperation
{
    // skeleton: the dependencies are used by the implementation
    private readonly object[] _dependencies = [issue, secrets, settings, authorization, storage, clock];

    public string Operation => "identity.issue_token";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(JsonSerializer.SerializeToElement(new { }));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}
