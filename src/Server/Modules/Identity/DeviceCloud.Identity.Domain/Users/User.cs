using System.Security.Cryptography;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>A person who can sign in. Time is always received as <c>now</c>; the domain has no clock.</summary>
public sealed class User
{
    /// <summary>Consecutive failures that trigger a lockout (fixed, not configurable).</summary>
    public const int LockoutThreshold = 5;

    public const int MaxDisplayNameLength = 100;

    public UserId Id { get; private set; }
    public UserName UserName { get; private set; }
    public NormalizedUserName NormalizedUserName { get; private set; }
    public string DisplayName { get; private set; } = "";
    public GlobalRole Role { get; private set; }
    public UserStatus Status { get; private set; }
    public string SecurityStamp { get; private set; } = "";
    public int FailedLoginCount { get; private set; }
    public DateTimeOffset? LockoutEndsAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public UserId? CreatedByUserId { get; private set; }
    public DateTimeOffset? ActivatedAt { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public UserId? DeactivatedByUserId { get; private set; }

    private User() { }

    /// <summary>New user awaiting activation through an Invitation.</summary>
    public static User Create(UserId id, UserName userName, string displayName, GlobalRole role,
        UserId? createdBy, DateTimeOffset now) =>
        Build(id, userName, displayName, role, UserStatus.PendingActivation, createdBy, now);

    /// <summary>First-start superadmin: already active, with no creator.</summary>
    public static User CreateSuperadmin(UserId id, UserName userName, string displayName, DateTimeOffset now)
    {
        var user = Build(id, userName, displayName, GlobalRole.Superadmin, UserStatus.Active, null, now);
        user.ActivatedAt = now;
        return user;
    }

    private static User Build(UserId id, UserName userName, string displayName, GlobalRole role,
        UserStatus status, UserId? createdBy, DateTimeOffset now) => new()
    {
        Id = id,
        UserName = userName,
        NormalizedUserName = userName.Normalized,
        DisplayName = ValidateDisplayName(displayName),
        Role = role,
        Status = status,
        SecurityStamp = NewSecurityStamp(),
        CreatedAt = now,
        CreatedByUserId = createdBy,
    };

    public bool IsLockedOut(DateTimeOffset now) => LockoutEndsAt is { } ends && ends > now;

    /// <summary>Only an <see cref="UserStatus.Active"/> user that is not locked out can authenticate.</summary>
    public bool CanAuthenticate(DateTimeOffset now) => Status == UserStatus.Active && !IsLockedOut(now);

    /// <summary>
    /// Counts a failed login. During a lockout nothing is counted. On the fifth consecutive failure the user is locked
    /// until <c>now + lockoutDuration</c> and the counter goes back to 0.
    /// </summary>
    /// <returns><c>true</c> if this failure started a lockout.</returns>
    public bool RegisterFailedLogin(DateTimeOffset now, TimeSpan lockoutDuration)
    {
        if (lockoutDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lockoutDuration));
        if (IsLockedOut(now)) return false;
        LockoutEndsAt = null; // an expired lockout starts a fresh count
        FailedLoginCount++;
        if (FailedLoginCount < LockoutThreshold) return false;
        LockoutEndsAt = now + lockoutDuration;
        FailedLoginCount = 0;
        return true;
    }

    public void RegisterSuccessfulLogin()
    {
        FailedLoginCount = 0;
        LockoutEndsAt = null;
    }

    public void Unlock() => RegisterSuccessfulLogin();

    /// <summary>Activation Invitation accepted: <see cref="UserStatus.PendingActivation"/> becomes Active.</summary>
    public void Activate(DateTimeOffset now)
    {
        if (Status != UserStatus.PendingActivation) throw new IdentityDomainException(IdentityErrorCodes.UserNotPending);
        Status = UserStatus.Active;
        ActivatedAt = now;
    }

    /// <summary>
    /// Password-reset Invitation accepted: unlocks and regenerates the SecurityStamp. Changing one's own password does
    /// not go through here and never regenerates the stamp.
    /// </summary>
    public void AcceptPasswordReset()
    {
        if (Status != UserStatus.Active) throw new IdentityDomainException(IdentityErrorCodes.UserNotActive);
        Unlock();
        RegenerateSecurityStamp();
    }

    /// <summary>Changes the global role; regenerates the SecurityStamp when the role actually changes.</summary>
    public void ChangeRole(GlobalRole role)
    {
        if (role == Role) return;
        Role = role;
        RegenerateSecurityStamp();
    }

    /// <summary>Deactivates an Active or pending user and regenerates the SecurityStamp.</summary>
    public void Deactivate(UserId by, DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated) throw new IdentityDomainException(IdentityErrorCodes.UserNotActive);
        Status = UserStatus.Deactivated;
        DeactivatedAt = now;
        DeactivatedByUserId = by;
        RegenerateSecurityStamp();
    }

    /// <summary>Back to Active if the user had a password, otherwise to PendingActivation.</summary>
    public void Reactivate(bool hasPassword)
    {
        if (Status != UserStatus.Deactivated) throw new IdentityDomainException(IdentityErrorCodes.UserNotDeactivated);
        Status = hasPassword ? UserStatus.Active : UserStatus.PendingActivation;
        DeactivatedAt = null;
        DeactivatedByUserId = null;
        Unlock();
    }

    public void UpdateProfile(string displayName) => DisplayName = ValidateDisplayName(displayName);

    public void RegenerateSecurityStamp() => SecurityStamp = NewSecurityStamp();

    private static string ValidateDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxDisplayNameLength || trimmed.Any(char.IsControl))
            throw new IdentityDomainException(IdentityErrorCodes.InvalidDisplayName);
        return trimmed;
    }

    private static string NewSecurityStamp() => RandomNumberGenerator.GetHexString(32, lowercase: true);
}
