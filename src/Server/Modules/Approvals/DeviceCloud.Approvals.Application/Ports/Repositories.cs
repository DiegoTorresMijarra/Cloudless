using System.Buffers.Text;
using System.Globalization;
using System.Text;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>The position in a list of requests (newest first): the last item of the previous page.</summary>
public sealed record ApprovalCursor(bool Pending, DateTimeOffset Key, Guid Id, DateTimeOffset Snapshot)
{
    public string Encode() => Base64Url.EncodeToString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
        $"{(Pending ? 'p' : 'r')}:{Key.UtcTicks}:{Id:N}:{Snapshot.UtcTicks}")));

    public static bool TryDecode(string? value, out ApprovalCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrEmpty(value) || !Base64Url.IsValid(value))
            return false;
        var parts = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(value)).Split(':');
        if (parts.Length != 4 || parts[0] is not ("p" or "r")
            || !TryTicks(parts[1], out var key)
            || !Guid.TryParseExact(parts[2], "N", out var id)
            || !TryTicks(parts[3], out var snapshot))
            return false;
        cursor = new ApprovalCursor(parts[0] == "p", key, id, snapshot);
        return true;
    }

    private static bool TryTicks(string value, out DateTimeOffset at)
    {
        at = default;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTime.MaxValue.Ticks)
            return false;
        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}

/// <summary>Without <see cref="OwnerUserId"/> the list covers the requests of everybody: the use case decides who may ask for it.</summary>
public sealed record ApprovalQuery(Guid? OwnerUserId, ApprovalStatus? Status, ApprovalCursor? After, int Limit)
{
    /// <summary>
    /// With it, a pending request already due counts as <c>Expired</c> for the status filter, and the unfiltered list puts first the
    /// requests still pending, the one that expires sooner before. Pending requests asked by status go by expiry too.
    /// </summary>
    public DateTimeOffset? AsOf { get; init; }
}

/// <summary>The numbers of the inbox of one owner.</summary>
public sealed record ApprovalCounts(int Pending, int RejectedBySuperadmin);

/// <summary>Protects the cursor of a list so the caller cannot read or change it; it only opens for the same user and query.</summary>
public interface IApprovalCursorProtector
{
    string Protect(Guid userId, string query, string position);

    /// <summary>Null when the cursor is not one of these.</summary>
    string? Unprotect(Guid userId, string query, string cursor);
}

public sealed record ApprovalPage(IReadOnlyList<ApprovalRequest> Items, string? NextCursor);

/// <summary>A request changed by a periodic job or an event handler: what its event needs.</summary>
public sealed record ApprovalRef(Guid Id, Guid OwnerUserId);

/// <summary>A credential that has pending requests.</summary>
public sealed record PendingRequester(RequesterKind Kind, Guid CredentialId);

/// <summary>Which pending requests to cancel; the values that are set must all match, and one must be set.</summary>
public sealed record PendingSelector(Guid? CredentialId = null, Guid? OwnerUserId = null, string? ClientId = null);

public interface IApprovalRepository
{
    Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct);

    Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct);

    Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);

    /// <summary>The pending requests of one operation asked by one credential.</summary>
    Task<int> CountPendingOfOperationAsync(Guid credentialId, string operation, CancellationToken ct);

    /// <summary>The requests of the credential for the operation, asked after <paramref name="since"/>, that ended cancelled, rejected or expired.</summary>
    Task<int> CountUnsuccessfulOfOperationAsync(Guid credentialId, string operation, DateTimeOffset since, CancellationToken ct);

    /// <summary>False when the deduplication index already holds an equal pending request.</summary>
    Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct);

    /// <summary>
    /// A conditional change; false when the state, the version or the expiry are not the expected ones. A result
    /// (<c>Succeeded</c> or <c>Failed</c>) depends instead on the state (<c>Executing</c> or <c>Interrupted</c>) and on the
    /// executing instance, not on the version.
    /// </summary>
    /// <summary>Records that the owner saw that the superadmin rejected the request; anything else changes nothing.</summary>
    Task AcknowledgeAsync(Guid id, DateTimeOffset now, CancellationToken ct);

    Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct);

    Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct);

    /// <summary>Pending requests not yet due, and rejections by the superadmin that the owner has not acknowledged (Q113).</summary>
    Task<ApprovalCounts> CountInboxAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct);

    Task<IReadOnlyList<ApprovalRef>> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct);

    /// <summary>Serializes the requests of one owner until the current transaction ends, so the limits cannot be exceeded.</summary>
    Task LockOwnerAsync(Guid ownerUserId, CancellationToken ct);

    /// <summary>Expires the due pending requests of one owner and returns their ids.</summary>
    Task<IReadOnlyList<Guid>> ExpirePendingOfOwnerAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct);

    /// <summary>The nearest expiry among the pending requests of a credential or of an owner; null without any.</summary>
    Task<DateTimeOffset?> FindNextExpiryAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);

    Task<Guid?> FindRecentInterruptedAsync(Guid credentialId, string operation, string paramsHash, DateTimeOffset since,
        DateTimeOffset stuckBefore, CancellationToken ct);

    /// <summary>Interrupts the executions of every instance but <paramref name="instanceId"/>, however recent.</summary>
    Task<IReadOnlyList<ApprovalRef>> MarkInterruptedOfOtherInstancesAsync(Guid instanceId, int batch, CancellationToken ct);

    /// <summary>Interrupts the executions of <paramref name="instanceId"/> started before <paramref name="executingBefore"/>.</summary>
    Task<IReadOnlyList<ApprovalRef>> MarkStaleInterruptedAsync(DateTimeOffset executingBefore, int batch,
        CancellationToken ct);

    /// <summary>The credentials with pending requests, by id, after <paramref name="after"/>.</summary>
    Task<IReadOnlyList<PendingRequester>> ListPendingRequestersAsync(Guid after, int batch, CancellationToken ct);

    /// <summary>Cancels the pending requests that are not due; the due ones are left to the expiry.</summary>
    Task<IReadOnlyList<ApprovalRef>> CancelPendingAsync(PendingSelector selector, string reason, DateTimeOffset now, int batch,
        CancellationToken ct);

    Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct);
}

/// <summary>The confirmation tokens already redeemed (approvals.md section 6.6).</summary>
public interface IConfirmationNonceStore
{
    Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct);

    Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IApprovalsUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public interface IApprovalsEventPublisher
{
    Task PublishAsync(IApprovalsEvent @event, CancellationToken ct);
}
