using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Ports;

/// <summary>
/// Optimistic concurrency failure: the aggregate was changed by someone else since it was read
/// (<c>RowVersion</c>, PostgreSQL <c>xmin</c>). The caller decides whether to reload and retry.
/// </summary>
public sealed class IdentityConcurrencyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Filter for <see cref="IUserRepository.ListAsync"/>. Results are ordered by user name.</summary>
/// <param name="Search">Case-insensitive text contained in the user name or the display name.</param>
/// <param name="CreatedBy">Only users created by this user (<c>CreatedByUserId</c>; issue 0048).</param>
public sealed record UserQuery(GlobalRole? Role = null, UserStatus? Status = null, int Skip = 0, int Take = 100, string? Search = null, UserId? CreatedBy = null);

/// <summary>Filter for <see cref="ITokenStore.ListAsync"/>. Results are ordered by creation, newest first.</summary>
public sealed record TokenQuery(UserId? Owner = null, bool IncludeRevoked = false, int Skip = 0, int Take = 100);

public interface IUserRepository
{
    Task<User?> GetAsync(UserId id, CancellationToken ct);

    /// <summary>
    /// Reads the user as it is now, without tracking it: a read-only query must not get the copy a tracking context kept from an earlier
    /// reading in the same scope (Storage re-reads the status of a user inside its transaction, storage.md 6.11). Defaults to <see cref="GetAsync"/>.
    /// </summary>
    Task<User?> GetUntrackedAsync(UserId id, CancellationToken ct) => GetAsync(id, ct);

    Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct);
    Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct);
    Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct);

    /// <summary>Saves a new user; throws <c>IdentityDomainException(username_taken)</c> and saves nothing if the normalized name exists.</summary>
    Task AddAsync(User user, CancellationToken ct);

    /// <summary>Saves a new user together with its password credential in one transaction (same <c>username_taken</c> rule).</summary>
    Task AddAsync(User user, UserCredential password, CancellationToken ct);

    /// <summary>Optimistic concurrency by <c>RowVersion</c>; the user must have been read through this repository's scope. Throws <see cref="IdentityConcurrencyException"/>.</summary>
    Task UpdateAsync(User user, CancellationToken ct);

    /// <summary>Always what is stored now, also when the scope had already read it.</summary>
    Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct);
    Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct);

    /// <summary>
    /// Stores a new hash of an existing credential only if the stored one is still <paramref name="expectedSecret"/>, the one the
    /// credential was read with: a password changed or reset meanwhile wins and nothing is written. False in that case. The credential
    /// is no longer tracked afterwards, so a later save cannot write it back.
    /// </summary>
    Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct);
}

/// <summary>What <see cref="IUserLockoutStore.RegisterFailedLoginAsync"/> did with a failure.</summary>
public enum FailedLoginOutcome
{
    /// <summary>Counted, below the threshold.</summary>
    Counted,

    /// <summary>This failure reached <see cref="User.LockoutThreshold"/>: the user is locked and the counter is back to 0. Exactly one concurrent failure gets it.</summary>
    LockedNow,

    /// <summary>The user was already locked (or does not exist): nothing was counted.</summary>
    NotCounted,
}

/// <summary>
/// The lockout counter of a user as atomic single-row updates (identity.md 2.3, final review of E1): the read-modify-write of
/// <see cref="IUserRepository.UpdateAsync"/> lost failures in a race. The rule is the one of <see cref="User.RegisterFailedLogin"/>.
/// None of these methods throws <see cref="IdentityConcurrencyException"/>; a user tracked by the same scope is refreshed afterwards.
/// </summary>
public interface IUserLockoutStore
{
    /// <summary>
    /// <c>UPDATE … SET FailedLoginCount = FailedLoginCount + 1 … RETURNING</c>: counts the failure unless the user is locked at
    /// <paramref name="now"/>; the failure that reaches the threshold sets <c>LockoutEndsAt = now + lockoutDuration</c> and the counter to 0.
    /// </summary>
    Task<FailedLoginOutcome> RegisterFailedLoginAsync(UserId id, DateTimeOffset now, TimeSpan lockoutDuration, CancellationToken ct);

    /// <summary>
    /// A correct password: resets the counter and an expired lockout, conditional on the user being Active and not locked at
    /// <paramref name="now"/> and on the stored password hash still being <paramref name="expectedSecret"/>, in one statement.
    /// <c>false</c> if a concurrent request locked or deactivated the user, or replaced the hash, first.
    /// </summary>
    Task<bool> TryRegisterSuccessfulLoginAsync(UserId id, string expectedSecret, DateTimeOffset now, CancellationToken ct);

    /// <summary>Ends the lockout and resets the counter in one update, whatever else changed concurrently.</summary>
    Task UnlockAsync(UserId id, CancellationToken ct);
}

/// <summary>What <see cref="IUserDeactivationStore.SaveDeactivationAsync"/> revoked, to publish one event per credential after the commit.</summary>
public sealed record UserDeactivationOutcome(IReadOnlyList<DeviceId> RevokedDevices, IReadOnlyList<TokenId> RevokedTokens)
{
    public IReadOnlyList<ClientGrantId> RevokedGrants { get; init; } = [];
}

/// <summary>The deactivation of a user as one transaction of the module (identity.md 6.9, issue 0033).</summary>
public interface IUserDeactivationStore
{
    /// <summary>
    /// In one transaction: saves the already <see cref="User.Deactivate"/>d user (optimistic concurrency, like
    /// <see cref="IUserRepository.UpdateAsync"/>), revokes every Device and Token of theirs that is not revoked yet (at
    /// <c>DeactivatedAt</c>, by <c>DeactivatedByUserId</c>) and invalidates their valid Invitations and Device link codes. Throws
    /// <see cref="IdentityConcurrencyException"/> and changes nothing if the user changed since it was read. Sessions are not touched:
    /// they belong to the authorization server.
    /// </summary>
    Task<UserDeactivationOutcome> SaveDeactivationAsync(User deactivated, CancellationToken ct);
}

public interface IInstallationRepository
{
    Task<bool> IsCompletedAsync(CancellationToken ct);

    /// <summary>Inserts the single Installation row and the superadmin in one transaction; false if another request won the race.</summary>
    Task<bool> TryCompleteAsync(User superadmin, UserCredential password, CancellationToken ct);
}

public interface IInvitationRepository
{
    /// <summary>The invitation with that hash that is not consumed, not invalidated and not expired (uses the clock).</summary>
    Task<Invitation?> FindActiveByTokenHashAsync(SecretHash hash, CancellationToken ct);

    /// <summary>Invalidates the current invitation of the same user and purpose and inserts the new one, atomically.</summary>
    Task AddAsync(Invitation invitation, CancellationToken ct);

    /// <summary>Atomic: <c>UPDATE … WHERE ConsumedAt IS NULL …</c>; true only for the caller that consumed it.</summary>
    /// <summary>The <paramref name="notice"/>, when given, is inserted in the same transaction, only for that caller.</summary>
    Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct);
}

public interface IPasswordResetNoticeRepository
{
    Task<PasswordResetNotice?> FindAsync(PasswordResetNoticeId id, CancellationToken ct);

    /// <summary>The notices of the user not yet acknowledged, newest first.</summary>
    Task<IReadOnlyList<PasswordResetNotice>> ListUnacknowledgedAsync(UserId userId, CancellationToken ct);

    /// <summary>The notices of the user accepted from <paramref name="since"/> on, read or not, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<PasswordResetNotice>> ListRecentAsync(UserId userId, DateTimeOffset since, int limit, CancellationToken ct);

    /// <summary>Atomic: true only for the caller that acknowledged it.</summary>
    Task<bool> TryAcknowledgeAsync(PasswordResetNoticeId id, DateTimeOffset at, SessionId? session, CancellationToken ct);
}

public interface IDeviceRepository
{
    Task<Device?> GetAsync(DeviceId id, CancellationToken ct);
    Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct);
    Task AddAsync(Device device, CancellationToken ct);
    Task UpdateAsync(Device device, CancellationToken ct);

    /// <summary>
    /// Atomic: sets <c>CredentialId</c> only if the Device has none and is not revoked (<c>UPDATE … WHERE CredentialId IS NULL AND
    /// RevokedAt IS NULL</c>); true only for the caller that set it.
    /// </summary>
    Task<bool> TrySetCredentialAsync(DeviceId id, SessionId session, CancellationToken ct);

    /// <summary>
    /// Atomic relink: same condition as <see cref="TrySetCredentialAsync"/> and also sets <c>RelinkedAt</c> (Q34, Q64). True only for the
    /// caller that set it.
    /// </summary>
    Task<bool> TryRelinkAsync(DeviceId id, SessionId session, DateTimeOffset at, CancellationToken ct);

    /// <summary>
    /// Atomic: <c>UPDATE … SET CredentialId = NULL WHERE Id = @id AND CredentialId = @session AND RevokedAt IS NULL</c> (Q64). True if the
    /// Device moved to RelinkRequired; false if that Session was not its current credential.
    /// </summary>
    Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct);

    /// <summary>Atomic: sets <c>LastSeenAt</c> only if it is empty or older than <see cref="Device.LastSeenResolution"/>. True if it changed.</summary>
    Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct);
}

/// <summary>Read-only listing of Devices across users, for <c>IIdentityQueries</c> (issue 0048); apart from <see cref="IDeviceRepository"/> so its fakes stay untouched.</summary>
public interface IDeviceDirectory
{
    /// <summary>Devices not revoked (Active and RelinkRequired), by <c>LinkedAt</c> then id.</summary>
    Task<IReadOnlyList<Device>> ListNotRevokedAsync(int skip, int take, CancellationToken ct);

    /// <summary>Every device, revoked included, in the same order.</summary>
    Task<IReadOnlyList<Device>> ListAllAsync(int skip, int take, CancellationToken ct);
}

public interface IDeviceLinkCodeRepository
{
    /// <summary>Invalidates the user's current code (if any) and inserts the new one, atomically.</summary>
    Task AddAsync(DeviceLinkCode code, CancellationToken ct);

    /// <summary>Read without consuming; null if not valid at <paramref name="at"/>.</summary>
    Task<DeviceLinkCode?> FindActiveAsync(SecretHash hash, DateTimeOffset at, CancellationToken ct);

    /// <summary>Atomic: marks the code redeemed only if it is valid; null otherwise (including the loser of a race).</summary>
    Task<DeviceLinkCode?> TryRedeemAsync(SecretHash hash, DateTimeOffset at, DeviceId deviceId, CancellationToken ct);

    /// <summary>Invalidates the valid code whose <c>TargetDeviceId</c> is that device (on revocation, Q34).</summary>
    Task InvalidateActiveForDeviceAsync(DeviceId deviceId, DateTimeOffset at, CancellationToken ct);
}

public interface ITokenStore
{
    Task AddAsync(Token token, CancellationToken ct);
    Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct);
    Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct);
    Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct);
    Task UpdateAsync(Token token, CancellationToken ct);
    Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct);
}

/// <summary>Proofs of reauthentication (identity.md 15.10). Only the hash of each proof is stored.</summary>
public interface IReauthenticationProofRepository
{
    Task AddAsync(ReauthenticationProof proof, CancellationToken ct);

    /// <summary>
    /// One atomic conditional update with every condition in it: marks the proof consumed only if it belongs to that user, Session, purpose
    /// and object, is not consumed and has not expired. False otherwise, including the loser of a race.
    /// </summary>
    Task<bool> TryConsumeAsync(SecretHash hash, UserId userId, SessionId sessionId, string purpose, Guid targetId, DateTimeOffset now,
        CancellationToken ct);

    /// <summary>Read without consuming, to tell why <see cref="TryConsumeAsync"/> updated nothing.</summary>
    Task<ReauthenticationProof?> FindAsync(SecretHash hash, CancellationToken ct);

    /// <summary>Deletes up to <paramref name="limit"/> proofs that expired or were consumed before <paramref name="before"/>; returns how many.</summary>
    Task<int> DeleteSpentAsync(DateTimeOffset before, int limit, CancellationToken ct);
}

/// <summary>Excludes two passes of the maintenance work of Identity, also between processes (issue 0311).</summary>
public interface IIdentityMaintenanceLock
{
    /// <summary>Null when another pass holds it; disposing the result releases it.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct);
}

/// <summary>Grants of third-party clients (identity.md 15.1). Every read is fresh: a change applies to the next request.</summary>
public interface IClientGrantRepository
{
    Task<ClientGrant?> GetAsync(ClientGrantId id, CancellationToken ct);

    /// <summary>The live grant of the pair, if any: there is at most one.</summary>
    Task<ClientGrant?> GetActiveAsync(UserId userId, string clientId, CancellationToken ct);

    Task<IReadOnlyList<ClientGrant>> ListActiveByUserAsync(UserId userId, CancellationToken ct);
    Task<IReadOnlyList<ClientGrant>> ListToRevokeByClientAsync(string clientId, CancellationToken ct);

    /// <summary>False when the pair already has a live grant (the unique index decides a race).</summary>
    Task<bool> AddAsync(ClientGrant grant, CancellationToken ct);

    /// <summary>False when the stored version is not <paramref name="expectedVersion"/> or the grant was revoked meanwhile.</summary>
    Task<bool> UpdateIfVersionAsync(ClientGrant grant, int expectedVersion, CancellationToken ct);

    /// <summary>False when it was already revoked.</summary>
    Task<bool> RevokeAsync(ClientGrantId id, UserId by, DateTimeOffset now, CancellationToken ct);

    Task MarkRevocationAuditedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct);

    /// <summary>Writes LastUsedAt at most once per minute.</summary>
    Task TouchLastUsedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct);
}
