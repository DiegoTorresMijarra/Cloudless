namespace DeviceCloud.Ingest.Domain;

public enum UploadKind { Backup, Interactive }

public enum UploadState { Waiting, Ready, Receiving, Received, Finalizing, PendingRetry, Committed, HashMismatch, Failed, Cancelled }

public enum UploadResult { Created, Unchanged, Superseded }

/// <summary>Outcome of a state transition: a rejected one leaves the upload unchanged.</summary>
public enum Transition { Applied, Rejected }

/// <summary>What the inactivity expiry did to an upload (ingest.md 6.7).</summary>
public enum InactivityOutcome { None, ReturnedToReady, Failed }

/// <summary>Ownership check: another Device never learns that the upload exists, so there is no "not owned".</summary>
public enum OwnerCheck { Owned, NotFound }

public enum CreateResourceOutcome { Created, NotReady, InProgress, Gone }

public enum CancelOutcome { Cancelled, CancelRequested, NoChange }

/// <summary>Step 4 of the finalization (ingest.md 6.4): re-read the upload with the token before creating the Version.</summary>
public enum PreCommitCheck { Proceed, Cancelled, LeaseLost }

/// <summary>The closed catalogue of <c>FailureCode</c>: the codes of <c>UploadFailed</c> plus the transient causes of <c>PendingRetry</c>.</summary>
public static class UploadFailureCodes
{
    public const string HashMismatch = "hash_mismatch";
    public const string QuotaExceeded = "quota_exceeded";
    public const string NameConflict = "name_conflict";
    public const string NodeInTrash = "node_in_trash";
    public const string Denied = "denied";
    public const string SizeMismatch = "size_mismatch";
    public const string DeviceNotActive = "device_not_active";
    public const string FinalizeTimeout = "finalize_timeout";
    public const string BlobUnavailable = "blob_unavailable";
    public const string StorageBusy = "storage_busy";
}

/// <summary>Reasons the module itself gives to a cancellation (ingest.md 6.7, 7.3). Backup supplies its own for the rest.</summary>
public static class CancelReasons
{
    public const string GrantExpired = "grant_expired";
    public const string UserCancelled = "user_cancelled";
    public const string ServerRestored = "server_restored";
    public const string DeviceNotActive = "device_not_active";
}
