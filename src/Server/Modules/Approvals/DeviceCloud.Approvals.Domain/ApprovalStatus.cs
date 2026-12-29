namespace DeviceCloud.Approvals.Domain;

/// <summary>States of an approval request (approvals.md section 2.2).</summary>
public enum ApprovalStatus
{
    Pending,
    Executing,
    Succeeded,
    Failed,
    Interrupted,
    Rejected,
    Cancelled,
    Expired,
}

/// <summary>Which kind of AI credential asked (approvals.md section 2.1).</summary>
public enum RequesterKind
{
    Token,
    ClientGrant,
}
