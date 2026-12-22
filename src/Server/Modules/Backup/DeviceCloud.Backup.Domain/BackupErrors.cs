namespace DeviceCloud.Backup.Domain;

/// <summary>
/// The error codes the Backup domain raises itself (backup.md sections 2.2 to 2.4). The domain does not see <c>Backup.Contracts</c>
/// (ADR-0002), so it keeps its own copy of these values.
/// </summary>
public static class BackupErrorCodes
{
    public const string InvalidSchedule = "invalid_schedule";
    public const string InvalidFilter = "invalid_filter";
    public const string InvalidName = "invalid_name";
    public const string InvalidPath = "invalid_path";
    public const string InvalidClientPath = "invalid_client_path";
    public const string SourceNameTaken = "source_name_taken";
    public const string TooManySources = "too_many_sources";
    public const string PlanNotFinished = "plan_not_finished";
    public const string RunNotActive = "run_not_active";

    /// <summary>Only the owner of the Device modifies its Jobs (issue 0104, <c>NotOwner</c>); the use case maps it to its own denial.</summary>
    public const string NotOwner = "not_owner";

    /// <summary>A transition that the phase of an active Run does not allow (for example linking before closing). Internal: never reaches HTTP.</summary>
    public const string InvalidRunTransition = "invalid_run_transition";
}

/// <summary>A violated domain rule, identified by one of <see cref="BackupErrorCodes"/>.</summary>
public class BackupDomainException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}
