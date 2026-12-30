namespace DeviceCloud.Audit.Contracts;

/// <summary>
/// Data of the current call that every audit record written inside it carries in its <c>Details</c> (authorization.md
/// section 16.3). It flows with the asynchronous call, so it also covers what other modules write.
/// </summary>
public interface IAuditContext
{
    /// <summary>Sets one of the keys of <see cref="AuditContextKeys"/>; any other key is rejected.</summary>
    void Set(string key, string value);

    void Remove(string key);
}

public static class AuditContextKeys
{
    public const string Client = "client";
    public const string McpCallId = "mcpCallId";
    public const string ApprovalId = "approvalId";
    public const string ApprovalOperation = "approvalOperation";
    public const string RequesterKind = "requesterKind";
    public const string RequesterId = "requesterId";
}
