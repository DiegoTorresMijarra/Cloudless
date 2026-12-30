namespace DeviceCloud.Mcp;

/// <summary>Error codes of the adapter itself (the use cases bring their own).</summary>
public static class McpErrorCodes
{
    /// <summary>Temporary: a tool of the catalog that no issue has implemented yet.</summary>
    public const string NotImplemented = "not_implemented";

    public const string InvalidArguments = "invalid_arguments";

    public const string InternalError = "internal_error";

    public const string RateLimited = "rate_limited";

    public const string Busy = "busy";

    public const string Timeout = "timeout";

    /// <summary>A <c>requestState</c> that does not confirm this very call (mcp.md 5.2).</summary>
    public const string ConfirmationInvalid = "confirmation_invalid";
}
