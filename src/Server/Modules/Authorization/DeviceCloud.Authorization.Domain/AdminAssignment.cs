namespace DeviceCloud.Authorization.Domain;

/// <summary>The global role of a user as the Authorization domain needs it (the domain does not see Identity).</summary>
public enum AccessRole { User = 0, Admin = 1, Superadmin = 2 }

public enum AdminTargetType { Space = 0, User = 1 }

public enum AdminAssignmentOrigin { Manual = 0, CreatedByAdmin = 1 }

/// <summary>What an <c>admin</c> manages: a Space or a user (and, dynamically, that user's Spaces; Q53).</summary>
public sealed record AdminAssignment
{
    private AdminAssignment(Guid adminUserId, AdminTargetType targetType, Guid targetId, AdminAssignmentOrigin origin,
        DateTimeOffset? assignedAt, Guid? assignedByUserId)
    {
        AssignedAt = assignedAt;
        AssignedByUserId = assignedByUserId;
        AdminUserId = adminUserId;
        TargetType = targetType;
        TargetId = targetId;
        Origin = origin;
    }

    public Guid AdminUserId { get; }
    public AdminTargetType TargetType { get; }
    public Guid TargetId { get; }
    public AdminAssignmentOrigin Origin { get; }

    /// <summary>When it was made; null means «now» for the repository, which stamps it with its clock.</summary>
    public DateTimeOffset? AssignedAt { get; }

    /// <summary>Null in the automatic assignments (<see cref="AdminAssignmentOrigin.CreatedByAdmin"/>).</summary>
    public Guid? AssignedByUserId { get; }

    /// <summary>Validates with <see cref="AdminAssignmentPolicy"/>. <paramref name="targetUserRole"/> is required when the target is a user.</summary>
    public static AdminAssignment Create(Guid adminUserId, AccessRole adminRole, AdminTargetType targetType, Guid targetId,
        AccessRole? targetUserRole, AdminAssignmentOrigin origin, DateTimeOffset? assignedAt = null, Guid? assignedByUserId = null)
    {
        AdminAssignmentPolicy.EnsureAssignable(adminRole, targetType, targetUserRole);
        return new AdminAssignment(adminUserId, targetType, targetId, origin, assignedAt, assignedByUserId);
    }
}

/// <summary>Role rules of an assignment (authorization.md 2.2); the roles arrive as parameters because the domain does not read Identity.</summary>
public static class AdminAssignmentPolicy
{
    /// <summary>The assigned admin must have role <c>admin</c> (<c>not_an_admin</c>); an assigned user, role <c>user</c> (<c>target_not_assignable</c>).</summary>
    public static void EnsureAssignable(AccessRole adminRole, AdminTargetType targetType, AccessRole? targetUserRole)
    {
        if (adminRole != AccessRole.Admin) throw new AuthorizationDomainException(AuthorizationErrorCodes.NotAnAdmin);
        if (targetType == AdminTargetType.User && targetUserRole != AccessRole.User)
            throw new AuthorizationDomainException(AuthorizationErrorCodes.TargetNotAssignable);
    }
}
