namespace DeviceCloud.Identity.Contracts;

/// <summary>
/// Why a credential was refused on the MCP resource (mcp.md 9), left by whoever validated it in <c>HttpContext.Items[typeof(McpRefusal)]</c>
/// for the adapter to audit. The ids are only given once the credential was proven to be theirs.
/// </summary>
public sealed record McpRefusal(string Reason, Guid? TokenId = null, Guid? UserId = null)
{
    public const string InvalidToken = "invalid_token";
    public const string TokenKindNotAllowed = "token_kind_not_allowed";
    public const string WrongAudience = "wrong_audience";
    public const string NoGrant = "no_grant";
    public const string UserInactive = "user_inactive";
}
