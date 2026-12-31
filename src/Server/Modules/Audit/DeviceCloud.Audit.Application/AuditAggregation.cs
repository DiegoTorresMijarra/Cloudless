using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>Aggregation key (hex SHA-256) and start of the window an entry falls in.</summary>
public sealed record AggregationSlot(string Key, DateTimeOffset WindowStart);

/// <summary>
/// Closed list of aggregated actions and the key/window computation (authorization.md 8.3). Denials and privileged accesses repeat a lot
/// and say little each time; everything else (failed logins, mutations, Versions: Q43) is always one entry per event.
/// </summary>
public static class AuditAggregation
{
    private const string AdminAccess = "authorization.admin.access";
    private const string ContentRead = "backup.restore.content_read";
    private const string ProofRejected = "identity.reauthentication.proof_rejected";
    private const string McpAccessDenied = "mcp.access.denied";
    private const string McpRateLimited = "mcp.rate_limited";
    private const string McpConfirmationRejected = "mcp.confirmation.rejected";
    private const char Separator = '\u001f';

    private static readonly HashSet<string> Denials = new(StringComparer.Ordinal)
    {
        // Anyone can fail to authenticate as a client, with any client id.
        "identity.oauth_client.authentication_failed",
        "identity.access.denied", "storage.access.denied", "authorization.access.denied",
        // E4 (backup.md 8.2, ingest.md 7.4): literals, because Audit does not reference Backup.Contracts or Ingest.Contracts.
        "backup.access.denied", "ingest.access.denied", "ingest.upload.hash_mismatch", "ingest.upload.metadata_mismatch",
        // E5 (settings.md 8).
        "settings.access.denied",
        // E8 (identity.md 15.10).
        ProofRejected,
        // E8 (mcp.md 9).
        McpAccessDenied,
        McpRateLimited,
        McpConfirmationRejected,
    };

    private static readonly HashSet<string> PrivilegedAccesses = new(StringComparer.Ordinal)
    {
        "storage.superadmin.access", "authorization.superadmin.access", AdminAccess,
        // E6 (issue 0185, authorization.md 8.3).
        ContentRead,
    };

    /// <summary>
    /// Whether the <c>count</c> and <c>bytes</c> details of an aggregated entry of this action add up over its window; the details of the
    /// other aggregated actions are those of its first record.
    /// </summary>
    public static bool SumsCounters(string action) => action == ContentRead;

    /// <summary>The slot of the record, or null if its action is not in the closed list.</summary>
    public static AggregationSlot? TryCompute(AuditRecord record, AuditAggregationSettings settings)
    {
        var window = Denials.Contains(record.Action) ? settings.DenialWindow
            : PrivilegedAccesses.Contains(record.Action) ? settings.PrivilegedAccessWindow
            : (TimeSpan?)null;
        if (window is not { } size || size <= TimeSpan.Zero) return null;

        // (Action, PrincipalType, PrincipalId, NodeId, TargetId, SourceAddress, the details below); viaUserId stays out of the key (Q53).
        // The details that do split entries: how an admin got in, why a proof or an MCP credential was rejected
        // (identity.md 15.10, mcp.md 9), which limit of /mcp was exceeded and which tool had its confirmation rejected and why.
        string[] details = record.Action switch
        {
            AdminAccess => ["via"], ProofRejected or McpAccessDenied => ["reason"], McpRateLimited => ["limit"],
            McpConfirmationRejected => ["tool", "reason"], _ => [],
        };
        var via = string.Join(Separator, details.Select(d => record.Details.TryGetValue(d, out var v) ? v : ""));
        var parts = new[]
        {
            record.Action, record.Principal.Type.ToString(), record.Principal.Id?.ToString("N") ?? "", record.NodeId?.ToString("N") ?? "",
            record.TargetId?.ToString("N") ?? "", record.SourceAddress ?? "", via,
        };
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(Separator, parts))));

        var sinceEpoch = record.At.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var floored = Math.DivRem(sinceEpoch, size.Ticks, out var rest) * size.Ticks;
        if (rest < 0) floored -= size.Ticks;
        return new AggregationSlot(key, new DateTimeOffset(DateTimeOffset.UnixEpoch.UtcTicks + floored, TimeSpan.Zero));
    }
}
