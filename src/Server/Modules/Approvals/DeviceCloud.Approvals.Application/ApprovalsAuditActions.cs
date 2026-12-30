namespace DeviceCloud.Approvals.Application;

/// <summary>Audit actions of the module (approvals.md section 8).</summary>
public static class ApprovalsAuditActions
{
    public const string RequestCreated = "approvals.request.created";
    public const string RequestApproved = "approvals.request.approved";
    public const string RequestRejected = "approvals.request.rejected";
    public const string RequestExecuted = "approvals.request.executed";
    public const string RequestFailed = "approvals.request.failed";
    public const string AccessDenied = "approvals.access.denied";
    public const string SuperadminAccess = "approvals.superadmin.access";
}
