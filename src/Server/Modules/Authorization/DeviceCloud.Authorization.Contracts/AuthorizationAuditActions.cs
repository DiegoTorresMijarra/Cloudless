namespace DeviceCloud.Authorization.Contracts;

/// <summary>Audit actions of the Authorization module (authorization.md 8.2).</summary>
public static class AuthorizationAuditActions
{
    public const string AceSet = "authorization.ace.set";
    public const string AceRemoved = "authorization.ace.removed";
    public const string InheritanceCut = "authorization.inheritance.cut";
    public const string InheritanceRestored = "authorization.inheritance.restored";
    public const string GroupCreated = "authorization.group.created";
    public const string GroupRenamed = "authorization.group.renamed";
    public const string GroupDeleted = "authorization.group.deleted";
    public const string GroupMemberAdded = "authorization.group.member_added";
    public const string GroupMemberRemoved = "authorization.group.member_removed";
    public const string AdminAssignmentCreated = "authorization.admin_assignment.created";
    public const string AdminAssignmentRemoved = "authorization.admin_assignment.removed";

    /// <summary>An admin got access through an <c>AdminAssignment</c>; <c>Details.via</c> is <c>space</c> or <c>owner</c>.</summary>
    public const string AdminAccess = "authorization.admin.access";

    public const string SuperadminAccess = "authorization.superadmin.access";
    public const string AccessDenied = "authorization.access.denied";
    public const string AclReconciled = "authorization.acl.reconciled";
}
