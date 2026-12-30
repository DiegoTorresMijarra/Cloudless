using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Approvals;

/// <summary>Skeleton of the approvable operations over ACEs (issue 0287).</summary>
public abstract class AceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases) : IApprovalOperation
{
    public abstract string Operation { get; }
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(JsonSerializer.SerializeToElement(new { }));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        _ = (storage, identity, authorization, acls, groups, useCases);
        return Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
    }
}

public sealed class SetAceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases)
    : AceApproval(storage, identity, authorization, acls, groups, useCases)
{
    public override string Operation => "authorization.set_ace";
}

public sealed class RemoveAceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases)
    : AceApproval(storage, identity, authorization, acls, groups, useCases)
{
    public override string Operation => "authorization.remove_ace";
}
