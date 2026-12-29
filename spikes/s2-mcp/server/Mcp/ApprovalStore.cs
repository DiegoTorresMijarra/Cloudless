using System.Collections.Concurrent;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.Mcp;

public enum ApprovalState
{
    Pending,
    Cancelled,
    Approved,
    Rejected,
    Executed,
}

public sealed record Approval(string Id, string Owner, ApprovalState State, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>What the human reads before deciding.</summary>
    public string Text { get; init; } = "";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
}

/// <summary>
/// In memory and only Pending/Cancelled: enough to observe the Tasks wire behaviour. Issue 0004 puts the
/// real persistent approval request (and the approving endpoint) behind this same type.
/// </summary>
public sealed class ApprovalStore(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Approval> approvals = new();

    public static string OwnerOf(ClaimsPrincipal? user) =>
        $"{user?.FindFirst(Claims.ClientId)?.Value}|{user?.FindFirst(Claims.Subject)?.Value}";

    public IReadOnlyList<Approval> All => [.. approvals.Values];

    public Approval Create(string owner)
    {
        var now = clock.GetUtcNow();
        var approval = new Approval(Guid.NewGuid().ToString("N"), owner, ApprovalState.Pending, now, now);
        approvals[approval.Id] = approval;
        return approval;
    }

    public Approval? Find(string id, string owner) =>
        approvals.TryGetValue(id, out var approval) && approval.Owner == owner ? approval : null;

    public bool TryCancel(Approval approval) => approval.State == ApprovalState.Pending && approvals.TryUpdate(
        approval.Id, approval with { State = ApprovalState.Cancelled, UpdatedAt = clock.GetUtcNow() }, approval);
}
