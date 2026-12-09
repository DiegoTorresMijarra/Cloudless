using System.Text;

namespace DeviceCloud.Authorization.Domain;

/// <summary>A flat group of users (a group never contains groups). The name is 1 to 64 characters after NFC, without control characters.</summary>
public sealed class UserGroup
{
    public const int MaxNameLength = 64;

    private UserGroup(Guid id, string name, Guid? managedByAdminUserId, DateTimeOffset? createdAt = null, Guid? createdByUserId = null, uint rowVersion = 0)
    {
        CreatedAt = createdAt;
        CreatedByUserId = createdByUserId;
        RowVersion = rowVersion;
        Id = id;
        Name = name;
        NormalizedName = name.ToUpperInvariant();
        ManagedByAdminUserId = managedByAdminUserId;
    }

    public Guid Id { get; }
    public string Name { get; }

    /// <summary>Upper-cased with the invariant culture; the unique key (case-insensitive uniqueness).</summary>
    public string NormalizedName { get; }

    /// <summary>Null: only the superadmin manages the group.</summary>
    public Guid? ManagedByAdminUserId { get; }

    public DateTimeOffset? CreatedAt { get; }

    public Guid? CreatedByUserId { get; }

    /// <summary>The optimistic concurrency token read from storage (PostgreSQL <c>xmin</c>); 0 for a group that was not stored yet.</summary>
    public uint RowVersion { get; }

    /// <summary>A new group with its creation audit (the repository stores it).</summary>
    public static UserGroup Create(Guid id, string name, Guid? managedByAdminUserId, Guid createdByUserId, DateTimeOffset createdAt) =>
        new(id, NormalizeName(name), managedByAdminUserId, createdAt, createdByUserId);

    /// <summary>Rebuilds a stored group (used by the repository); the name is validated again.</summary>
    public static UserGroup Rehydrate(Guid id, string name, Guid? managedByAdminUserId, DateTimeOffset createdAt, Guid createdByUserId, uint rowVersion) =>
        new(id, NormalizeName(name), managedByAdminUserId, createdAt, createdByUserId, rowVersion);

    /// <summary>Raises <c>invalid_group_name</c> for an empty name, one over 64 characters after NFC or one with a control character.</summary>
    public static UserGroup Create(Guid id, string name, Guid? managedByAdminUserId) => new(id, NormalizeName(name), managedByAdminUserId);

    public static string NormalizeName(string? name)
    {
        var nfc = (name ?? string.Empty).Normalize(NormalizationForm.FormC);
        if (nfc.Length == 0 || nfc.EnumerateRunes().Count() > MaxNameLength || nfc.Any(char.IsControl))
            throw new AuthorizationDomainException(AuthorizationErrorCodes.InvalidGroupName);
        return nfc;
    }
}

public sealed record GroupMember(Guid GroupId, Guid UserId, DateTimeOffset AddedAt, Guid AddedByUserId);
