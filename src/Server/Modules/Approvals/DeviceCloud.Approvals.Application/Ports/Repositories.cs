using System.Buffers.Text;
using System.Globalization;
using System.Text;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>The position in a list of requests (newest first): the last item of the previous page.</summary>
public sealed record ApprovalCursor(DateTimeOffset CreatedAt, Guid Id)
{
    public string Encode() =>
        Base64Url.EncodeToString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{CreatedAt.UtcTicks}:{Id:N}")));

    public static bool TryDecode(string? value, out ApprovalCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrEmpty(value) || !Base64Url.IsValid(value))
            return false;
        var parts = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(value)).Split(':');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks
            || !Guid.TryParseExact(parts[1], "N", out var id))
            return false;
        cursor = new ApprovalCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}

/// <summary>Without <see cref="OwnerUserId"/> the list covers the requests of everybody: the use case decides who may ask for it.</summary>
public sealed record ApprovalQuery(Guid? OwnerUserId, ApprovalStatus? Status, ApprovalCursor? After, int Limit)
{
    /// <summary>With it, a pending request already due counts as <c>Expired</c> for the status filter.</summary>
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

public interface IApprovalRepository
{
    Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct);

    Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct);

    Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);

    /// <summary>False when the deduplication index already holds an equal pending request.</summary>
    Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct);

    /// <summary>
    /// A conditional change; false when the state, the version or the expiry are not the expected ones. A result
    /// (<c>Succeeded</c> or <c>Failed</c>) depends instead on the state (<c>Executing</c> or <c>Interrupted</c>) and on the
    /// executing instance, not on the version.
    /// </summary>
    Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct);

    Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct);

    /// <summary>Pending requests not yet due, and rejections by the superadmin that the owner has not acknowledged (Q113).</summary>
    Task<ApprovalCounts> CountInboxAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct);

    Task<int> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct);

    /// <summary>Serializes the requests of one owner until the current transaction ends, so the limits cannot be exceeded.</summary>
    Task LockOwnerAsync(Guid ownerUserId, CancellationToken ct);

    /// <summary>Expires the due pending requests of one owner and returns their ids.</summary>
    Task<IReadOnlyList<Guid>> ExpirePendingOfOwnerAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct);

    /// <summary>The nearest expiry among the pending requests of a credential or of an owner; null without any.</summary>
    Task<DateTimeOffset?> FindNextExpiryAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);

    Task<Guid?> FindRecentInterruptedAsync(Guid credentialId, string operation, string paramsHash, DateTimeOffset since, CancellationToken ct);

    Task<int> MarkInterruptedAsync(DateTimeOffset executingBefore, int batch, CancellationToken ct);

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
