using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Approvals;

#pragma warning disable CS9113 // skeleton
public sealed class ManageUserApproval(IUserRepository users, CreateUser create, DeactivateUser deactivate, ReactivateUser reactivate,
    UnlockUser unlock, UpdateUserProfile updateProfile, IAdministrationScope scope) : IApprovalOperation
{
    public string Operation => "identity.manage_user";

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
