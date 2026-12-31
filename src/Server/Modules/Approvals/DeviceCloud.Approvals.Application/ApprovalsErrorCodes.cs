using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Approvals.Application;

/// <summary>The codes of the use cases, for the inbound adapters, which do not see the domain.</summary>
public static class ApprovalsErrorCodes
{
    public const string NotPending = ApprovalErrorCodes.NotPending;
    public const string Expired = ApprovalErrorCodes.Expired;
    public const string NotFound = ApprovalErrorCodes.NotFound;
    public const string OwnerOnly = ApprovalErrorCodes.OwnerOnly;
    public const string ParamsMismatch = ApprovalErrorCodes.ParamsMismatch;
    public const string Stale = ApprovalErrorCodes.Stale;
    public const string VersionMismatch = ApprovalErrorCodes.VersionMismatch;
    public const string VersionRequired = ApprovalErrorCodes.VersionRequired;
    public const string InteractiveSessionRequired = ApprovalErrorCodes.InteractiveSessionRequired;
    public const string SuperadminRequired = ApprovalErrorCodes.SuperadminRequired;
    public const string InvalidQuery = ApprovalErrorCodes.InvalidQuery;
    public const string InvalidCursor = ApprovalErrorCodes.InvalidCursor;
    public const string ReauthenticationRequired = "reauthentication_required";
    public const string ReauthenticationInvalid = "reauthentication_invalid";
}
