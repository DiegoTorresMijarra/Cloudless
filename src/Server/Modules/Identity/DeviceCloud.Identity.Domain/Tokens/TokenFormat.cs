namespace DeviceCloud.Identity.Domain;

/// <summary>
/// Wire format of an opaque Token: <c>dc_ak_&lt;prefix&gt;_&lt;secret&gt;</c> (API key) or <c>dc_ai_&lt;prefix&gt;_&lt;secret&gt;</c> (AI token).
/// The prefix is public (12 alphanumeric characters) and the secret is 256 random bits in base64url (identity.md 6.7).
/// </summary>
public static class TokenFormat
{
    public const string ApiKeyMarker = "dc_ak_";
    public const string AiMarker = "dc_ai_";

    public static string MarkerOf(TokenKind kind) => kind == TokenKind.Ai ? AiMarker : ApiKeyMarker;

    public static string Format(TokenKind kind, TokenPrefix prefix, string secret) => $"{MarkerOf(kind)}{prefix.Value}_{secret}";

    /// <summary>Whether a bearer looks like an opaque Token (what the policy scheme looks at). It does not say that it is valid.</summary>
    public static bool HasTokenMarker(string? bearer) =>
        bearer is not null && (bearer.StartsWith(ApiKeyMarker, StringComparison.Ordinal) || bearer.StartsWith(AiMarker, StringComparison.Ordinal));

    /// <summary>Splits a token into its kind and public prefix; <c>false</c> for anything that is not shaped like a Token.</summary>
    public static bool TryParse(string? token, out TokenKind kind, out TokenPrefix prefix)
    {
        kind = default;
        prefix = default;
        if (token is null) return false;

        if (token.StartsWith(ApiKeyMarker, StringComparison.Ordinal)) kind = TokenKind.ApiKey;
        else if (token.StartsWith(AiMarker, StringComparison.Ordinal)) kind = TokenKind.Ai;
        else return false;

        var start = ApiKeyMarker.Length; // both markers have the same length
        // marker + 12 prefix characters + '_' + a non-empty secret
        if (token.Length < start + TokenPrefix.Length + 2 || token[start + TokenPrefix.Length] != '_') return false;
        try
        {
            prefix = TokenPrefix.Create(token.Substring(start, TokenPrefix.Length));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
