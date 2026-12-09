namespace DeviceCloud.Authorization.Domain;

/// <summary>
/// The error codes the Authorization domain raises itself (authorization.md 2.2). The domain does not see <c>Authorization.Contracts</c>
/// (ADR-0002), so it keeps its own copy of these values.
/// </summary>
public static class AuthorizationErrorCodes
{
    public const string InvalidAction = "invalid_action";
    public const string EmptyAce = "empty_ace";
    public const string ConflictingFlags = "conflicting_flags";
    public const string AceNotFound = "ace_not_found";
    public const string AclTooLarge = "acl_too_large";
    public const string NotAFolder = "not_a_folder";
    public const string InheritanceNotApplicable = "inheritance_not_applicable";
    public const string InvalidGroupName = "invalid_group_name";
    public const string NotAnAdmin = "not_an_admin";
    public const string TargetNotAssignable = "target_not_assignable";
    public const string GroupNameTaken = "group_name_taken";
}

/// <summary>A violated domain rule, identified by one of <see cref="AuthorizationErrorCodes"/>.</summary>
public class AuthorizationDomainException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}
