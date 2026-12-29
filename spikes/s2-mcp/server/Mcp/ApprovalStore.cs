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

    /// <summary>Canonical hash of the operation, to reuse an open request instead of piling them up.</summary>
    public string ParamsHash { get; init; } = "";

    /// <summary>Confirmation token handed to the requester; never shown to the approver.</summary>
    public string? Token { get; init; }

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
}

/// <summary>Approval requests in memory: restarting the spike forgets them. Production persists them.</summary>
public sealed class ApprovalStore(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Approval> approvals = new();

    public static string OwnerOf(ClaimsPrincipal? user) =>
        $"{user?.FindFirst(Claims.ClientId)?.Value}|{user?.FindFirst(Claims.Subject)?.Value}";

    public IReadOnlyList<Approval> All => [.. approvals.Values];

    public Approval Create(string owner, string paramsHash = "", string text = "", Func<string, string>? issueToken = null)
    {
        var now = clock.GetUtcNow();
        var id = Guid.NewGuid().ToString("N");
        var approval = new Approval(id, owner, ApprovalState.Pending, now, now)
        {
            ParamsHash = paramsHash,
            Text = text,
            Token = issueToken?.Invoke(id),
        };
        approvals[approval.Id] = approval;
        return approval;
    }

    public Approval? Find(string id, string owner) =>
        approvals.TryGetValue(id, out var approval) && approval.Owner == owner ? approval : null;

    public Approval? Find(string id) => approvals.GetValueOrDefault(id);

    /// <summary>The unexpired request of the same credential and operation that has not been resolved yet.</summary>
    public Approval? FindOpen(string owner, string paramsHash) => approvals.Values.FirstOrDefault(approval =>
        approval.Owner == owner && approval.ParamsHash == paramsHash
        && approval.State is ApprovalState.Pending or ApprovalState.Approved && !IsExpired(approval));

    public bool IsExpired(Approval approval) => clock.GetUtcNow() > approval.CreatedAt + Approval.Lifetime;

    public bool TryDecide(Approval approval, bool approve) => !IsExpired(approval) && Move(
        approval, ApprovalState.Pending, approve ? ApprovalState.Approved : ApprovalState.Rejected);

    public bool TryExecute(Approval approval) => Move(approval, ApprovalState.Approved, ApprovalState.Executed);

    public bool TryCancel(Approval approval) => Move(approval, ApprovalState.Pending, ApprovalState.Cancelled);

    private bool Move(Approval approval, ApprovalState from, ApprovalState to) => approval.State == from
        && approvals.TryUpdate(approval.Id, approval with { State = to, UpdatedAt = clock.GetUtcNow() }, approval);
}
